using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>
/// 票73 / S16:Tracker 账号偏好(停滞阈值、每周目标)、「不再提示」按投递存储、
/// 一次性本地导入(只填缺失值)、列表 LastActivityAt 与 stale 筛选。
/// DB 门控同 TrackerPreferencesTests 先例(无测试库则跳过;REQUIRE_TEST_DB=1 时失败)。
/// </summary>
public sealed class TrackerS16PreferencesTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private readonly List<Guid> _appIds = [];
    private readonly List<Guid> _companyIds = [];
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
            await using var db = NewDb(Owner);
            await db.GhostingDismissals.IgnoreQueryFilters()
                .Where(g => g.UserId == Owner || g.UserId == Other).ExecuteDeleteAsync();
            await db.TrackerPreferences.IgnoreQueryFilters()
                .Where(p => p.UserId == Owner || p.UserId == Other).ExecuteDeleteAsync();
            await db.Communications.IgnoreQueryFilters()
                .Where(c => _appIds.Contains(c.ApplicationId)).ExecuteDeleteAsync();
            await db.Applications.IgnoreQueryFilters()
                .Where(a => _appIds.Contains(a.Id)).ExecuteDeleteAsync();
            await db.Companies.IgnoreQueryFilters()
                .Where(c => _companyIds.Contains(c.Id)).ExecuteDeleteAsync();
        }
        await _db.DisposeAsync();
    }

    private static JobsDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options;
        return new JobsDbContext(opts, new TestCurrentUser(currentUser));
    }

    private async Task<Guid> SeedCompanyAsync(Guid owner)
    {
        await using var db = NewDb(owner);
        var company = new Company("S16-" + Guid.NewGuid().ToString("N")[..8], userId: owner);
        db.Companies.Add(company);
        await db.SaveChangesAsync();
        _companyIds.Add(company.Id);
        return company.Id;
    }

    private async Task<Guid> SeedAppAsync(Guid owner, Guid companyId, string status = "Applied")
    {
        await using var db = NewDb(owner);
        var app = new JobApplication(companyId, "Backend Engineer", userId: owner);
        db.Applications.Add(app);
        await db.SaveChangesAsync();
        _appIds.Add(app.Id);
        if (status != "Saved")
        {
            // 沿合法路径走到目标状态(状态机不允许跨级直跳)
            app.TryWalkToStatus(Enum.Parse<ApplicationStatus>(status));
            await db.SaveChangesAsync();
        }
        return app.Id;
    }

    /// <summary>把投递的活动时间整体回拨(更新时间 + 全部状态变更),模拟「N 天前的投递」。</summary>
    private async Task BackdateAsync(Guid appId, DateTimeOffset at)
    {
        await using var db = NewDb(Owner);
        await db.Applications.IgnoreQueryFilters().Where(a => a.Id == appId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.UpdatedAt, at));
        await db.StatusChanges.Where(s => s.ApplicationId == appId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ChangedAt, at));
    }

    private static DateTimeOffset WholeSecondsAgo(TimeSpan ago)
    {
        var t = DateTimeOffset.UtcNow - ago;
        return new DateTimeOffset(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    // ---------- 校验(纯函数,不依赖 DB) ----------

    [Theory]
    [InlineData(2, 5, false)]   // 停滞阈值下界-1
    [InlineData(3, 5, true)]    // 下界
    [InlineData(90, 5, true)]   // 上界
    [InlineData(91, 5, false)]  // 上界+1
    [InlineData(14, 0, false)]  // 目标下界-1
    [InlineData(14, 1, true)]   // 目标下界
    [InlineData(14, 100, true)] // 目标上界
    [InlineData(14, 101, false)]
    public void Put_Validator_EnforcesBounds(int staleDays, int weeklyGoal, bool valid)
    {
        var result = new PutTrackerPreferencesCommandValidator()
            .Validate(new PutTrackerPreferencesCommand(Owner, staleDays, weeklyGoal, null));
        result.IsValid.Should().Be(valid);
    }

    [Fact]
    public void Import_Validator_AllowsAbsentGoal_RejectsOutOfRangeGoal()
    {
        var v = new ImportTrackerPreferencesCommandValidator();
        v.Validate(new ImportTrackerPreferencesCommand(Owner, null, [])).IsValid.Should().BeTrue();
        v.Validate(new ImportTrackerPreferencesCommand(Owner, 0, [])).IsValid.Should().BeFalse();
        v.Validate(new ImportTrackerPreferencesCommand(Owner, 101, [])).IsValid.Should().BeFalse();
    }

    // ---------- 偏好 CRUD ----------

    [Fact]
    public async Task Preferences_DefaultsOnFirstRead_ThenPutPersistsAndBumpsVersion()
    {
        if (!_available) return;
        var user = Guid.NewGuid();
        await using var db1 = NewDb(user);
        var first = (await new GetTrackerPreferencesQueryHandler(db1).Handle(new GetTrackerPreferencesQuery(user), default)).Value!;
        first.StaleDays.Should().Be(14);
        first.WeeklyGoal.Should().Be(5);

        await using var db2 = NewDb(user);
        var put = (await new PutTrackerPreferencesCommandHandler(db2)
            .Handle(new PutTrackerPreferencesCommand(user, 3, 9, first.Version), default)).Value!;
        put.StaleDays.Should().Be(3);
        put.WeeklyGoal.Should().Be(9);
        put.Version.Should().NotBe(first.Version);

        await using var db3 = NewDb(user);
        var again = (await new GetTrackerPreferencesQueryHandler(db3).Handle(new GetTrackerPreferencesQuery(user), default)).Value!;
        again.StaleDays.Should().Be(3);
        again.WeeklyGoal.Should().Be(9);
        // 清理:本用户不在 Owner/Other 清单里,单独删
        await db3.TrackerPreferences.IgnoreQueryFilters().Where(p => p.UserId == user).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Preferences_PutWithStaleVersion_IsConcurrencyConflict()
    {
        if (!_available) return;
        await using var read = NewDb(Owner);
        var v0 = (await new GetTrackerPreferencesQueryHandler(read).Handle(new GetTrackerPreferencesQuery(Owner), default)).Value!;

        await using var ok = NewDb(Owner);
        await new PutTrackerPreferencesCommandHandler(ok)
            .Handle(new PutTrackerPreferencesCommand(Owner, 7, 6, v0.Version), default);

        // 同一个旧版本再提交一次 —— 已被改过,必须冲突而不是静默覆盖
        await using var stale = NewDb(Owner);
        Func<Task> act = () => new PutTrackerPreferencesCommandHandler(stale)
            .Handle(new PutTrackerPreferencesCommand(Owner, 21, 2, v0.Version), default);
        await act.Should().ThrowAsync<Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException>();
    }

    // ---------- 一次性导入:只填缺失 ----------

    [Fact]
    public async Task Import_FillsGoalOnlyWhenUnset_AndDismissalsAreIdempotent()
    {
        if (!_available) return;
        var user = Guid.NewGuid();
        var company = await SeedCompanyAsync(user);
        var mine = await SeedAppAsync(user, company);
        var theirs = await SeedAppAsync(Other, await SeedCompanyAsync(Other));

        await using var db1 = NewDb(user);
        var first = (await new ImportTrackerPreferencesCommandHandler(db1).Handle(
            new ImportTrackerPreferencesCommand(user, 9, new[] { mine, theirs, mine }), default)).Value!;
        first.WeeklyGoalImported.Should().BeTrue();          // 未设定 → 填补
        first.GhostingDismissalsImported.Should().Be(1);     // 他人投递跳过,输入内重复去重

        await using var db2 = NewDb(user);
        var second = (await new ImportTrackerPreferencesCommandHandler(db2).Handle(
            new ImportTrackerPreferencesCommand(user, 3, new[] { mine }), default)).Value!;
        second.WeeklyGoalImported.Should().BeFalse();        // 已填补过 → 不覆盖
        second.GhostingDismissalsImported.Should().Be(0);    // 幂等

        await using var read = NewDb(user);
        var prefs = (await new GetTrackerPreferencesQueryHandler(read).Handle(new GetTrackerPreferencesQuery(user), default)).Value!;
        prefs.WeeklyGoal.Should().Be(9);

        // 显式设定过的账号,导入不覆盖
        var explicitUser = Guid.NewGuid();
        await using var put = NewDb(explicitUser);
        await new PutTrackerPreferencesCommandHandler(put)
            .Handle(new PutTrackerPreferencesCommand(explicitUser, 14, 7, null), default);
        await using var imp = NewDb(explicitUser);
        (await new ImportTrackerPreferencesCommandHandler(imp).Handle(
            new ImportTrackerPreferencesCommand(explicitUser, 20, []), default)).Value!.WeeklyGoalImported.Should().BeFalse();
        await using var check = NewDb(explicitUser);
        (await new GetTrackerPreferencesQueryHandler(check).Handle(new GetTrackerPreferencesQuery(explicitUser), default))
            .Value!.WeeklyGoal.Should().Be(7);

        await using var clean = NewDb(user);
        await clean.GhostingDismissals.IgnoreQueryFilters().Where(g => g.UserId == user).ExecuteDeleteAsync();
        await clean.TrackerPreferences.IgnoreQueryFilters().Where(p => p.UserId == user || p.UserId == explicitUser).ExecuteDeleteAsync();
    }

    // ---------- 「不再提示」按投递 ----------

    [Fact]
    public async Task GhostingDismissals_AddIdempotent_ForeignRejected_RemoveIdempotent()
    {
        if (!_available) return;
        var company = await SeedCompanyAsync(Owner);
        var mine = await SeedAppAsync(Owner, company);
        var theirs = await SeedAppAsync(Other, await SeedCompanyAsync(Other));

        await using var db = NewDb(Owner);
        (await new AddGhostingDismissalCommandHandler(db).Handle(new AddGhostingDismissalCommand(Owner, mine), default)).IsSuccess.Should().BeTrue();
        (await new AddGhostingDismissalCommandHandler(db).Handle(new AddGhostingDismissalCommand(Owner, mine), default)).IsSuccess.Should().BeTrue();
        (await new AddGhostingDismissalCommandHandler(db).Handle(new AddGhostingDismissalCommand(Owner, theirs), default)).IsSuccess.Should().BeFalse();

        var list = (await new ListGhostingDismissalsQueryHandler(db).Handle(new ListGhostingDismissalsQuery(Owner), default)).Value!;
        list.Should().ContainSingle().Which.Should().Be(mine);

        (await new RemoveGhostingDismissalCommandHandler(db).Handle(new RemoveGhostingDismissalCommand(Owner, mine), default)).IsSuccess.Should().BeTrue();
        (await new RemoveGhostingDismissalCommandHandler(db).Handle(new RemoveGhostingDismissalCommand(Owner, mine), default)).IsSuccess.Should().BeTrue();
        (await new ListGhostingDismissalsQueryHandler(db).Handle(new ListGhostingDismissalsQuery(Owner), default)).Value!.Should().BeEmpty();
    }

    // ---------- LastActivityAt 与 stale 筛选 ----------

    [Fact]
    public async Task List_LastActivityAt_IsLatestOfUpdateStatusAndCommunication()
    {
        if (!_available) return;
        var company = await SeedCompanyAsync(Owner);
        var appId = await SeedAppAsync(Owner, company);
        await BackdateAsync(appId, WholeSecondsAgo(TimeSpan.FromDays(10)));

        var commAt = WholeSecondsAgo(TimeSpan.FromDays(2));
        await using (var db = NewDb(Owner))
        {
            db.Communications.Add(new ApplicationCommunication(appId, "Email", "Hi", "body", null, null, commAt, Owner));
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(Owner);
        var page = (await new ListApplicationsQueryHandler(read).Handle(
            new ListApplicationsQuery(Owner, null, null, null, company), default)).Value!;
        page.Items.Single(i => i.Id == appId).LastActivityAt.Should().Be(commAt);
    }

    [Fact]
    public async Task StaleFilter_RespectsStaleDays_ActiveStatusesOnly_AndCommunicationCounts()
    {
        if (!_available) return;
        var company = await SeedCompanyAsync(Owner);
        var stale4 = await SeedAppAsync(Owner, company, "Applied");     // 4 天前无活动
        var offer4 = await SeedAppAsync(Owner, company, "Offer");       // 4 天前,但 Offer 不在活跃阶段
        var fresh = await SeedAppAsync(Owner, company, "Applied");      // 刚刚更新
        var commRescued = await SeedAppAsync(Owner, company, "Applied"); // 更新很旧,但近期有沟通

        await BackdateAsync(stale4, WholeSecondsAgo(TimeSpan.FromDays(4)));
        await BackdateAsync(offer4, WholeSecondsAgo(TimeSpan.FromDays(4)));
        await BackdateAsync(commRescued, WholeSecondsAgo(TimeSpan.FromDays(10)));
        await using (var db = NewDb(Owner))
        {
            db.Communications.Add(new ApplicationCommunication(commRescued, "Email", null, "x", null, null,
                WholeSecondsAgo(TimeSpan.FromHours(1)), Owner));
            await db.SaveChangesAsync();
        }

        async Task<List<Guid>> StaleIds()
        {
            await using var db = NewDb(Owner);
            var page = (await new ListApplicationsQueryHandler(db).Handle(
                new ListApplicationsQuery(Owner, null, null, null, company, Stale: true), default)).Value!;
            return page.Items.Select(i => i.Id).ToList();
        }

        // 阈值 3 天:4 天前的 Applied 命中;Offer、刚更新、近期沟通的都不命中
        await using (var set3 = NewDb(Owner))
            await new PutTrackerPreferencesCommandHandler(set3).Handle(new PutTrackerPreferencesCommand(Owner, 3, 5, null), default);
        (await StaleIds()).Should().BeEquivalentTo(new[] { stale4 });

        // 阈值放宽到 5 天:4 天前的不再算停滞
        await using (var set5 = NewDb(Owner))
            await new PutTrackerPreferencesCommandHandler(set5).Handle(new PutTrackerPreferencesCommand(Owner, 5, 5, null), default);
        (await StaleIds()).Should().BeEmpty();

        _ = fresh; // 显式保留:刚创建的投递始终不算停滞
    }
}
