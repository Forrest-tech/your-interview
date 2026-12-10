using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>
/// S22(module-review 2026-12):投递状态历史内部端点的数据与权限口径。
/// - 历史按 ownerUserId 显式过滤:服务账号(CurrentUserId ≠ owner)也能取到 owner 的全部行,含归档;
///   其他用户的投递不混入。
/// - 权限:jobs.internal.read 只授予 Service 角色(Admin 按 All 亦持有);普通用户/PowerUser 不持有。
/// DB 门控同 HandlerBehaviorTests:连不上测试库时跳过。
/// </summary>
public sealed class S22StatusHistoryTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly Guid ServiceAccount = Guid.NewGuid();
    private JobsDbContext _db = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        _db = NewDb(Owner);
        try { _available = await _db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (_available)
        {
            var apps = await _db.Applications.IgnoreQueryFilters()
                .Where(a => a.UserId == Owner || a.UserId == Other).ToListAsync();
            _db.Applications.RemoveRange(apps);
            var companies = await _db.Companies.IgnoreQueryFilters()
                .Where(c => c.UserId == Owner || c.UserId == Other).ToListAsync();
            _db.Companies.RemoveRange(companies);
            await _db.SaveChangesAsync();
        }
        await _db.DisposeAsync();
    }

    private static JobsDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options;
        return new JobsDbContext(opts, new TestCurrentUser(currentUser));
    }

    private async Task<Guid> CreateAppAsync(Guid user, string status, bool archived = false)
    {
        await using var db = NewDb(user);
        var company = await new CreateCompanyCommandHandler(db).Handle(
            new CreateCompanyCommand(user, "Co-" + Guid.NewGuid().ToString("N")[..8], null, null, null, null, null), default);
        company.IsSuccess.Should().BeTrue();
        var app = await new CreateApplicationCommandHandler(db).Handle(
            new CreateApplicationCommand(user, company.Value, "Dev", null, null, null, null, null, null,
                Priority: null, Status: null, JdText: null), default);
        app.IsSuccess.Should().BeTrue(app.Error.Description);
        // 状态机不允许 Saved 直接到 Interview:经 Applied 逐级流转
        foreach (var step in status == "Saved" ? Array.Empty<string>()
                     : status == "Applied" ? new[] { "Applied" } : new[] { "Applied", status })
        {
            var r = await new ChangeApplicationStatusCommandHandler(db).Handle(
                new ChangeApplicationStatusCommand(user, app.Value, step, null, null), default);
            r.IsSuccess.Should().BeTrue(r.Error.Description);
        }
        if (archived)
        {
            var entity = await db.Applications.IgnoreQueryFilters().SingleAsync(a => a.Id == app.Value);
            entity.Archive();
            await db.SaveChangesAsync();
        }
        return app.Value;
    }

    [Fact]
    public async Task StatusHistory_ServiceAccount_SeesOwnersRows_IncludingArchived_AndNotOthers()
    {
        if (!_available) return; // DB 门控:测试库不可达时跳过

        var ownerApp = await CreateAppAsync(Owner, "Applied");
        var archivedApp = await CreateAppAsync(Owner, "Interview", archived: true);
        await CreateAppAsync(Other, "Applied");

        // 调用方是服务账号(CurrentUserId = ServiceAccount),归属由 ownerUserId 显式给出
        await using var svc = NewDb(ServiceAccount);
        var r = await new GetStatusHistoryQueryHandler(svc).Handle(new GetStatusHistoryQuery(Owner), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.Select(x => x.ApplicationId).Distinct()
            .Should().BeEquivalentTo(new[] { ownerApp, archivedApp });
        r.Value.Should().Contain(x => x.ApplicationId == archivedApp && x.Status == "Interview");
        r.Value.Should().Contain(x => x.ApplicationId == ownerApp && x.Status == "Applied");
        r.Value.Should().Contain(x => x.ApplicationId == ownerApp && x.Status == "Saved",
            "创建时的初始 Saved 记录也属于历史");
    }

    [Fact]
    public async Task StatusHistory_EmptyOwner_IsValidationError()
    {
        if (!_available) return;

        await using var svc = NewDb(ServiceAccount);
        var r = await new GetStatusHistoryQueryHandler(svc).Handle(new GetStatusHistoryQuery(Guid.Empty), default);

        r.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void InternalRead_IsServiceOnly_NotGrantedToHumanRoles()
    {
        Roles.DefaultPermissions[Roles.Service].Should().Contain(Permissions.JobsInternalRead);
        Roles.DefaultPermissions[Roles.User].Should().NotContain(Permissions.JobsInternalRead);
        Roles.DefaultPermissions[Roles.PowerUser].Should().NotContain(Permissions.JobsInternalRead);
        Roles.DefaultPermissions[Roles.Viewer].Should().NotContain(Permissions.JobsInternalRead);
    }
}
