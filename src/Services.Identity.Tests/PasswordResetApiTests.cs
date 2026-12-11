using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MediatR;
using YourInterview.BuildingBlocks.Email;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using Xunit;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S06 忘记密码 / 重置密码(宿主级,真测试库 5434):未知邮箱 202 且不发信;已知邮箱 202 并入出站表;
/// 重置成功后旧刷新令牌失效、新密码可登录;复用 400;过期 410;弱密码 400;同一用户每小时最多 3 封;
/// 新请求作废旧链接;Google 式(不可用哈希)账号可凭重置设首个密码。测试库不可达时整类跳过。
/// </summary>
[Collection("IdentityEmailEnv")]
public sealed class PasswordResetApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string Password = "Passw0rd-S06-test";
    private const string NewPassword = "N3wPassw0rd-S06-test";
    private const string SigningKey = "identity-s06-test-signing-key-0123456789abcdef";

    private WebApplicationFactory<Program>? _factory;
    private bool _available;
    private readonly List<string> _emails = [];

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (!_available) return;

        Environment.SetEnvironmentVariable("ConnectionStrings__Identity", Cs);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Email__Provider", "Log");
        // 人机验证在本类不测(S07 专测);Development 下可关闭。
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
                    // 同 MediatR:校验器也只扫描入口程序集(测试进程),须补注册 Identity 的校验器,
                    // 否则弱密码等校验静默跳过(ServiceDefaults.RegisterValidators 的已知口径)。
                    services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(ForgotPasswordCommand).Assembly));
                    services.AddScoped<IValidator<ForgotPasswordCommand>, ForgotPasswordCommandValidator>();
                    services.AddScoped<IValidator<ResetPasswordCommand>, ResetPasswordCommandValidator>();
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
        db.PasswordResetTokens.RemoveRange(await db.PasswordResetTokens.Where(t => ids.Contains(t.UserId)).ToListAsync());
        db.EmailVerificationTokens.RemoveRange(await db.EmailVerificationTokens.Where(t => ids.Contains(t.UserId)).ToListAsync());
        db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(m => _emails.Contains(m.To)).ToListAsync());
        db.AuditLogs.RemoveRange(await db.AuditLogs.Where(a => a.UserId != null && ids.Contains(a.UserId.Value)).ToListAsync());
        db.RefreshTokens.RemoveRange(await db.RefreshTokens.Where(t => ids.Contains(t.UserId)).ToListAsync());
        db.Users.RemoveRange(users);
        await db.SaveChangesAsync();
    }

    // ---------- 忘记密码 ----------

    [Fact]
    public async Task Forgot_for_an_unknown_email_is_202_and_queues_nothing()
    {
        if (!_available) return;
        var email = NewEmail();

        (await ForgotAsync(email)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        (await OutboxFor(email)).Should().BeEmpty("未知邮箱不得发信");
    }

    [Fact]
    public async Task Forgot_for_a_known_email_is_202_and_queues_one_reset_mail()
    {
        if (!_available) return;
        var email = NewEmail();
        await SeedVerifiedUserAsync(email, Password);

        (await ForgotAsync(email)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        var mails = await OutboxFor(email);
        mails.Should().ContainSingle();
        mails[0].Template.Should().Be("reset-password");
        var model = JsonSerializer.Deserialize<Dictionary<string, string>>(mails[0].ModelJson)!;
        model["ResetUrl"].Should().Contain("/reset-password?token=");
    }

    [Fact]
    public async Task Forgot_is_capped_at_three_mails_per_hour_and_the_fourth_is_not_queued()
    {
        if (!_available) return;
        var email = NewEmail();
        await SeedVerifiedUserAsync(email, Password);
        for (var i = 0; i < 3; i++)
            (await ForgotAsync(email)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        (await ForgotAsync(email)).StatusCode.Should().Be(HttpStatusCode.Accepted, "超限仍返回 202,不泄露状态");

        (await OutboxFor(email)).Should().HaveCount(3, "第 4 次请求不得入队");
    }

    [Fact]
    public async Task A_newer_reset_link_invalidates_the_older_one()
    {
        if (!_available) return;
        var email = NewEmail();
        await SeedVerifiedUserAsync(email, Password);
        await ForgotAsync(email);
        var first = await TokenFromLatestMail(email);
        await ForgotAsync(email);
        var second = await TokenFromLatestMail(email);

        (await ResetAsync(first, NewPassword)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "旧链接已作废");
        (await ResetAsync(second, NewPassword)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // ---------- 重置密码 ----------

    [Fact]
    public async Task Reset_sets_the_new_password_revokes_old_sessions_and_audits()
    {
        if (!_available) return;
        var email = NewEmail();
        var refresh = await LoginRefreshTokenAsync(email, Password);
        await ForgotAsync(email);
        var token = await TokenFromLatestMail(email);

        (await ResetAsync(token, NewPassword)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await LoginAsync(email, Password)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "旧密码失效");
        (await LoginAsync(email, NewPassword)).StatusCode.Should().Be(HttpStatusCode.OK, "新密码可登录");
        (await RefreshAsync(refresh)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "旧刷新令牌已随重置撤销");

        await using var db = NewDb();
        (await db.AuditLogs.AsNoTracking().AnyAsync(a => a.Action == "auth.password_reset" && a.Success)).Should().BeTrue();
    }

    [Fact]
    public async Task Reusing_a_reset_token_returns_400()
    {
        if (!_available) return;
        var email = NewEmail();
        await SeedVerifiedUserAsync(email, Password);
        await ForgotAsync(email);
        var token = await TokenFromLatestMail(email);
        (await ResetAsync(token, NewPassword)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await ResetAsync(token, "An0ther-Passw0rd-S06")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Expired_reset_token_returns_410()
    {
        if (!_available) return;
        var email = NewEmail();
        var userId = await SeedVerifiedUserAsync(email, Password);
        var raw = TokenHasher.CreateRaw(32);
        var now = DateTimeOffset.UtcNow;
        await using (var db = NewDb())
        {
            db.PasswordResetTokens.Add(new PasswordResetToken(
                userId, TokenHasher.Hash(raw), now.AddMinutes(-1), now.AddMinutes(-31), null));
            await db.SaveChangesAsync();
        }

        (await ResetAsync(raw, NewPassword)).StatusCode.Should().Be((HttpStatusCode)410);
    }

    [Fact]
    public async Task Unknown_reset_token_returns_400()
    {
        if (!_available) return;
        (await ResetAsync(TokenHasher.CreateRaw(32), NewPassword)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Weak_new_password_returns_400_and_leaves_the_token_usable()
    {
        if (!_available) return;
        var email = NewEmail();
        await SeedVerifiedUserAsync(email, Password);
        await ForgotAsync(email);
        var token = await TokenFromLatestMail(email);

        (await ResetAsync(token, "short")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ResetAsync(token, NewPassword)).StatusCode.Should().Be(HttpStatusCode.NoContent,
            "校验失败发生在消费令牌之前,令牌仍可用");
    }

    [Fact]
    public async Task Google_style_account_with_an_unusable_hash_can_set_a_first_password()
    {
        if (!_available) return;
        var email = NewEmail();
        await SeedVerifiedUserAsync(email, passwordHash: "!google-no-password-" + Guid.NewGuid().ToString("N"));
        await ForgotAsync(email);
        var token = await TokenFromLatestMail(email);

        (await ResetAsync(token, NewPassword)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await LoginAsync(email, NewPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Reset_marks_an_unverified_email_as_verified()
    {
        if (!_available) return;
        var email = NewEmail();
        await SeedUnverifiedUserAsync(email, Password);
        await ForgotAsync(email);
        var token = await TokenFromLatestMail(email);

        (await ResetAsync(token, NewPassword)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await using var db = NewDb();
        (await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == email)).IsEmailVerified.Should().BeTrue();
    }

    // ---------- 辅助 ----------

    private static IdentityDbContext NewDb()
        => new(new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(Cs).Options);

    private static string NewEmail() => $"s06-{Guid.NewGuid():N}@test.local";

    private HttpClient Client() => _factory!.CreateClient();

    private async Task<HttpResponseMessage> ForgotAsync(string email)
        => await Client().PostAsJsonAsync("/api/auth/forgot-password", new { email });

    private async Task<HttpResponseMessage> ResetAsync(string token, string newPassword)
        => await Client().PostAsJsonAsync("/api/auth/reset-password", new { token, newPassword });

    private async Task<HttpResponseMessage> LoginAsync(string email, string password)
        => await Client().PostAsJsonAsync("/api/auth/login", new { email, password });

    private async Task<HttpResponseMessage> RefreshAsync(string refreshToken)
        => await Client().PostAsJsonAsync("/api/auth/refresh", new { refreshToken });

    /// <summary>登录并取出刷新令牌(用户须已验证)。</summary>
    private async Task<string> LoginRefreshTokenAsync(string email, string password)
    {
        await SeedVerifiedUserAsync(email, password);
        var response = await LoginAsync(email, password);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("tokens").GetProperty("refreshToken").GetString()!;
    }

    private async Task<List<EmailOutboxMessage>> OutboxFor(string email)
    {
        await using var db = NewDb();
        return await db.EmailOutbox.AsNoTracking().Where(m => m.To == email).OrderBy(m => m.CreatedAt).ToListAsync();
    }

    /// <summary>从最新一封重置邮件的 ResetUrl 中取出 token 参数(与 E2E 读取口径一致)。</summary>
    private async Task<string> TokenFromLatestMail(string email)
    {
        var mails = await OutboxFor(email);
        var model = JsonSerializer.Deserialize<Dictionary<string, string>>(mails[^1].ModelJson)!;
        var query = new Uri(model["ResetUrl"]).Query.TrimStart('?');
        var pair = query.Split('&').Select(p => p.Split('=', 2)).First(p => p[0] == "token");
        return Uri.UnescapeDataString(pair[1]);
    }

    private async Task<Guid> SeedVerifiedUserAsync(string email, string? password = null, string? passwordHash = null)
    {
        var id = await SeedUserAsync(email, passwordHash ?? HashPassword(password!));
        await using var db = NewDb();
        var user = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == id);
        user.MarkEmailVerified(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedUnverifiedUserAsync(string email, string password)
        => await SeedUserAsync(email, HashPassword(password));

    private async Task<Guid> SeedUserAsync(string email, string passwordHash)
    {
        _emails.Add(email);
        await using var db = NewDb();
        var user = new AppUser(email, "S06 Seeded", passwordHash);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>用宿主同一个哈希器生成哈希,保证种子账号能用同一密码登录。</summary>
    private string HashPassword(string password)
    {
        using var scope = _factory!.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(password);
    }
}
