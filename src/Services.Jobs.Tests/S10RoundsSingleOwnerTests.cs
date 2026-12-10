using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>
/// S10(轮次单一归属):Jobs 不再持有面试轮次投影。以下覆盖:
/// - 聚合纯逻辑:邀请登记发出领域事件且不建轮次;结果/排期事件只驱动状态,从不回退;
/// - 统计"面过"口径改读 ApplicationStatusChange 历史;
/// - 一键关联(smart-add)只推进状态并登记邀请,不建 Jobs 轮次。
/// 纯聚合用例不依赖数据库;统计与 handler 用例需要测试库(TEST_DB_CONNECTION,宿主 5434);不可用时整组失败,不静默跳过。
/// </summary>
public sealed class S10AggregateRoundOwnershipTests
{
    private static readonly Guid Owner = Guid.NewGuid();

    private static JobApplication Applied()
    {
        var app = new JobApplication(Guid.NewGuid(), "Senior .NET Developer", userId: Owner);
        app.MarkApplied();
        return app;
    }

    [Fact]
    public void RegisterInvitation_FromApplied_AdvancesToInterview_AndRaisesEvent_WithoutRound()
    {
        var app = Applied();

        var roundNo = app.RegisterInvitation("Technical", new DateOnly(2027, 1, 15), "Ada", "Video");

        roundNo.Should().Be(1);
        app.Status.Should().Be(ApplicationStatus.Interview);
        var evt = app.DomainEvents.OfType<InterviewInvitationRecordedDomainEvent>().Should().ContainSingle().Subject;
        evt.RoundNo.Should().Be(1);
        evt.Stage.Should().Be("Technical");
        evt.ScheduledDate.Should().Be(new DateOnly(2027, 1, 15));
        evt.Interviewer.Should().Be("Ada");
        evt.Format.Should().Be("Video");
        evt.Notes.Should().BeNull(); // 未传备注 → 事件备注为空(可选字段,既有调用方不受影响)
    }

    [Fact]
    public void RegisterInvitation_CarriesNotesOntoEvent()
    {
        var app = Applied();

        app.RegisterInvitation("Technical", null, null, null, "bring laptop, ask about pricing");

        var evt = app.DomainEvents.OfType<InterviewInvitationRecordedDomainEvent>().Should().ContainSingle().Subject;
        evt.Notes.Should().Be("bring laptop, ask about pricing");
    }

    [Fact]
    public void RegisterInvitation_SecondRound_NumbersFromHistory_AndDoesNotRollBack()
    {
        var app = Applied();
        app.RegisterInvitation("Technical", null, null, null);

        var second = app.RegisterInvitation("Final", null, null, null);

        second.Should().Be(2);
        app.Status.Should().Be(ApplicationStatus.Interview);
        app.DomainEvents.OfType<InterviewInvitationRecordedDomainEvent>().Last().RoundNo.Should().Be(2);
    }

    [Fact]
    public void RecordRoundOutcome_Failed_RejectsFromInterview_WithoutProjection()
    {
        var app = Applied();
        app.RegisterInvitation("Technical", null, null, null);

        app.RecordRoundOutcome(1, RoundOutcome.Failed, "未过");

        app.Status.Should().Be(ApplicationStatus.Rejected);
    }

    [Fact]
    public void RecordRoundOutcome_Passed_WalksForwardToInterview_FromSaved()
    {
        var app = new JobApplication(Guid.NewGuid(), "Dev", userId: Owner);

        app.RecordRoundOutcome(1, RoundOutcome.Passed, "通过");

        app.Status.Should().Be(ApplicationStatus.Interview);
    }

    [Fact]
    public void RecordRoundOutcome_Passed_NeverRollsBack_FromOffer()
    {
        var app = Applied();
        app.RegisterInvitation("Technical", null, null, null);
        app.ChangeStatus(ApplicationStatus.Offer);

        app.RecordRoundOutcome(1, RoundOutcome.Passed, "通过");

        app.Status.Should().Be(ApplicationStatus.Offer);
    }

    [Fact]
    public void RecordRoundOutcome_Ghosted_WalksToGhosted_FromInterview()
    {
        var app = Applied();
        app.RegisterInvitation("Technical", null, null, null);

        app.RecordRoundOutcome(1, RoundOutcome.Ghosted, "无回复");

        app.Status.Should().Be(ApplicationStatus.Ghosted);
    }

    [Fact]
    public void RecordRoundOutcome_Pending_DoesNotMoveStatus()
    {
        var app = Applied();

        app.RecordRoundOutcome(1, RoundOutcome.Pending, null);

        app.Status.Should().Be(ApplicationStatus.Applied);
    }

    [Fact]
    public void RecordRoundSchedule_WithDate_FromApplied_AdvancesToInterview()
    {
        var app = Applied();

        app.RecordRoundSchedule(1, "Technical", new DateOnly(2027, 2, 1));

        app.Status.Should().Be(ApplicationStatus.Interview);
    }

    [Fact]
    public void RecordRoundSchedule_NullDate_NeverRollsBack_AndNeverAdvances()
    {
        var app = Applied();
        app.RecordRoundSchedule(1, "Technical", null);
        app.Status.Should().Be(ApplicationStatus.Applied); // 无日期不推进

        app.RegisterInvitation("Technical", null, null, null);
        app.ChangeStatus(ApplicationStatus.Rejected);
        app.RecordRoundSchedule(1, "Technical", null);

        app.Status.Should().Be(ApplicationStatus.Rejected); // 撤销排期不回退
    }

    [Fact]
    public void RecordRoundSchedule_WithDate_AfterRejected_DoesNotResurrect()
    {
        var app = Applied();
        app.RegisterInvitation("Technical", null, null, null);
        app.ChangeStatus(ApplicationStatus.Rejected);

        app.RecordRoundSchedule(1, "Technical", new DateOnly(2027, 3, 1));

        app.Status.Should().Be(ApplicationStatus.Rejected);
    }

    [Fact]
    public void RecordRoundSchedule_WithDate_InOffer_DoesNotMoveStatus()
    {
        var app = Applied();
        app.RegisterInvitation("Technical", null, null, null);
        app.ChangeStatus(ApplicationStatus.Offer);

        app.RecordRoundSchedule(1, "Technical", new DateOnly(2027, 3, 1));

        app.Status.Should().Be(ApplicationStatus.Offer);
    }
}

public sealed class S10DbRoundOwnershipTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly Guid _owner = Guid.NewGuid();
    private bool _available;

    private const string TestDbUnavailable =
        "S10 测试库不可达:请设置 TEST_DB_CONNECTION 指向测试库(宿主 5434,见 docker-compose.test.yml)。" +
        "本组测试不允许静默跳过;禁止使用 5432 真实库。";

    public async Task InitializeAsync()
    {
        await using var db = NewDb(_owner);
        try { _available = await db.Database.CanConnectAsync(); }
        catch (Exception ex) { throw new InvalidOperationException(TestDbUnavailable, ex); }
        if (!_available) throw new InvalidOperationException(TestDbUnavailable);
    }

    public async Task DisposeAsync()
    {
        if (_available)
        {
            await using var db = NewDb(_owner);
            var apps = await db.Applications.IgnoreQueryFilters().Where(a => a.UserId == _owner).ToListAsync();
            db.Applications.RemoveRange(apps);
            var companies = await db.Companies.IgnoreQueryFilters().Where(c => c.UserId == _owner).ToListAsync();
            db.Companies.RemoveRange(companies);
            await db.SaveChangesAsync();
        }
    }

    private static JobsDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options;
        return new JobsDbContext(opts, new TestCurrentUser(currentUser));
    }

    private async Task<Guid> SeedAppAsync(bool applied)
    {
        await using var db = NewDb(_owner);
        var company = new Company("S10-" + Guid.NewGuid().ToString("N")[..8], userId: _owner);
        db.Companies.Add(company);
        await db.SaveChangesAsync();
        var app = new JobApplication(company.Id, "Senior .NET Developer", userId: _owner);
        if (applied) app.MarkApplied();
        db.Applications.Add(app);
        await db.SaveChangesAsync();
        return app.Id;
    }

    [Fact]
    public async Task Stats_Interviewed_CountsApplicationThatReachedInterview_EvenIfRejectedLater()
    {
        var appId = await SeedAppAsync(applied: true);
        await using (var db = NewDb(_owner))
        {
            var app = await db.Applications.FirstAsync(a => a.Id == appId);
            app.RegisterInvitation("Technical", null, null, null); // Applied → Interview
            await db.SaveChangesAsync();
        }
        await using (var db = NewDb(_owner))
        {
            var app = await db.Applications.FirstAsync(a => a.Id == appId);
            app.ChangeStatus(ApplicationStatus.Rejected);
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(_owner);
        var stats = (await new GetTrackerStatsQueryHandler(read).Handle(new GetTrackerStatsQuery(_owner), default)).Value;

        stats.InterviewRate.Should().Be(100); // 历史曾进入面试 → 计为面过,即使现状已 Rejected
    }

    [Fact]
    public async Task Stats_Interviewed_ZeroWhenNeverReachedInterview()
    {
        var appId = await SeedAppAsync(applied: true);
        await using (var db = NewDb(_owner))
        {
            var app = await db.Applications.FirstAsync(a => a.Id == appId);
            app.ChangeStatus(ApplicationStatus.Rejected); // Applied → Rejected,从未进入面试
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(_owner);
        var stats = (await new GetTrackerStatsQueryHandler(read).Handle(new GetTrackerStatsQuery(_owner), default)).Value;

        stats.InterviewRate.Should().Be(0);
    }

    [Fact]
    public async Task SmartAddLinkInvite_AdvancesStatus_RegistersRoundNo_CreatesNoJobsRound()
    {
        var appId = await SeedAppAsync(applied: true);

        await using (var db = NewDb(_owner))
        {
            var r = await new LinkInviteCommandHandler(db).Handle(
                new LinkInviteCommand(_owner, appId, "Technical", new DateOnly(2027, 1, 20), "Ada", "Video", "备注"),
                default);
            r.IsSuccess.Should().BeTrue();
            r.Value.RoundNo.Should().Be(1);
            r.Value.Status.Should().Be(ApplicationStatus.Interview.ToString());
        }

        await using var check = NewDb(_owner);
        var stored = await check.Applications.IgnoreQueryFilters().Include(a => a.History)
            .FirstAsync(a => a.Id == appId);
        stored.Status.Should().Be(ApplicationStatus.Interview);
        stored.History.Count(h => h.Status == ApplicationStatus.Interview).Should().Be(1);
    }

    [Fact]
    public async Task SmartAddLinkInvite_OtherUser_NotFound()
    {
        var appId = await SeedAppAsync(applied: true);
        await using var db = NewDb(Guid.NewGuid());

        var r = await new LinkInviteCommandHandler(db).Handle(
            new LinkInviteCommand(Guid.NewGuid(), appId, "Technical", null, null, null, null), default);

        r.IsFailure.Should().BeTrue();
    }
}
