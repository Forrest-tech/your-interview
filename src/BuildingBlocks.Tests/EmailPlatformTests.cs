using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.BuildingBlocks.Email;
using Xunit;

namespace YourInterview.BuildingBlocks.Tests;

/// <summary>S05 邮件平台:模板渲染(占位符、HTML 编码、文化回落)与出站表状态机、派发器重试/上限。</summary>
public sealed class EmailTemplateRendererTests
{
    private static readonly IReadOnlyDictionary<string, string> Values = new Dictionary<string, string>
    {
        ["DisplayName"] = "Ada <Lovelace> & Co",
        ["VerifyUrl"] = "https://example.test/verify-email?token=abc&x=1"
    };

    [Fact]
    public void Renders_subject_and_both_bodies_from_embedded_en_template()
    {
        var r = new EmailTemplateRenderer().Render("verify-email", "en", Values);

        r.Subject.Should().Be("Verify your YourInterview email");
        r.Html.Should().Contain("https://example.test/verify-email?token=abc&amp;x=1");
        r.Text.Should().Contain("https://example.test/verify-email?token=abc&x=1");
        r.Text.Should().NotContain("Subject:", "主题行不应进入纯文本正文");
        r.Html.Should().NotContain("{{", "所有占位符都应被替换");
        r.Text.Should().NotContain("{{");
    }

    [Fact]
    public void Html_values_are_encoded_but_text_values_are_raw()
    {
        var r = new EmailTemplateRenderer().Render("verify-email", "en", Values);

        r.Html.Should().Contain("Hello Ada &lt;Lovelace&gt; &amp; Co,");
        r.Html.Should().NotContain("<Lovelace>");
        r.Text.Should().Contain("Hello Ada <Lovelace> & Co,");
    }

    [Theory]
    [InlineData("zh", "请验证你的 YourInterview 邮箱")]
    [InlineData("zh-CN", "请验证你的 YourInterview 邮箱")]
    [InlineData("fr", "Vérifiez votre adresse e-mail YourInterview")]
    [InlineData("FR-ca", "Vérifiez votre adresse e-mail YourInterview")]
    public void Supported_cultures_use_their_own_language(string culture, string expectedSubject)
    {
        new EmailTemplateRenderer().Render("verify-email", culture, Values).Subject.Should().Be(expectedSubject);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("")]
    [InlineData(null)]
    public void Unsupported_or_empty_culture_falls_back_to_en(string? culture)
    {
        new EmailTemplateRenderer().Render("verify-email", culture!, Values).Subject
            .Should().Be("Verify your YourInterview email");
    }

    [Fact]
    public void Missing_placeholder_value_throws_instead_of_sending_a_hole()
    {
        var partial = new Dictionary<string, string> { ["DisplayName"] = "Ada" };

        var act = () => new EmailTemplateRenderer().Render("verify-email", "en", partial);

        act.Should().Throw<InvalidOperationException>().WithMessage("*VerifyUrl*");
    }

    [Fact]
    public void Resolve_culture_is_the_single_source_for_fallback()
    {
        EmailTemplateRenderer.ResolveCulture("verify-email", "zh").Should().Be("zh");
        EmailTemplateRenderer.ResolveCulture("verify-email", "xx").Should().Be("en");
    }
}

/// <summary>出站表条目的状态机:成功、退避、上限即 Dead。</summary>
public sealed class EmailOutboxMessageTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static EmailOutboxMessage NewMessage() => new("u@test.local", "verify-email", "en", "{}", T0);

    [Fact]
    public void New_message_is_pending_and_due_immediately()
    {
        var m = NewMessage();

        m.Status.Should().Be(EmailOutboxStatus.Pending);
        m.IsDue(T0).Should().BeTrue();
    }

    [Fact]
    public void Sent_message_is_terminal_and_never_due_again()
    {
        var m = NewMessage();
        m.MarkSent("ses-123", T0);

        m.Status.Should().Be(EmailOutboxStatus.Sent);
        m.ProviderMessageId.Should().Be("ses-123");
        m.IsDue(T0.AddDays(1)).Should().BeFalse();
    }

    [Fact]
    public void Failure_backs_off_exponentially_then_goes_dead_at_max_attempts()
    {
        var m = NewMessage();
        var baseDelay = TimeSpan.FromSeconds(30);

        m.RecordFailure("boom", T0, maxAttempts: 3, baseDelay);
        m.Status.Should().Be(EmailOutboxStatus.Failed);
        m.Attempts.Should().Be(1);
        m.NextAttemptAt.Should().Be(T0.AddSeconds(30));
        m.IsDue(T0.AddSeconds(29)).Should().BeFalse("退避期内不得重试");
        m.IsDue(T0.AddSeconds(30)).Should().BeTrue();

        m.RecordFailure("boom", T0.AddSeconds(30), maxAttempts: 3, baseDelay);
        m.NextAttemptAt.Should().Be(T0.AddSeconds(30 + 60), "第二次退避翻倍");

        m.RecordFailure("boom", T0.AddSeconds(90), maxAttempts: 3, baseDelay);
        m.Status.Should().Be(EmailOutboxStatus.Dead, "达到上限即 Dead,不再排期");
        m.NextAttemptAt.Should().BeNull();
        m.IsDue(T0.AddYears(1)).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Account_deleted_notice_drops_the_address_once_delivery_ends(bool sent)
    {
        var m = new EmailOutboxMessage("gone@test.local", EmailOutboxMessage.AccountDeletedTemplate, "en",
            "{\"DisplayName\":\"Gone\"}", T0);

        m.RecordFailure("rejected gone@test.local", T0, maxAttempts: 2, TimeSpan.FromSeconds(1));
        m.To.Should().Be("gone@test.local", "还要重试时必须保留地址");

        if (sent) m.MarkSent("id", T0);
        else m.RecordFailure("rejected gone@test.local", T0, maxAttempts: 2, TimeSpan.FromSeconds(1));

        m.To.Should().Be(EmailOutboxMessage.RedactedRecipient);
        m.ModelJson.Should().Be("{}");
        m.LastError.Should().BeNull();
    }

    [Fact]
    public void Last_error_is_truncated_to_the_column_limit()
    {
        var m = NewMessage();
        m.RecordFailure(new string('x', 5000), T0, maxAttempts: 6, TimeSpan.FromSeconds(1));

        m.LastError!.Length.Should().Be(EmailOutboxMessage.MaxLastErrorLength);
    }
}

/// <summary>派发器单批逻辑:用内存库 + 假发信器,验证成功投递、重试、Dead 与坏模板隔离。</summary>
public sealed class EmailOutboxProcessorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private sealed class OutboxDb(DbContextOptions<OutboxDb> options) : DbContext(options)
    {
        public DbSet<EmailOutboxMessage> Outbox => Set<EmailOutboxMessage>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyEmailOutbox();
    }

    private sealed class FakeSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public int FailuresRemaining { get; set; }

        public Task<string?> SendAsync(EmailMessage message, CancellationToken ct)
        {
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new InvalidOperationException("smtp unreachable");
            }
            Sent.Add(message);
            return Task.FromResult<string?>("fake-" + Sent.Count);
        }
    }

    private static OutboxDb NewDb()
    {
        var options = new DbContextOptionsBuilder<OutboxDb>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new OutboxDb(options);
    }

    private const string GoodModel = "{\"DisplayName\":\"Ada\",\"VerifyUrl\":\"https://x.test/v?token=t\"}";

    [Fact]
    public async Task Due_message_is_rendered_sent_and_marked_sent()
    {
        await using var db = NewDb();
        db.Outbox.Add(new EmailOutboxMessage("ada@test.local", "verify-email", "en", GoodModel, T0));
        await db.SaveChangesAsync();
        var sender = new FakeSender();

        var n = await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, sender,
            new EmailTemplateRenderer(), T0, NullLogger.Instance, CancellationToken.None);

        n.Should().Be(1);
        sender.Sent.Should().ContainSingle();
        sender.Sent[0].To.Should().Be("ada@test.local");
        sender.Sent[0].Subject.Should().Be("Verify your YourInterview email");
        sender.Sent[0].TextBody.Should().Contain("https://x.test/v?token=t");
        (await db.Outbox.SingleAsync()).Status.Should().Be(EmailOutboxStatus.Sent);
    }

    [Fact]
    public async Task Future_scheduled_message_is_not_picked_up_yet()
    {
        await using var db = NewDb();
        var m = new EmailOutboxMessage("ada@test.local", "verify-email", "en", GoodModel, T0);
        m.RecordFailure("earlier", T0, maxAttempts: 6, TimeSpan.FromMinutes(10));
        db.Outbox.Add(m);
        await db.SaveChangesAsync();
        var sender = new FakeSender();

        var n = await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, sender,
            new EmailTemplateRenderer(), T0.AddMinutes(5), NullLogger.Instance, CancellationToken.None);

        n.Should().Be(0);
        sender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Failing_sender_retries_with_backoff_and_stops_at_max_attempts()
    {
        await using var db = NewDb();
        db.Outbox.Add(new EmailOutboxMessage("ada@test.local", "verify-email", "en", GoodModel, T0));
        await db.SaveChangesAsync();
        var sender = new FakeSender { FailuresRemaining = 100 };
        var renderer = new EmailTemplateRenderer();
        var now = T0;

        for (var attempt = 1; attempt <= EmailOutboxProcessor.MaxAttempts; attempt++)
        {
            await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, sender, renderer, now,
                NullLogger.Instance, CancellationToken.None);
            // 每轮推进到下一次到期时间之后,确保退避被真正遵守
            now = now.AddHours(1);
        }

        var row = await db.Outbox.SingleAsync();
        row.Status.Should().Be(EmailOutboxStatus.Dead);
        row.Attempts.Should().Be(EmailOutboxProcessor.MaxAttempts);
        row.LastError.Should().Contain("smtp unreachable");
        sender.Sent.Should().BeEmpty();

        // 进入 Dead 后再无论多久之后都不会被派发
        await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, sender, renderer, now.AddYears(1),
            NullLogger.Instance, CancellationToken.None);
        (await db.Outbox.SingleAsync()).Attempts.Should().Be(EmailOutboxProcessor.MaxAttempts);
    }

    [Fact]
    public async Task Fake_transport_failure_is_retried_with_backoff_then_delivered_and_recorded()
    {
        await using var db = NewDb();
        db.Outbox.Add(new EmailOutboxMessage("ada@test.local", "verify-email", "en", GoodModel, T0));
        await db.SaveChangesAsync();
        var fake = new FakeEmailSender();
        fake.FailNext(2);
        var renderer = new EmailTemplateRenderer();

        // 第 1、2 次投递失败 → Failed 退避;第 3 次成功
        await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, fake, renderer, T0, NullLogger.Instance, CancellationToken.None);
        var afterFirst = await db.Outbox.SingleAsync();
        afterFirst.Status.Should().Be(EmailOutboxStatus.Failed);
        afterFirst.Attempts.Should().Be(1);
        fake.Sent.Should().BeEmpty();

        await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, fake, renderer, T0.AddHours(1), NullLogger.Instance, CancellationToken.None);
        (await db.Outbox.SingleAsync()).Attempts.Should().Be(2);
        fake.Sent.Should().BeEmpty();

        await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, fake, renderer, T0.AddHours(2), NullLogger.Instance, CancellationToken.None);
        var row = await db.Outbox.SingleAsync();
        row.Status.Should().Be(EmailOutboxStatus.Sent);
        row.Attempts.Should().Be(3);
        fake.Sent.Should().ContainSingle();
        fake.Sent[0].To.Should().Be("ada@test.local");
    }

    [Fact]
    public async Task Fake_transport_records_verification_mail_with_the_expected_link_in_both_bodies()
    {
        await using var db = NewDb();
        db.Outbox.Add(new EmailOutboxMessage("ada@test.local", "verify-email", "en", GoodModel, T0));
        await db.SaveChangesAsync();
        var fake = new FakeEmailSender();

        await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, fake,
            new EmailTemplateRenderer(), T0, NullLogger.Instance, CancellationToken.None);

        fake.Sent.Should().ContainSingle();
        fake.Sent[0].TextBody.Should().Contain("https://x.test/v?token=t");
        fake.Sent[0].HtmlBody.Should().Contain("https://x.test/v?token=t");
    }

    [Fact]
    public void Default_provider_is_Log_and_never_registers_the_ses_client()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddEmail(cfg);
        using var sp = services.BuildServiceProvider();

        sp.GetRequiredService<IEmailSender>().Should().BeOfType<LogEmailSender>();
        sp.GetService<Amazon.SimpleEmailV2.IAmazonSimpleEmailServiceV2>().Should().BeNull();
        sp.GetService<FakeEmailSender>().Should().BeNull();
    }

    [Fact]
    public void Provider_Fake_is_opt_in_and_returns_the_same_recording_instance()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Email:Provider"] = "Fake",
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddEmail(cfg);
        using var sp = services.BuildServiceProvider();

        var fake = sp.GetRequiredService<FakeEmailSender>();
        sp.GetRequiredService<IEmailSender>().Should().BeSameAs(fake);
        sp.GetService<Amazon.SimpleEmailV2.IAmazonSimpleEmailServiceV2>().Should().BeNull();
    }

    [Fact]
    public async Task Bad_row_does_not_block_the_rest_of_the_batch()
    {
        await using var db = NewDb();
        db.Outbox.Add(new EmailOutboxMessage("bad@test.local", "no-such-template", "en", GoodModel, T0));
        db.Outbox.Add(new EmailOutboxMessage("ok@test.local", "verify-email", "en", GoodModel, T0.AddSeconds(1)));
        await db.SaveChangesAsync();
        var sender = new FakeSender();

        await EmailOutboxProcessor.ProcessBatchAsync(db, db.Outbox, sender,
            new EmailTemplateRenderer(), T0.AddMinutes(1), NullLogger.Instance, CancellationToken.None);

        sender.Sent.Select(m => m.To).Should().BeEquivalentTo(["ok@test.local"]);
        (await db.Outbox.SingleAsync(m => m.To == "bad@test.local")).Status.Should().Be(EmailOutboxStatus.Failed);
    }
}
