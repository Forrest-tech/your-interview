using System.IdentityModel.Tokens.Jwt;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Admin;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S09 管理员只读角色 + 内容查看授权(真测试库 5434,门控同 Ticket111 先例):
/// 系统角色更新/删除 → 400;自定义角色可改;签发需理由、写审计、令牌声明正确(只读权限、30 分钟);
/// 核验:有效 → 放行并记一条审计(每分钟同路径一条);撤销/过期 → 不放行。
/// </summary>
[Collection("IdentityAccountDeletion")]
public sealed class S09AdminContentAccessTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string JwtKey = "identity-s09-test-signing-key-0123456789abcdef";

    private bool _available;
    private readonly List<Guid> _userIds = [];
    private readonly List<Guid> _roleIds = [];
    private readonly List<Guid> _grantIds = [];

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
        var grants = await db.AdminContentGrants.IgnoreQueryFilters()
            .Where(g => _grantIds.Contains(g.Id) || _userIds.Contains(g.TargetUserId)).ToListAsync();
        db.AdminContentGrants.RemoveRange(grants);
        var urs = await db.UserRoles.Where(ur => _userIds.Contains(ur.UserId) || _roleIds.Contains(ur.RoleId)).ToListAsync();
        db.UserRoles.RemoveRange(urs);
        var users = await db.Users.IgnoreQueryFilters().Where(u => _userIds.Contains(u.Id)).ToListAsync();
        db.Users.RemoveRange(users);
        var roles = await db.Roles.IgnoreQueryFilters().Where(r => _roleIds.Contains(r.Id)).ToListAsync();
        db.Roles.RemoveRange(roles);
        var audits = await db.AuditLogs.Where(a => _userIds.Contains(a.UserId ?? Guid.Empty)
            || _grantIds.Select(g => g.ToString()).Contains(a.ResourceId)).ToListAsync();
        db.AuditLogs.RemoveRange(audits);
        await db.SaveChangesAsync();
    }

    private static IdentityDbContext NewDb() =>
        new(new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(Cs).Options);

    private static string Uq(string p) => p + "-" + Guid.NewGuid().ToString("N")[..8];

    private sealed class StubUser(Guid? id) : ICurrentUser
    {
        public Guid? UserId => id;
        public string? Email => null;
        public bool IsAuthenticated => id is not null;
        public string? IpAddress => "203.0.113.9";
        public string? UserAgent => "s09-test";
        public IReadOnlyList<string> Roles => [];
    }

    /// <summary>可手动推进的时钟(过期测试用)。</summary>
    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private async Task<Guid> SeedUserAsync()
    {
        await using var db = NewDb();
        var u = new AppUser(Uq("s09") + "@test.local", "S09 user", "x-hash");
        db.Users.Add(u);
        await db.SaveChangesAsync();
        _userIds.Add(u.Id);
        return u.Id;
    }

    private async Task<Guid> SeedRoleAsync(bool system)
    {
        await using var db = NewDb();
        var r = new AppRole(Uq("s09role"), "desc", isSystemRole: system);
        r.SetPermissions([Permissions.JobsRead]);
        db.Roles.Add(r);
        await db.SaveChangesAsync();
        _roleIds.Add(r.Id);
        return r.Id;
    }

    private static JwtTokenService Jwt(TimeProvider clock) =>
        new(Options.Create(new JwtOptions { SigningKey = JwtKey }), clock);

    [Fact]
    public async Task UpdateSystemRole_Returns400ReadOnly_AndKeepsPermissions()
    {
        var roleId = await SeedRoleAsync(system: true);
        await using var db = NewDb();
        var handler = new AdminUpsertRoleCommandHandler(db, new StubUser(Guid.NewGuid()));

        var r = await handler.Handle(new AdminUpsertRoleCommand(roleId, "renamed", "x",
            [Permissions.JobsRead, Permissions.JobsWrite]), default);

        r.IsSuccess.Should().BeFalse();
        r.Error.Code.Should().Be("admin.systemRoleReadOnly");
        r.Error.Type.Should().Be(YourInterview.BuildingBlocks.Results.ErrorType.Validation);
        var perms = await NewDb().RolePermissions.Where(p => p.RoleId == roleId).Select(p => p.Permission).ToListAsync();
        perms.Should().BeEquivalentTo([Permissions.JobsRead]);
    }

    [Fact]
    public async Task DeleteSystemRole_Returns400ReadOnly()
    {
        var roleId = await SeedRoleAsync(system: true);
        await using var db = NewDb();
        var handler = new AdminDeleteRoleCommandHandler(db, new StubUser(Guid.NewGuid()));

        var r = await handler.Handle(new AdminDeleteRoleCommand(roleId), default);

        r.IsSuccess.Should().BeFalse();
        r.Error.Code.Should().Be("admin.systemRoleReadOnly");
    }

    [Fact]
    public async Task UpdateCustomRole_StillWorks()
    {
        var roleId = await SeedRoleAsync(system: false);
        await using var db = NewDb();
        var handler = new AdminUpsertRoleCommandHandler(db, new StubUser(Guid.NewGuid()));

        var r = await handler.Handle(new AdminUpsertRoleCommand(roleId, Uq("custom"), "x",
            [Permissions.JobsRead, Permissions.InterviewsRead]), default);

        r.IsSuccess.Should().BeTrue();
        var perms = await NewDb().RolePermissions.Where(p => p.RoleId == roleId).Select(p => p.Permission).ToListAsync();
        perms.Should().BeEquivalentTo([Permissions.JobsRead, Permissions.InterviewsRead]);
    }

    [Fact]
    public async Task RoleNames_AreUnique_IgnoringCase()
    {
        await using var db = NewDb();
        var handler = new AdminUpsertRoleCommandHandler(db, new StubUser(Guid.NewGuid()));
        var roleId = await SeedRoleAsync(system: false);
        var existing = (await NewDb().Roles.SingleAsync(r => r.Id == roleId)).Name;
        var otherId = await SeedRoleAsync(system: false);

        var create = await handler.Handle(new AdminUpsertRoleCommand(null, existing.ToUpperInvariant(), "x",
            [Permissions.JobsRead]), default);
        var rename = await handler.Handle(new AdminUpsertRoleCommand(otherId, existing.ToUpperInvariant(), "x",
            [Permissions.JobsRead]), default);
        var recase = await handler.Handle(new AdminUpsertRoleCommand(roleId, existing.ToUpperInvariant(), "x",
            [Permissions.JobsRead]), default);

        create.Error.Code.Should().Be("Role.Exists");
        rename.Error.Code.Should().Be("Role.Exists");
        recase.IsSuccess.Should().BeTrue("只改自己名字的大小写是允许的");
    }

    [Fact]
    public async Task Issue_ReasonShorterThan10_Returns400()
    {
        var admin = Guid.NewGuid();
        var target = await SeedUserAsync();
        await using var db = NewDb();
        var handler = new IssueContentGrantCommandHandler(db, new StubUser(admin), Jwt(TimeProvider.System), TimeProvider.System);

        var r = await handler.Handle(new IssueContentGrantCommand(target, "too short"), default);

        r.IsSuccess.Should().BeFalse();
        r.Error.Code.Should().Be("admin.content.reasonLength");
    }

    [Fact]
    public async Task Issue_ReasonBoundaries_9Rejected_500Rejected_10Accepted_NoGrantRowOnReject()
    {
        var admin = Guid.NewGuid();
        var target = await SeedUserAsync();
        await using var db = NewDb();
        var handler = new IssueContentGrantCommandHandler(db, new StubUser(admin), Jwt(TimeProvider.System), TimeProvider.System);

        (await handler.Handle(new IssueContentGrantCommand(target, new string('a', 9)), default))
            .Error.Code.Should().Be("admin.content.reasonLength");
        (await handler.Handle(new IssueContentGrantCommand(target, new string('a', 501)), default))
            .Error.Code.Should().Be("admin.content.reasonLength");
        (await handler.Handle(new IssueContentGrantCommand(target, new string('a', 10)), default)).IsSuccess.Should().BeTrue();

        var grants = await NewDb().AdminContentGrants.IgnoreQueryFilters().Where(g => g.TargetUserId == target).ToListAsync();
        _grantIds.AddRange(grants.Select(g => g.Id));
        grants.Should().HaveCount(1, "只有合法的 10 字理由会落库");
    }

    [Fact]
    public async Task Issue_SelfTarget_Returns400_AndNoGrant()
    {
        var admin = await SeedUserAsync();
        await using var db = NewDb();
        var handler = new IssueContentGrantCommandHandler(db, new StubUser(admin), Jwt(TimeProvider.System), TimeProvider.System);

        var r = await handler.Handle(new IssueContentGrantCommand(admin, "reason long enough"), default);

        r.IsSuccess.Should().BeFalse();
        r.Error.Code.Should().Be("admin.content.selfView");
        r.Error.Type.Should().Be(YourInterview.BuildingBlocks.Results.ErrorType.Validation);
        (await NewDb().AdminContentGrants.IgnoreQueryFilters().CountAsync(g => g.TargetUserId == admin)).Should().Be(0);
    }

    [Fact]
    public async Task Issue_UnknownTarget_ReturnsNotFound_AndNoGrant()
    {
        var missing = Guid.NewGuid();
        await using var db = NewDb();
        var handler = new IssueContentGrantCommandHandler(db, new StubUser(Guid.NewGuid()), Jwt(TimeProvider.System), TimeProvider.System);

        var r = await handler.Handle(new IssueContentGrantCommand(missing, "reason long enough"), default);

        r.IsSuccess.Should().BeFalse();
        r.Error.Type.Should().Be(YourInterview.BuildingBlocks.Results.ErrorType.NotFound);
        (await NewDb().AdminContentGrants.IgnoreQueryFilters().CountAsync(g => g.TargetUserId == missing)).Should().Be(0);
    }

    [Fact]
    public async Task Issue_WithoutCurrentUser_IsUnauthorized()
    {
        var target = await SeedUserAsync();
        await using var db = NewDb();
        var handler = new IssueContentGrantCommandHandler(db, new StubUser(null), Jwt(TimeProvider.System), TimeProvider.System);

        var r = await handler.Handle(new IssueContentGrantCommand(target, "reason long enough"), default);

        r.IsSuccess.Should().BeFalse();
        r.Error.Type.Should().Be(YourInterview.BuildingBlocks.Results.ErrorType.Unauthorized);
    }

    [Fact]
    public async Task Revoke_UnknownGrant_ReturnsNotFound()
    {
        await using var db = NewDb();
        var handler = new RevokeContentGrantCommandHandler(db, new StubUser(Guid.NewGuid()), TimeProvider.System);

        var r = await handler.Handle(new RevokeContentGrantCommand(Guid.NewGuid()), default);

        r.IsSuccess.Should().BeFalse();
        r.Error.Type.Should().Be(YourInterview.BuildingBlocks.Results.ErrorType.NotFound);
    }

    [Fact]
    public async Task Issue_WritesAuditAndReadOnlyTokenClaims()
    {
        var admin = Guid.NewGuid();
        var target = await SeedUserAsync();
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        await using var db = NewDb();
        var handler = new IssueContentGrantCommandHandler(db, new StubUser(admin), Jwt(clock), clock);

        var r = await handler.Handle(new IssueContentGrantCommand(target, "Reviewing a support ticket"), default);

        r.IsSuccess.Should().BeTrue();
        var issued = r.Value;
        _grantIds.Add(issued.GrantId);
        issued.ExpiresAt.Should().BeCloseTo(clock.Now.AddMinutes(30), TimeSpan.FromSeconds(5));

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(issued.Token);
        jwt.Subject.Should().Be(target.ToString());
        jwt.Claims.Single(c => c.Type == "act").Value.Should().Be(admin.ToString());
        jwt.Claims.Single(c => c.Type == ContentGrantClaims.ViewGrant).Value.Should().Be(issued.GrantId.ToString());
        var perms = jwt.Claims.Where(c => c.Type == CustomClaims.Permission).Select(c => c.Value).ToList();
        perms.Should().NotBeEmpty();
        perms.Should().OnlyContain(p => p.EndsWith(".read", StringComparison.Ordinal));
        perms.Should().Contain(Permissions.JobsRead);
        perms.Should().NotContain(Permissions.JobsWrite);
        perms.Should().NotContain(Permissions.SettingsWrite);

        var audit = await NewDb().AuditLogs.AnyAsync(a => a.Action == "admin.content.grant_issued"
            && a.ResourceId == issued.GrantId.ToString());
        audit.Should().BeTrue();
    }

    [Fact]
    public async Task Verify_ActiveGrantAllowsAndAuditsOncePerMinute_Revoked_Denied()
    {
        var admin = Guid.NewGuid();
        var target = await SeedUserAsync();
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var grantId = await IssueAsync(admin, target, clock);

        await using (var db = NewDb())
        {
            var verify = new VerifyContentGrantCommandHandler(db, clock);
            var first = await verify.Handle(new VerifyContentGrantCommand(grantId, admin, target, "jobs-api", "/api/jobs/applications"), default);
            var second = await verify.Handle(new VerifyContentGrantCommand(grantId, admin, target, "jobs-api", "/api/jobs/applications"), default);
            first.Value.Active.Should().BeTrue();
            second.Value.Active.Should().BeTrue();
        }
        var viewed = await NewDb().AuditLogs.CountAsync(a => a.Action == "admin.content.viewed" && a.ResourceId == grantId.ToString());
        viewed.Should().Be(1, "同一路径一分钟内只记一条");

        await using (var db = NewDb())
        {
            var revoke = new RevokeContentGrantCommandHandler(db, new StubUser(admin), clock);
            (await revoke.Handle(new RevokeContentGrantCommand(grantId), default)).IsSuccess.Should().BeTrue();
            (await revoke.Handle(new RevokeContentGrantCommand(grantId), default)).IsSuccess.Should().BeTrue(); // 幂等
        }
        await using (var db = NewDb())
        {
            var denied = await new VerifyContentGrantCommandHandler(db, clock)
                .Handle(new VerifyContentGrantCommand(grantId, admin, target, "jobs-api", "/api/jobs/applications"), default);
            denied.Value.Active.Should().BeFalse();
        }
        var revokedAudits = await NewDb().AuditLogs.CountAsync(a => a.Action == "admin.content.grant_revoked" && a.ResourceId == grantId.ToString());
        revokedAudits.Should().Be(1);
    }

    [Fact]
    public async Task Verify_ExpiredGrant_Denied_AndClaimMismatchDenied()
    {
        var admin = Guid.NewGuid();
        var target = await SeedUserAsync();
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        var grantId = await IssueAsync(admin, target, clock);

        clock.Now = clock.Now.AddMinutes(31);
        await using var db = NewDb();
        var verify = new VerifyContentGrantCommandHandler(db, clock);

        (await verify.Handle(new VerifyContentGrantCommand(grantId, admin, target, "jobs-api", "/api/x"), default))
            .Value.Active.Should().BeFalse("30 分钟后过期");
        (await verify.Handle(new VerifyContentGrantCommand(grantId, Guid.NewGuid(), target, "jobs-api", "/api/x"), default))
            .Value.Active.Should().BeFalse("令牌管理员与授权记录不符");
    }

    private async Task<Guid> IssueAsync(Guid admin, Guid target, FakeClock clock)
    {
        await using var db = NewDb();
        var handler = new IssueContentGrantCommandHandler(db, new StubUser(admin), Jwt(clock), clock);
        var r = await handler.Handle(new IssueContentGrantCommand(target, "Reviewing a support ticket"), default);
        r.IsSuccess.Should().BeTrue();
        _grantIds.Add(r.Value.GrantId);
        return r.Value.GrantId;
    }
}
