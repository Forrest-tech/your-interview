using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// 服务账号登录不受 Turnstile 约束,但公开登录仍然必须人机验证;服务账号播种幂等且不泄露密码。
/// 处理器直连测试库(端口 5434,由 TEST_DB_CONNECTION 覆盖;绝不使用 5432)。
/// </summary>
public sealed class ServiceAccountLoginTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private const string ServicePassword = "Service-Passw0rd-SVC!";
    private const string HumanPassword = "Human-Passw0rd-SVC!";
    private const string TestIp = "198.51.100.21";
    private const string JwtKey = "svc-acct-test-signing-key-0123456789abcdef0123456789";

    private readonly string _ua = "svc-ua-" + Guid.NewGuid().ToString("N");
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
        var audits = await db.AuditLogs.Where(a => a.UserAgent == _ua).ToListAsync();
        db.AuditLogs.RemoveRange(audits);
        var tokens = await db.RefreshTokens.Where(t => _userIds.Contains(t.UserId)).ToListAsync();
        db.RefreshTokens.RemoveRange(tokens);
        var userRoles = await db.UserRoles.Where(ur => _userIds.Contains(ur.UserId)).ToListAsync();
        db.UserRoles.RemoveRange(userRoles);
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

    private static async Task<AppRole> ServiceRoleAsync(IdentityDbContext db)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Name == Roles.Service);
        if (role is not null) return role;
        role = new AppRole(Roles.Service, "test", isSystemRole: true);
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        return role;
    }

    private async Task<AppUser> SeedUserAsync(IdentityDbContext db, string password, bool service)
    {
        var user = new AppUser(Uq(service ? "svc" : "human"), "Svc Test", new Argon2PasswordHasher().Hash(password));
        user.MarkEmailVerified(DateTimeOffset.UtcNow);
        if (service) user.AssignRole((await ServiceRoleAsync(db)).Id);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        _userIds.Add(user.Id);
        return user;
    }

    private LoginCommandHandler BuildLogin(IdentityDbContext db, ITurnstileVerifier turnstile) =>
        new(db, new Argon2PasswordHasher(), BuildAuthBuilder(db), new FakeCurrentUser(_ua),
            turnstile, NullLogger<LoginCommandHandler>.Instance);

    private static AuthResponseBuilder BuildAuthBuilder(IdentityDbContext db)
    {
        var jwtOptions = new JwtOptions { SigningKey = JwtKey };
        var jwt = new JwtTokenService(Options.Create(jwtOptions), TimeProvider.System);
        return new AuthResponseBuilder(db, jwt, new UserPermissionResolver(db),
            Options.Create(jwtOptions), TimeProvider.System);
    }

    [Fact]
    public async Task ServiceLogin_WithoutTurnstileToken_IssuesToken_ForServiceAccount()
    {
        if (!_available) return;
        await using var db = NewDb();
        var svc = await SeedUserAsync(db, ServicePassword, service: true);
        var ts = new FakeTurnstile(result: false); // 即使人机校验会失败,服务登录也不应调用它

        var result = await BuildLogin(db, ts).Handle(
            new ServiceLoginCommand(svc.Email, ServicePassword, Device: _ua), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Tokens.AccessToken.Should().NotBeNullOrWhiteSpace();
        ts.Calls.Should().Be(0, "服务登录不经过 Turnstile");
    }

    [Fact]
    public async Task ServiceLogin_ForOrdinaryUser_IssuesNoToken_EvenWithCorrectPassword()
    {
        if (!_available) return;
        await using var db = NewDb();
        var human = await SeedUserAsync(db, HumanPassword, service: false);

        var result = await BuildLogin(db, new FakeTurnstile(result: false)).Handle(
            new ServiceLoginCommand(human.Email, HumanPassword, Device: _ua), default);

        result.IsSuccess.Should().BeFalse("服务端点只接受持有 Service 角色的账号");
        result.Error.Type.Should().Be(ErrorType.Unauthorized);
    }

    [Fact]
    public async Task PublicLogin_WithoutTurnstileToken_IsRefused_ForServiceAccount()
    {
        if (!_available) return;
        await using var db = NewDb();
        var svc = await SeedUserAsync(db, ServicePassword, service: true);
        var ts = new FakeTurnstile(result: false);

        var result = await BuildLogin(db, ts).Handle(
            new LoginCommand(svc.Email, ServicePassword, Device: _ua, TurnstileToken: null), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(AuthErrors.BotCheckFailedCode, "公开登录的人机校验不因服务账号而豁免");
        ts.Calls.Should().Be(1);
    }

    [Fact]
    public async Task PublicLogin_WithoutTurnstileToken_IsRefused_ForOrdinaryUser()
    {
        if (!_available) return;
        await using var db = NewDb();
        var human = await SeedUserAsync(db, HumanPassword, service: false);
        var ts = new FakeTurnstile(result: false);

        var result = await BuildLogin(db, ts).Handle(
            new LoginCommand(human.Email, HumanPassword, Device: _ua, TurnstileToken: null), default);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(AuthErrors.BotCheckFailedCode);
    }

    [Fact]
    public async Task SeedServiceAccount_CreatesOnce_AndLeavesExistingAccountAlone_WithoutLoggingPassword()
    {
        if (!_available) return;
        var email = Uq("svc-seed");
        var logger = new CapturingLogger();
        var hasher = new Argon2PasswordHasher();

        await using (var db = NewDb())
        {
            // 播种器要求 Service 角色已存在(生产由角色种子保证);干净测试库里先确保它存在。
            await ServiceRoleAsync(db);
            (await IdentityDbSeeder.EnsureServiceAccountAsync(db, hasher, email, ServicePassword, logger)).Should().BeTrue();
        }
        await using (var db = NewDb())
        {
            var created = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == AppUser.Normalize(email));
            _userIds.Add(created.Id);
            var roleId = (await ServiceRoleAsync(db)).Id;
            (await db.UserRoles.AnyAsync(ur => ur.UserId == created.Id && ur.RoleId == roleId)).Should().BeTrue();
            hasher.Verify(ServicePassword, created.PasswordHash).Should().BeTrue();
            var hashBefore = created.PasswordHash;

            // 第二次:已存在,不新建、不改密码
            (await IdentityDbSeeder.EnsureServiceAccountAsync(db, hasher, email, "Another-Passw0rd-SVC!", logger)).Should().BeFalse();
            var count = await db.Users.IgnoreQueryFilters().CountAsync(u => u.Email == AppUser.Normalize(email));
            count.Should().Be(1);
            var reloaded = await db.Users.AsNoTracking().IgnoreQueryFilters().SingleAsync(u => u.Id == created.Id);
            reloaded.PasswordHash.Should().Be(hashBefore);
        }

        logger.All.Should().NotContain(m => m.Contains(ServicePassword) || m.Contains("Another-Passw0rd-SVC!"),
            "服务账号密码不得出现在日志中");
    }

    [Fact]
    public async Task SeedServiceAccount_DoesNothing_WhenNotConfigured()
    {
        if (!_available) return;
        await using var db = NewDb();
        (await IdentityDbSeeder.EnsureServiceAccountAsync(db, new Argon2PasswordHasher(), null, null, new CapturingLogger()))
            .Should().BeFalse();
    }

    private sealed class FakeTurnstile(bool result) : ITurnstileVerifier
    {
        public int Calls { get; private set; }

        public Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default)
        {
            Calls++;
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

    private sealed class CapturingLogger : ILogger
    {
        public List<string> All { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => All.Add(formatter(state, exception));
    }
}
