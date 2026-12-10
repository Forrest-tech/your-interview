using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>
/// 票114(REQ-02 残余/CONF-DASH-1):Playbook 轮次排期回写 Tracker 同源。
/// 契约:InterviewRoundScheduled(排期落库/改期/撤销),Jobs 消费者同步投影
/// 轮次排期;定版语义(evidence-114/STATUS §4):Saved/Applied/Screen + 该轮
/// Pending + 日期非空 → 推进 Interview;已决定/已推进状态不覆盖不复活;
/// 结果先到、排期后到只同步日期不回退;撤销(null 日期)只清投影日期不回退
/// 状态;同事件重放幂等;跨用户跳过。
/// 走真实 JobsDbContext + 真实消费者 HandleAsync(无 DB 环境跳过,同票04 先例)。
/// </summary>
public sealed class ScheduleWritebackConsumerTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly DateOnly D1 = new(2026, 10, 28);
    private static readonly DateOnly D2 = new(2026, 11, 2);
    private readonly List<Guid> _appIds = [];
    private JobsDbContext _seedDb = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        _seedDb = NewDb(Owner);
        try { _available = await _seedDb.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (_available)
        {
            var apps = await _seedDb.Applications.IgnoreQueryFilters()
                .Where(a => _appIds.Contains(a.Id)).ToListAsync();
            _seedDb.Applications.RemoveRange(apps);
            var companies = await _seedDb.Companies.IgnoreQueryFilters()
                .Where(c => c.UserId == Owner).ToListAsync();
            _seedDb.Companies.RemoveRange(companies);
            await _seedDb.SaveChangesAsync();
        }
        await _seedDb.DisposeAsync();
    }

    private static JobsDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options;
        return new JobsDbContext(opts, new TestCurrentUser(currentUser));
    }

    private async Task<JobApplication> SeedAppAsync(bool applied = false)
    {
        var company = new Company("Req02Sched-" + Guid.NewGuid().ToString("N")[..8], userId: Owner);
        _seedDb.Companies.Add(company);
        await _seedDb.SaveChangesAsync();

        var app = new JobApplication(company.Id, "Senior .NET Developer", userId: Owner);
        if (applied) app.MarkApplied();
        _seedDb.Applications.Add(app);
        await _seedDb.SaveChangesAsync();
        _seedDb.ChangeTracker.Clear();
        _appIds.Add(app.Id);
        return app;
    }

    private async Task ConsumeScheduleAsync(InterviewRoundScheduled e)
    {
        await using var db = NewDb(Guid.Empty);
        var consumer = new InterviewRoundScheduledConsumer(db,
            NullLogger<InterviewRoundScheduledConsumer>.Instance);
        await consumer.HandleAsync(e, default);
    }

    private async Task ConsumeOutcomeAsync(InterviewOutcomeRecorded e)
    {
        await using var db = NewDb(Guid.Empty);
        var consumer = new InterviewOutcomeRecordedConsumer(db,
            NullLogger<InterviewOutcomeRecordedConsumer>.Instance);
        await consumer.HandleAsync(e, default);
    }

    private async Task<JobApplication> ReloadAsync(Guid appId)
    {
        await using var db = NewDb(Owner);
        return await db.Applications.IgnoreQueryFilters().Include(a => a.History)
            .FirstAsync(a => a.Id == appId);
    }

    private static InterviewRoundScheduled SchedEvt(Guid appId, Guid userId, int roundNo,
        string? stage, DateOnly? date)
        => new(appId, Guid.NewGuid(), userId, roundNo, stage, date);

    // S10:轮次投影已删除,排期事件只驱动状态(Saved/Applied/Screen → Interview),不再落轮次表。

    [Fact]
    public async Task Schedule_Saved_AdvancesToInterview_FromHistoryOnly()
    {
        if (!_available) return;
        var app = await SeedAppAsync();

        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Technical", D1));

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Interview);
        stored.History.Count(h => h.Status == ApplicationStatus.Interview).Should().Be(1);
    }

    [Fact]
    public async Task Schedule_Applied_AdvancesToInterview()
    {
        if (!_available) return;
        var app = await SeedAppAsync(applied: true);

        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Screen", D1));

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Interview);
    }

    [Fact]
    public async Task Reschedule_NewDate_StatusStaysInterview_NoDuplicateTransition()
    {
        if (!_available) return;
        var app = await SeedAppAsync();
        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Technical", D1));

        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Technical", D2));

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Interview);
        stored.History.Count(h => h.Status == ApplicationStatus.Interview).Should().Be(1);
    }

    [Fact]
    public async Task Schedule_DecidedStatusOffer_DoesNotMoveStatus()
    {
        if (!_available) return;
        // 已推进到 Offer:排期事件不把状态拉回 Interview
        var seeded = await SeedAppAsync(applied: true);
        var app = await _seedDb.Applications.IgnoreQueryFilters().FirstAsync(a => a.Id == seeded.Id);
        app.RegisterInvitation("Technical", null, null, null); // Applied → Interview
        app.ChangeStatus(ApplicationStatus.Offer);
        await _seedDb.SaveChangesAsync();
        _seedDb.ChangeTracker.Clear();

        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Technical", D1));

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Offer);
    }

    [Fact]
    public async Task ResultFirst_ScheduleLater_DoesNotResurrectRejected()
    {
        if (!_available) return;
        var app = await SeedAppAsync();

        // 结果先到:第 1 轮被拒 → 投递 Rejected
        await ConsumeOutcomeAsync(new InterviewOutcomeRecorded(app.Id, Guid.NewGuid(),
            Owner, 1, "Rejected", InterviewOutcome.Rejected));
        // 排期后到(乱序):永不把已拒投递复活成 Interview
        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Technical", D1));

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Rejected);
    }

    [Fact]
    public async Task Schedule_Replay_Idempotent_SingleTransition()
    {
        if (!_available) return;
        var app = await SeedAppAsync();
        var evt = SchedEvt(app.Id, Owner, 1, "Technical", D1);

        await ConsumeScheduleAsync(evt);
        await ConsumeScheduleAsync(evt);

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Interview);
        stored.History.Count(h => h.Status == ApplicationStatus.Interview).Should().Be(1);
    }

    [Fact]
    public async Task ScheduleRevoked_NullDate_NeverRollsBack()
    {
        if (!_available) return;
        var app = await SeedAppAsync();
        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Technical", D1));

        // 撤销形态(日期清空):状态不回退(定版 §4.6)
        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Technical", null));

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Interview);
    }

    [Fact]
    public async Task ScheduleNullDate_FromSaved_DoesNotAdvance()
    {
        if (!_available) return;
        var app = await SeedAppAsync();

        await ConsumeScheduleAsync(SchedEvt(app.Id, Owner, 1, "Technical", null));

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Saved);
        stored.History.Should().NotContain(h => h.Status == ApplicationStatus.Interview);
    }

    [Fact]
    public async Task UserIdMismatch_Skips_NoStatusChange()
    {
        if (!_available) return;
        var app = await SeedAppAsync();

        await ConsumeScheduleAsync(SchedEvt(app.Id, Guid.NewGuid(), 1, "Technical", D1));

        var stored = await ReloadAsync(app.Id);
        stored.Status.Should().Be(ApplicationStatus.Saved);
    }
}
