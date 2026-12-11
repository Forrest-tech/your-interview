using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using YourInterview.BuildingBlocks.Email;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S05 mock 发信:Email:Provider=Fake 的内存发信器记录验证邮件。
/// 直连测试库(5434),验证:记录的验证邮件链接中的令牌与库中哈希一致;
/// 提供方故障后出站表退避重试、随后投递成功。与 WAF 宿主共用集合 IdentityEmailEnv 以避免其派发器抢行。
/// </summary>
[Collection("IdentityEmailEnv")]
public sealed class S05FakeEmailTransportTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private const string BaseUrl = "https://app.fake-transport.test";
    private readonly List<Guid> _userIds = [];
    private readonly List<string> _emails = [];
    private bool _available;

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await using var db = NewDb();
        var outbox = await db.EmailOutbox.Where(m => _emails.Contains(m.To)).ToListAsync();
        db.EmailOutbox.RemoveRange(outbox);
        var tokens = await db.EmailVerificationTokens.Where(t => _userIds.Contains(t.UserId)).ToListAsync();
        db.EmailVerificationTokens.RemoveRange(tokens);
        var users = await db.Users.IgnoreQueryFilters().Where(u => _userIds.Contains(u.Id)).ToListAsync();
        db.Users.RemoveRange(users);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Recorded_verification_mail_carries_a_link_whose_token_matches_the_stored_hash()
    {
        if (!_available) return;
        await using var db = NewDb();
        var user = await SeedUnverifiedAsync(db);
        var now = DateTimeOffset.UtcNow;
        EnqueueVerification(db, user, now);
        await db.SaveChangesAsync();

        var fake = new FakeEmailSender();
        await ProcessUntilSentAsync(db, fake, user.Email, now);

        fake.Sent.Should().ContainSingle(m => m.To == user.Email);
        var sent = fake.Sent.Single(m => m.To == user.Email);
        sent.TextBody.Should().Contain(BaseUrl + "/verify-email?token=");

        var match = Regex.Match(sent.TextBody, @"token=([A-Za-z0-9_\-]+)");
        match.Success.Should().BeTrue("验证邮件必须带一次性令牌");
        var raw = Uri.UnescapeDataString(match.Groups[1].Value);

        var stored = await db.EmailVerificationTokens.AsNoTracking().SingleAsync(t => t.UserId == user.Id);
        stored.TokenHash.Should().Be(TokenHasher.Hash(raw), "库里只存哈希,邮件里的原文令牌必须与之对应");
        stored.UsedAt.Should().BeNull();
    }

    [Fact]
    public async Task Provider_failure_is_retried_from_the_outbox_and_then_recorded()
    {
        if (!_available) return;
        await using var db = NewDb();
        var user = await SeedUnverifiedAsync(db);
        var now = DateTimeOffset.UtcNow;
        EnqueueVerification(db, user, now);
        await db.SaveChangesAsync();

        var fake = new FakeEmailSender();
        fake.FailNext(1);

        await ProcessOnceAsync(db, fake, now);
        var afterFailure = await db.EmailOutbox.AsNoTracking().SingleAsync(m => m.To == user.Email);
        afterFailure.Status.Should().Be(EmailOutboxStatus.Failed, "首次投递失败须进入退避而不是丢失");
        afterFailure.Attempts.Should().Be(1);
        fake.Sent.Should().BeEmpty();

        await ProcessUntilSentAsync(db, fake, user.Email, now.AddHours(1));
        var delivered = await db.EmailOutbox.AsNoTracking().SingleAsync(m => m.To == user.Email);
        delivered.Status.Should().Be(EmailOutboxStatus.Sent);
        delivered.Attempts.Should().Be(2);
        fake.Sent.Should().ContainSingle(m => m.To == user.Email);
    }

    // ---------- 辅助 ----------

    private static IdentityDbContext NewDb() =>
        new(new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(Cs).Options);

    private static string Uq() => "s05-fake-" + Guid.NewGuid().ToString("N")[..10] + "@test.local";

    private async Task<AppUser> SeedUnverifiedAsync(IdentityDbContext db)
    {
        var user = new AppUser(Uq(), "S05 Fake Transport", new Argon2PasswordHasher().Hash("Passw0rd-fake-s05!"));
        db.Users.Add(user);
        await db.SaveChangesAsync();
        _userIds.Add(user.Id);
        _emails.Add(user.Email);
        return user;
    }

    private static void EnqueueVerification(IdentityDbContext db, AppUser user, DateTimeOffset now)
    {
        var mailer = new VerificationMailer(db,
            Options.Create(new AppPublicOptions { PublicBaseUrl = BaseUrl }),
            Options.Create(new EmailVerificationOptions()));
        mailer.Enqueue(user, now);
    }

    private static Task<int> ProcessOnceAsync(IdentityDbContext db, IEmailSender sender, DateTimeOffset now) =>
        EmailOutboxProcessor.ProcessBatchAsync(db, db.EmailOutbox, sender, new EmailTemplateRenderer(), now,
            NullLogger.Instance, CancellationToken.None);

    /// <summary>
    /// 共享测试库上可能有其他用例遗留的到期行,单批上限 20;循环处理直到本收件人的邮件被记录(有界重试)。
    /// </summary>
    private static async Task ProcessUntilSentAsync(IdentityDbContext db, FakeEmailSender fake, string to, DateTimeOffset now)
    {
        for (var i = 0; i < 10 && !fake.Sent.Any(m => m.To == to); i++)
            await ProcessOnceAsync(db, fake, now);
    }
}
