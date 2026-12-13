using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Admin;
using YourInterview.Services.Identity.Application.Account;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;

// 管理端统计是全库 24 小时窗口,测试库由多个测试类共享。
// 该用例用"写入前后差值"断言,若与其它写入 auth.login.failed 的测试并行,差值会被串扰(曾出现 3≠2)。
// 因此整个 Identity 测试程序集串行执行。断言不放宽,只消除并行干扰。
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S07:Turnstile 服务端校验 + auth.login.failed 审计。
/// 处理器直连测试库(端口 5434,由 TEST_DB_CONNECTION 覆盖;绝不使用 5432)。
/// 每个用例的审计行用唯一 User-Agent 标记,清理时只删本用例产生的行。
/// </summary>
public sealed class S07TurnstileAuthTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private const string CorrectPassword = "Correct-Passw0rd-S07!";
    private const string WrongPassword = "Wrong-Passw0rd-S07!";
    private const string TestIp = "198.51.100.9";
    private const string JwtKey = "s07-test-signing-key-0123456789abcdef0123456789";

    private readonly string _ua = "s07-ua-" + Guid.NewGuid().ToString("N");
    private readonly List<Guid> _userIds = [];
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
        var auditRows = await db.AuditLogs
            .Where(a => a.UserAgent == _ua || (a.UserId != null && _userIds.Contains(a.UserId.Value)))
            .ToListAsync();
        db.AuditLogs.RemoveRange(auditRows);
        var tokens = await db.RefreshTokens.Where(t => _userIds.Contains(t.UserId)).ToListAsync();
        db.RefreshTokens.RemoveRange(tokens);
        var users = await db.Users.IgnoreQueryFilters().Where(u => _userIds.Contains(u.Id)).ToListAsync();
        db.Users.RemoveRange(users);
        await db.SaveChangesAsync();
    }

    private static IdentityDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(Cs).Options;
        return new IdentityDbContext(opts);
    }

    private static string Uq(string p) => p + "-" + Guid.NewGuid().ToString("N")[..8] + "@test.local";

    private async Task<AppUser> SeedUserAsync(IdentityDbContext db)
    {
        var user = new AppUser(Uq("s07"), "S07 User", new Argon2PasswordHasher().Hash(CorrectPassword));
        user.MarkEmailVerified(DateTimeOffset.UtcNow); // S05:未验证账号登录会被 403,种子账号须视为已验证
        db.Users.Add(user);
        await db.SaveChangesAsync();
        _userIds.Add(user.Id);
        return user;
    }

    private LoginCommandHandler BuildLogin(IdentityDbContext db, ITurnstileVerifier turnstile) =>
        new(db, new Argon2PasswordHasher(), BuildAuthBuilder(db), new FakeCurrentUser(_ua),
            turnstile, NullLogger<LoginCommandHandler>.Instance);

    private RegisterUserCommandHandler BuildRegister(IdentityDbContext db, ITurnstileVerifier turnstile) =>
        new(db, new Argon2PasswordHasher(),
            new VerificationMailer(db, Microsoft.Extensions.Options.Options.Create(new AppPublicOptions()),
                Microsoft.Extensions.Options.Options.Create(new EmailVerificationOptions())),
            TimeProvider.System, new FakeCurrentUser(_ua),
            turnstile, NullLogger<RegisterUserCommandHandler>.Instance);

    private static AuthResponseBuilder BuildAuthBuilder(IdentityDbContext db)
    {
        var jwtOptions = new JwtOptions { SigningKey = JwtKey };
        var jwt = new JwtTokenService(Options.Create(jwtOptions), TimeProvider.System);
        return new AuthResponseBuilder(db, jwt, new UserPermissionResolver(db),
            Options.Create(jwtOptions), TimeProvider.System);
    }

    private async Task<List<AuditLog>> FailedAudits(IdentityDbContext db) =>
        await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "auth.login.failed" && a.UserAgent == _ua)
            .ToListAsync();

    [Fact]
    public async Task Login_WithoutValidToken_IsRejectedBeforeCredentials_AndLeavesAccountUntouched()
    {
        if (!_available) return;
        await using var db = NewDb();
        var user = await SeedUserAsync(db);
        var ts = new FakeTurnstile(result: false);

        // 即使密码正确,缺失/无效的人机令牌也必须先被拒绝
        var result = await BuildLogin(db, ts).Handle(
            new LoginCommand(user.Email, CorrectPassword, null, TurnstileToken: null), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("auth.botCheckFailed");
        result.Error.Type.Should().Be(ErrorType.Validation, "ProblemDetails 映射为 400");
        ts.Calls.Should().Be(1);
        ts.LastToken.Should().BeNull();

        await using var verify = NewDb();
        var reloaded = await verify.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        reloaded.FailedLoginAttempts.Should().Be(0, "人机验证失败不计入账号失败次数");
        (await FailedAudits(verify)).Should().BeEmpty();
    }

    [Fact]
    public async Task Register_WithoutValidToken_CreatesNoAccount()
    {
        if (!_available) return;
        await using var db = NewDb();
        var email = Uq("s07-reg");
        var ts = new FakeTurnstile(result: false);

        var result = await BuildRegister(db, ts).Handle(
            new RegisterUserCommand(email, "Reg User", CorrectPassword, TurnstileToken: "bad-token"), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("auth.botCheckFailed");
        result.Error.Type.Should().Be(ErrorType.Validation);
        ts.LastToken.Should().Be("bad-token");

        await using var verify = NewDb();
        (await verify.Users.AsNoTracking().AnyAsync(u => u.Email == AppUser.Normalize(email))).Should().BeFalse();
    }

    [Fact]
    public async Task Register_WithValidToken_CreatesAccount()
    {
        if (!_available) return;
        await using var db = NewDb();
        var email = Uq("s07-ok");

        var result = await BuildRegister(db, new FakeTurnstile(result: true)).Handle(
            new RegisterUserCommand(email, "Reg OK", CorrectPassword, TurnstileToken: "good-token"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Email.Should().Be(AppUser.Normalize(email), "注册只回执,不签发令牌");
        await using var verify = NewDb();
        var created = await verify.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == AppUser.Normalize(email));
        _userIds.Add(created.Id);
        created.EmailVerifiedAt.Should().BeNull("S05:注册只建号,未验证前不签发会话");
    }

    [Fact]
    public async Task Login_WrongPassword_WritesAuthLoginFailedAuditRow_WithoutPassword()
    {
        if (!_available) return;
        await using var db = NewDb();
        var user = await SeedUserAsync(db);

        var result = await BuildLogin(db, new FakeTurnstile(result: true)).Handle(
            new LoginCommand(user.Email, WrongPassword, null, "good-token"), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Type.Should().Be(ErrorType.Unauthorized);

        await using var verify = NewDb();
        var audits = await FailedAudits(verify);
        audits.Should().HaveCount(1);
        var row = audits[0];
        row.UserId.Should().Be(user.Id);
        row.Resource.Should().Be("AppUser");
        row.ResourceId.Should().Be(user.Id.ToString());
        row.Detail.Should().Be("wrong_password");
        row.Success.Should().BeFalse();
        row.IpAddress.Should().Be(TestIp);
        row.UserAgent.Should().Be(_ua);
        row.Detail.Should().NotContain(WrongPassword);

        var reloaded = await verify.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        reloaded.FailedLoginAttempts.Should().Be(1);
    }

    [Fact]
    public async Task Login_LockedAccount_WritesAuditRow()
    {
        if (!_available) return;
        await using var db = NewDb();
        var user = await SeedUserAsync(db);
        for (var i = 0; i < 8; i++) user.RecordFailedLogin();   // 默认 8 次锁定
        await db.SaveChangesAsync();

        var result = await BuildLogin(db, new FakeTurnstile(result: true)).Handle(
            new LoginCommand(user.Email, CorrectPassword, null, "good-token"), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Type.Should().Be(ErrorType.Forbidden);

        await using var verify = NewDb();
        var audits = await FailedAudits(verify);
        audits.Should().ContainSingle(a => a.UserId == user.Id && a.Detail == "locked");
    }

    [Fact]
    public async Task Login_UnknownEmail_WritesAuditRow_WithoutUserId_AndSameMessage()
    {
        if (!_available) return;
        await using var db = NewDb();
        var unknown = Uq("s07-nobody");

        var result = await BuildLogin(db, new FakeTurnstile(result: true)).Handle(
            new LoginCommand(unknown, WrongPassword, null, "good-token"), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Type.Should().Be(ErrorType.Unauthorized);
        result.Error.Description.Should().Be("Incorrect email or password.", "统一文案,不泄露邮箱是否存在(S29:无请求语言时为 en)");

        await using var verify = NewDb();
        var audits = await FailedAudits(verify);
        audits.Should().ContainSingle(a => a.UserId == null && a.Detail == "unknown_account");
        audits.Should().OnlyContain(a => !a.Success);
    }

    [Fact]
    public async Task Login_WithValidTokenAndCorrectPassword_Succeeds_WithoutFailureAudit()
    {
        if (!_available) return;
        await using var db = NewDb();
        var user = await SeedUserAsync(db);

        var result = await BuildLogin(db, new FakeTurnstile(result: true)).Handle(
            new LoginCommand(user.Email, CorrectPassword, null, "good-token"), default);

        result.IsSuccess.Should().BeTrue();
        await using var verify = NewDb();
        (await FailedAudits(verify)).Should().BeEmpty();
    }

    [Fact]
    public async Task Admin_stats_counts_auth_login_failed_rows_written_by_failed_logins()
    {
        if (!_available) return;
        await using var db = NewDb();
        // 两个不同账号各错一次,避免触发账号锁定干扰计数
        var first = await SeedUserAsync(db);
        var second = await SeedUserAsync(db);

        // 统计是全库 24 小时窗口(测试库由多个测试类共享),因此用"写入前后差值"做精确断言,
        // 而不是绝对值。基线在两次错误登录之前读取。
        await using var before = NewDb();
        var baselineStats = new AdminStatsQueryHandler(before, TimeProvider.System, Options.Create(new AccountDeletionOptions()));
        var baseline = (await baselineStats.Handle(new AdminStatsQuery(), default)).Value.FailedLoginsLast24h;

        var turnstile = new FakeTurnstile(result: true);
        (await BuildLogin(db, turnstile).Handle(new LoginCommand(first.Email, WrongPassword, null, "t1"), default))
            .IsSuccess.Should().BeFalse();
        (await BuildLogin(db, turnstile).Handle(new LoginCommand(second.Email, WrongPassword, null, "t2"), default))
            .IsSuccess.Should().BeFalse();

        await using var after = NewDb();
        (await FailedAudits(after)).Should().HaveCount(2, "每次密码错误都必须写 auth.login.failed 审计行");
        var afterStats = new AdminStatsQueryHandler(after, TimeProvider.System, Options.Create(new AccountDeletionOptions()));
        var counted = (await afterStats.Handle(new AdminStatsQuery(), default)).Value.FailedLoginsLast24h;
        // 精确断言:统计增量必须恰好等于本用例写入的行数(2)
        (counted - baseline).Should().Be(2, "管理端统计必须逐条计入 auth.login.failed,不得多也不得少");
    }

    /// <summary>S07 测试用的人机验证桩:记录调用参数,返回预设结果。</summary>
    private sealed class FakeTurnstile(bool result) : ITurnstileVerifier
    {
        public int Calls { get; private set; }
        public string? LastToken { get; private set; }

        public Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default)
        {
            Calls++;
            LastToken = token;
            return Task.FromResult(result);
        }
    }

    private sealed class FakeCurrentUser(string userAgent) : ICurrentUser
    {
        public Guid? UserId => null;
        public string? Email => null;
        public bool IsAuthenticated => false;
        public string? IpAddress => TestIp;
        public string? UserAgent => userAgent;
        public IReadOnlyList<string> Roles { get; } = Array.Empty<string>();
    }
}
