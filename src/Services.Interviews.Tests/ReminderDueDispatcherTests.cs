using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S15 提醒派发与时区改期(真测试库 5434,DB 门控;每例独立用户,Dispose 清理):
/// 每条提醒只发布一次;已取消的不发布;轮次时区变更 = 重算 + 清空派发标记。
/// </summary>
[Collection("RoundReminderTables")]
public sealed class ReminderDueDispatcherTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly DateOnly RoundDate = new(2031, 12, 11);
    private bool _available;
    private readonly List<Guid> _users = [];

    private sealed class FakePublisher : IRoundReminderPublisher
    {
        public List<RoundReminderDue> Sent { get; } = [];
        public Task PublishAsync(RoundReminderDue message, CancellationToken ct)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class ParamUser(Guid id) : ICurrentUser
    {
        public Guid? UserId => id;
        public string? Email => "test@local";
        public bool IsAuthenticated => true;
        public string? IpAddress => null;
        public string? UserAgent => null;
        public IReadOnlyList<string> Roles => [];
    }

    public async Task InitializeAsync()
    {
        await using var db = NewDb(Guid.Empty);
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (_available) await MigrateUnderLockAsync();
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await using var db = NewDb(Guid.Empty);
        var rems = await db.RoundReminders.IgnoreQueryFilters().Where(x => _users.Contains(x.UserId)).ToListAsync();
        db.RoundReminders.RemoveRange(rems);
        var entries = await db.Entries.IgnoreQueryFilters().Where(x => _users.Contains(x.UserId)).ToListAsync();
        db.Entries.RemoveRange(entries);
        await db.SaveChangesAsync();
    }

    // 与 ReminderSyncTests 同一把 advisory lock:并发迁移串行化。
    private async Task MigrateUnderLockAsync()
    {
        await using var lockConn = new Npgsql.NpgsqlConnection(Cs);
        await lockConn.OpenAsync();
        await using (var lk = new Npgsql.NpgsqlCommand("SELECT pg_advisory_lock(90241023)", lockConn))
            await lk.ExecuteNonQueryAsync();
        try
        {
            await using var db = NewDb(Guid.Empty);
            await db.Database.MigrateAsync();
        }
        finally
        {
            await using var un = new Npgsql.NpgsqlCommand("SELECT pg_advisory_unlock(90241023)", lockConn);
            await un.ExecuteNonQueryAsync();
        }
    }

    private static InterviewsDbContext NewDb(Guid user)
    {
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>()
            .UseNpgsql(Cs, npgsql => npgsql.MigrationsHistoryTable(
                "__ef_migrations_history", InterviewsDbContext.Schema))
            .Options;
        return new InterviewsDbContext(opts, new ParamUser(user));
    }

    private static string Unique(string p) => p + "-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>种一条带日期/时间/时区的 Pending 轮次,经公开命令落库(含提醒同步挂钩)。</summary>
    private async Task<(Guid UserId, Guid EntryId, Guid RoundId)> SeedRoundAsync(string timeZone, string time = "10:00")
    {
        var user = Guid.NewGuid();
        _users.Add(user);
        await using var db = NewDb(user);
        var e = new InterviewEntry(Guid.NewGuid(), Unique("T"), "Dev", jobApplicationId: null, userId: user);
        var r = e.AddRound("Technical");
        db.Entries.Add(e);
        await db.SaveChangesAsync();
        var res = await new UpdateRoundCommandHandler(db).Handle(
            new UpdateRoundCommand(user, e.Id, r.Id, "Technical", RoundDate, null, null, null,
                InterviewRoundOutcome.Pending.ToString(), null, null, null, time,
                TimeZone: timeZone), default);
        res.IsSuccess.Should().BeTrue(res.Error.Description);
        return (user, e.Id, r.Id);
    }

    private async Task<List<RoundReminder>> RemindersAsync(Guid roundId)
    {
        await using var db = NewDb(Guid.Empty);
        return await db.RoundReminders.IgnoreQueryFilters()
            .Where(x => x.RoundId == roundId).OrderBy(x => x.Kind).ToListAsync();
    }

    private static async Task DispatchAtAsync(FakePublisher publisher, DateTimeOffset now)
    {
        await using var db = NewDb(Guid.Empty);
        await ReminderDueBatch.DispatchOnceAsync(db, publisher, now, NullLogger.Instance, default);
    }

    // 上海 2026-12-11 10:00(02:00Z)两条提醒各自的触发时刻。
    private static DateTimeOffset ShanghaiDayBefore => new(2031, 12, 10, 2, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset ShanghaiHourBefore => new(2031, 12, 11, 1, 0, 0, TimeSpan.Zero);

    [Fact] // 上海 10:00:两条提醒的 UTC 时刻(落库后)
    public async Task Round_ShanghaiTenAm_StoresUtcReminderTimes()
    {
        if (!_available) return;
        var (_, _, roundId) = await SeedRoundAsync("Asia/Shanghai");

        var rows = await RemindersAsync(roundId);

        rows.Should().HaveCount(2);
        rows.Single(x => x.Kind == RoundReminderKind.DayBefore).RemindAt
            .Should().Be(new DateTimeOffset(2031, 12, 10, 2, 0, 0, TimeSpan.Zero));
        rows.Single(x => x.Kind == RoundReminderKind.HourBefore).RemindAt
            .Should().Be(new DateTimeOffset(2031, 12, 11, 1, 0, 0, TimeSpan.Zero));
    }

    [Fact] // 每条提醒只发布一次:派发两轮,第二轮零条
    public async Task Dispatch_PublishesExactlyOncePerReminder()
    {
        if (!_available) return;
        var (user, _, roundId) = await SeedRoundAsync("Asia/Shanghai");
        var publisher = new FakePublisher();

        foreach (var now in new[] { ShanghaiDayBefore, ShanghaiHourBefore })
        {
            await DispatchAtAsync(publisher, now);
            await DispatchAtAsync(publisher, now);
        }

        var mine = publisher.Sent.Where(m => m.UserId == user).ToList();
        mine.Should().HaveCount(2);
        mine.Select(m => m.Kind).Should().BeEquivalentTo(["DayBefore", "HourBefore"]);
        mine.Select(m => m.ReminderId).Distinct().Should().HaveCount(2);
        mine.Should().OnlyContain(m => m.TimeZone == "Asia/Shanghai");
        // 事件携带开场时刻(上海 2026-12-11 10:00 = 02:00Z),不是触发时刻。
        mine.Should().OnlyContain(m => m.StartsAtUtc == new DateTimeOffset(2031, 12, 11, 2, 0, 0, TimeSpan.Zero));
        (await RemindersAsync(roundId)).Should().OnlyContain(x => x.EmailDispatchedAt != null);
    }

    [Fact] // 已取消的提醒永不发布
    public async Task Dispatch_NeverPublishesCancelledReminders()
    {
        if (!_available) return;
        var (user, _, roundId) = await SeedRoundAsync("Asia/Shanghai");
        await using (var db = NewDb(Guid.Empty))
        {
            var hour = await db.RoundReminders.IgnoreQueryFilters()
                .SingleAsync(x => x.RoundId == roundId && x.Kind == RoundReminderKind.HourBefore);
            hour.Cancel();
            await db.SaveChangesAsync();
        }
        var publisher = new FakePublisher();

        await DispatchAtAsync(publisher, ShanghaiDayBefore);
        await DispatchAtAsync(publisher, ShanghaiHourBefore);

        var mine = publisher.Sent.Where(m => m.UserId == user).ToList();
        mine.Should().HaveCount(1);
        mine.Single().Kind.Should().Be("DayBefore");
    }

    [Fact] // 时区变更 = 触发时刻变化:重算到新时区的时刻,并清空派发标记(允许按新时刻再发)
    public async Task TimeZoneChange_ReschedulesAndClearsDispatchMark()
    {
        if (!_available) return;
        var (user, entryId, roundId) = await SeedRoundAsync("Asia/Shanghai");
        var publisher = new FakePublisher();
        await DispatchAtAsync(publisher, ShanghaiDayBefore);
        await DispatchAtAsync(publisher, ShanghaiHourBefore);
        (await RemindersAsync(roundId)).Should().OnlyContain(x => x.EmailDispatchedAt != null);

        // 改为多伦多(12 月 EST = UTC-5):10:00 = 15:00Z
        await using (var db = NewDb(user))
        {
            var res = await new UpdateRoundCommandHandler(db).Handle(
                new UpdateRoundCommand(user, entryId, roundId, "Technical", RoundDate, null, null, null,
                    InterviewRoundOutcome.Pending.ToString(), null, null, null, "10:00",
                    TimeZone: "America/Toronto"), default);
            res.IsSuccess.Should().BeTrue();
        }

        var rows = await RemindersAsync(roundId);
        rows.Single(x => x.Kind == RoundReminderKind.DayBefore).RemindAt
            .Should().Be(new DateTimeOffset(2031, 12, 10, 15, 0, 0, TimeSpan.Zero));
        rows.Single(x => x.Kind == RoundReminderKind.HourBefore).RemindAt
            .Should().Be(new DateTimeOffset(2031, 12, 11, 14, 0, 0, TimeSpan.Zero));
        rows.Should().OnlyContain(x => x.EmailDispatchedAt == null);

        // 新时刻再派发一次,事件带新时区
        await DispatchAtAsync(publisher, new DateTimeOffset(2031, 12, 10, 15, 0, 0, TimeSpan.Zero));
        await DispatchAtAsync(publisher, new DateTimeOffset(2031, 12, 11, 14, 0, 0, TimeSpan.Zero));
        publisher.Sent.Where(m => m.UserId == user && m.TimeZone == "America/Toronto").Should().HaveCount(2);
    }

    [Theory] // 临近开场才排期:只发"1 小时前";开场之后(补录历史轮次):一封都不发
    [InlineData("2031-12-11T01:10:00Z", new[] { "HourBefore" })]
    [InlineData("2031-12-11T03:00:00Z", new string[0])]
    public async Task Dispatch_SkipsRemindersWhoseLeadTimeNoLongerHolds(string now, string[] expected)
    {
        if (!_available) return;
        var (user, _, roundId) = await SeedRoundAsync("Asia/Shanghai");
        var publisher = new FakePublisher();

        await DispatchAtAsync(publisher, DateTimeOffset.Parse(now));

        publisher.Sent.Where(m => m.UserId == user).Select(m => m.Kind).Should().BeEquivalentTo(expected);
        (await RemindersAsync(roundId)).Should().OnlyContain(x => x.EmailDispatchedAt != null);
    }
}
