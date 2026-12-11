using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Email;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using Xunit;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S05 邮箱验证(宿主级,真测试库 5434):注册 202 且不签发令牌;未验证登录 403;验证签发会话;
/// 复用 400;过期 410;重发每小时上限(第 4 次不入队);重发使旧链接失效;未知邮箱重发静默 202;
/// 既有账号回填只碰截止时间之前的账号。测试库不可达时整类跳过(REQUIRE_TEST_DB=1 时失败)。
/// </summary>
[Collection("IdentityEmailEnv")]
public sealed class EmailVerificationApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string Password = "Passw0rd-S05-test";
    private const string SigningKey = "identity-s05-test-signing-key-0123456789abcdef";

    private WebApplicationFactory<Program>? _factory;
    private bool _available;
    private readonly List<string> _emails = [];

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (!_available) return;

        // WAF 读取的是进程级环境变量:测试库连接、签名密钥。Development 环境下开放 dev 出站表端点。
        Environment.SetEnvironmentVariable("ConnectionStrings__Identity", Cs);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Email__Provider", "Log");
        // S07:人机验证在 Development 可关闭(生产启动即拒绝);本类专测邮箱验证,不测 Turnstile。
        Environment.SetEnvironmentVariable("Turnstile__Enabled", "false");
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.ConfigureTestServices(services =>
                {
                    // S08:宿主自带的账号清理后台扫描会在启动时立刻扫共享测试库,
                    // 抢走并发测试类(AccountDeletionTests 等)播种的到期用户,造成不确定性;测试宿主不跑它。
                    foreach (var d in services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                                                          && d.ImplementationType == typeof(YourInterview.Services.Identity.Application.Account.AccountPurgeService)).ToList())
                        services.Remove(d);
                    // ServiceDefaults 按入口程序集扫描 MediatR 处理器;测试宿主的入口是测试进程,
                    // 故须补注册 Identity 程序集的处理器(与 Interviews 测试同口径)。
                    services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(RegisterUserCommand).Assembly));
                    // S07 人机验证在 register/login 前置。本类验证 S05 邮箱流程,不走 Cloudflare 网络校验,
                    // 故以放行桩替换(后注册覆盖前者);S07 的校验语义由 S07TurnstileAuthTests 覆盖。
                    services.AddSingleton<ITurnstileVerifier>(new PassThroughTurnstile());
                });
            });
    }

    public async Task DisposeAsync()
    {
        _factory?.Dispose();
        if (!_available || _emails.Count == 0) return;

        await using var db = NewDb();
        var users = await db.Users.IgnoreQueryFilters().Where(u => _emails.Contains(u.Email)).ToListAsync();
        var ids = users.Select(u => u.Id).ToList();
        db.EmailVerificationTokens.RemoveRange(await db.EmailVerificationTokens.Where(t => ids.Contains(t.UserId)).ToListAsync());
        db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(m => _emails.Contains(m.To)).ToListAsync());
        db.AuditLogs.RemoveRange(await db.AuditLogs.Where(a => a.UserId != null && ids.Contains(a.UserId.Value)).ToListAsync());
        db.RefreshTokens.RemoveRange(await db.RefreshTokens.Where(t => ids.Contains(t.UserId)).ToListAsync());
        db.Users.RemoveRange(users);
        await db.SaveChangesAsync();
    }

    // ---------- 注册 / 登录 ----------

    [Fact]
    public async Task Register_returns_202_with_no_tokens_and_queues_one_verification_mail()
    {
        if (!_available) return;
        var email = NewEmail();

        var response = await RegisterAsync(email);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("status").GetString().Should().Be("verificationRequired");
        body.GetProperty("email").GetString().Should().Be(email);
        body.TryGetProperty("tokens", out _).Should().BeFalse("未验证前不得签发任何令牌");
        body.TryGetProperty("accessToken", out _).Should().BeFalse();

        var mails = await OutboxFor(email);
        mails.Should().ContainSingle();
        mails[0].Template.Should().Be("verify-email");
        mails[0].Culture.Should().Be("en", "未指定语言时按 en");
    }

    [Fact]
    public async Task Register_with_chinese_ui_language_queues_the_zh_mail()
    {
        if (!_available) return;
        var email = NewEmail();

        (await RegisterAsync(email, "zh")).StatusCode.Should().Be(HttpStatusCode.Accepted);

        (await OutboxFor(email))[0].Culture.Should().Be("zh");
    }

    [Fact]
    public async Task Login_before_verification_is_403_with_email_not_verified_code()
    {
        if (!_available) return;
        var email = NewEmail();
        await RegisterAsync(email);

        var response = await LoginAsync(email, Password);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().Should().Be("auth.emailNotVerified");
    }

    [Fact]
    public async Task Wrong_password_on_unverified_account_is_still_401_so_verification_state_cannot_be_probed()
    {
        if (!_available) return;
        var email = NewEmail();
        await RegisterAsync(email);

        (await LoginAsync(email, "not-the-password-123!")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---------- 验证 ----------

    [Fact]
    public async Task Verify_with_the_mailed_link_signs_the_user_in_and_unblocks_login()
    {
        if (!_available) return;
        var email = NewEmail();
        await RegisterAsync(email);
        var token = await TokenFromLatestMail(email);

        var verify = await VerifyAsync(token);

        verify.StatusCode.Should().Be(HttpStatusCode.OK);
        var session = await verify.Content.ReadFromJsonAsync<JsonElement>();
        session.GetProperty("tokens").GetProperty("accessToken").GetString().Should().NotBeNullOrEmpty();
        session.GetProperty("profile").GetProperty("email").GetString().Should().Be(email);

        (await LoginAsync(email, Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Reusing_a_verification_token_returns_400()
    {
        if (!_available) return;
        var email = NewEmail();
        await RegisterAsync(email);
        var token = await TokenFromLatestMail(email);
        (await VerifyAsync(token)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await VerifyAsync(token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Expired_verification_token_returns_410()
    {
        if (!_available) return;
        var email = NewEmail();
        var userId = await SeedUnverifiedUserAsync(email);
        var raw = TokenHasher.CreateRaw(32);
        var now = DateTimeOffset.UtcNow;
        await using (var db = NewDb())
        {
            db.EmailVerificationTokens.Add(new EmailVerificationToken(
                userId, TokenHasher.Hash(raw), now.AddMinutes(-1), now.AddHours(-25)));
            await db.SaveChangesAsync();
        }

        (await VerifyAsync(raw)).StatusCode.Should().Be((HttpStatusCode)410);
    }

    [Fact]
    public async Task Unknown_token_returns_400()
    {
        if (!_available) return;

        (await VerifyAsync(TokenHasher.CreateRaw(32))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Resending_invalidates_the_older_link()
    {
        if (!_available) return;
        var email = NewEmail();
        await RegisterAsync(email);
        var first = await TokenFromLatestMail(email);

        (await ResendAsync(email)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var second = await TokenFromLatestMail(email);

        (await VerifyAsync(first)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "旧链接已被作废");
        (await VerifyAsync(second)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ---------- 重发 ----------

    [Fact]
    public async Task Resend_is_capped_per_hour_and_the_over_limit_request_is_not_enqueued()
    {
        if (!_available) return;
        var email = NewEmail();
        await RegisterAsync(email);                       // 注册 1 封

        for (var i = 1; i <= 3; i++)                      // 重发 3 次:各入队一封
        {
            (await ResendAsync(email)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        }
        (await OutboxFor(email)).Should().HaveCount(4, "注册 1 封 + 重发 3 封");

        (await ResendAsync(email)).StatusCode.Should().Be(HttpStatusCode.Accepted,
            "超限仍返回 202,不泄露状态");
        (await OutboxFor(email)).Should().HaveCount(4, "第 4 次重发不得入队");
    }

    [Fact]
    public async Task Resend_for_an_unknown_address_is_202_and_queues_nothing()
    {
        if (!_available) return;
        var email = NewEmail();

        (await ResendAsync(email)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        (await OutboxFor(email)).Should().BeEmpty();
    }

    // ---------- 迁移回填 ----------

    [Fact]
    public async Task Backfill_marks_only_accounts_created_before_the_cutoff()
    {
        if (!_available) return;
        var older = NewEmail();
        var newer = NewEmail();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-1);
        await SeedUnverifiedUserAsync(older, createdAt: cutoff.AddDays(-5));
        await SeedUnverifiedUserAsync(newer, createdAt: DateTimeOffset.UtcNow);

        var services = new ServiceCollection();
        services.AddDbContext<IdentityDbContext>(o => o.UseNpgsql(Cs));
        services.AddLogging();
        services.Configure<EmailVerificationOptions>(o => o.BackfillExistingUsersBefore = cutoff);
        await using var provider = services.BuildServiceProvider();

        await EmailVerificationBackfill.RunIfConfiguredAsync(provider);

        await using var db = NewDb();
        (await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == older)).IsEmailVerified.Should().BeTrue();
        (await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == newer)).IsEmailVerified.Should().BeFalse(
            "截止时间之后创建的账号绝不被回填");
    }

    [Fact]
    public async Task Backfill_is_a_no_op_when_not_configured()
    {
        if (!_available) return;
        var email = NewEmail();
        await SeedUnverifiedUserAsync(email, createdAt: DateTimeOffset.UtcNow.AddDays(-30));

        var services = new ServiceCollection();
        services.AddDbContext<IdentityDbContext>(o => o.UseNpgsql(Cs));
        services.AddLogging();
        services.Configure<EmailVerificationOptions>(o => o.BackfillExistingUsersBefore = null);
        await using var provider = services.BuildServiceProvider();

        (await EmailVerificationBackfill.RunIfConfiguredAsync(provider)).Should().Be(0);

        await using var db = NewDb();
        (await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == email)).IsEmailVerified.Should().BeFalse();
    }

    // ---------- 辅助 ----------

    private static IdentityDbContext NewDb()
        => new(new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(Cs).Options);

    private static string NewEmail() => $"s05-{Guid.NewGuid():N}@test.local";

    /// <summary>测试宿主的人机验证放行桩(S07 之后 register/login 必须经过 ITurnstileVerifier)。</summary>
    private sealed class PassThroughTurnstile : ITurnstileVerifier
    {
        public Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default) => Task.FromResult(true);
    }

    private HttpClient Client() => _factory!.CreateClient();

    private async Task<HttpResponseMessage> RegisterAsync(string email, string? language = null)
    {
        _emails.Add(email);
        return await Client().PostAsJsonAsync("/api/auth/register", new
        {
            email,
            displayName = "S05 Tester",
            password = Password,
            preferredLanguage = language
        });
    }

    private async Task<HttpResponseMessage> LoginAsync(string email, string password)
        => await Client().PostAsJsonAsync("/api/auth/login", new { email, password });

    private async Task<HttpResponseMessage> VerifyAsync(string token)
        => await Client().PostAsJsonAsync("/api/auth/verify-email", new { token });

    private async Task<HttpResponseMessage> ResendAsync(string email)
        => await Client().PostAsJsonAsync("/api/auth/resend-verification", new { email });

    private async Task<List<EmailOutboxMessage>> OutboxFor(string email)
    {
        await using var db = NewDb();
        return await db.EmailOutbox.AsNoTracking().Where(m => m.To == email).OrderBy(m => m.CreatedAt).ToListAsync();
    }

    /// <summary>从最新一封验证邮件的 VerifyUrl 中取出 token 参数(与 E2E 读取口径一致)。</summary>
    private async Task<string> TokenFromLatestMail(string email)
    {
        var mails = await OutboxFor(email);
        var model = JsonSerializer.Deserialize<Dictionary<string, string>>(mails[^1].ModelJson)!;
        var query = new Uri(model["VerifyUrl"]).Query.TrimStart('?');
        var pair = query.Split('&').Select(p => p.Split('=', 2)).First(p => p[0] == "token");
        return Uri.UnescapeDataString(pair[1]);
    }

    private async Task<Guid> SeedUnverifiedUserAsync(string email, DateTimeOffset? createdAt = null)
    {
        _emails.Add(email);
        await using var db = NewDb();
        var user = new AppUser(email, "S05 Seeded", "x-hash");
        db.Users.Add(user);
        await db.SaveChangesAsync();
        if (createdAt is { } at)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE identity.users SET \"CreatedAt\" = {at} WHERE \"Id\" = {user.Id}");
        }
        return user.Id;
    }
}
