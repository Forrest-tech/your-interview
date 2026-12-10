using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.Services.Analytics.Application;
using YourInterview.Services.Analytics.Domain;
using YourInterview.Services.Analytics.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Analytics.Tests;

/// <summary>
/// S22(module-review 2026-12):求职漏斗"曾到达"读模型、重建一致性、掌握度取最新行、漏斗查询口径。
/// 覆盖 spec §8:每阶段每投递只计一次;隐含的前序阶段补入;离开状态不减少 reached;
/// 重建结果 = 实时消费结果;掌握度计数下降时反映最新值;转化率分母 0 与舍入。
/// </summary>
public sealed class S22FunnelMasteryTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid App1 = Guid.NewGuid();
    private static readonly Guid App2 = Guid.NewGuid();

    private static AnalyticsDbContext NewDb() => new(
        new DbContextOptionsBuilder<AnalyticsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static ConsumeContext<JobApplicationStatusChanged> Ctx(JobApplicationStatusChanged msg,
        Guid? messageId = null)
    {
        var ctx = Substitute.For<ConsumeContext<JobApplicationStatusChanged>>();
        ctx.Message.Returns(msg);
        ctx.MessageId.Returns(messageId ?? Guid.NewGuid());
        ctx.CancellationToken.Returns(CancellationToken.None);
        return ctx;
    }

    private static JobApplicationStatusChanged Change(Guid app, string from, string to)
        => new(app, User, Guid.NewGuid(), from, to);

    private static async Task Live(AnalyticsDbContext db, JobApplicationStatusChanged msg, Guid? id = null)
    {
        var consumer = new JobApplicationStatusChangedConsumer(db,
            NullLogger<JobApplicationStatusChangedConsumer>.Instance);
        await consumer.Consume(Ctx(msg, id));
    }

    private static async Task<HashSet<(Guid App, string Stage)>> StageSetAsync(AnalyticsDbContext db)
        => (await db.StageReachedRows.AsNoTracking().ToListAsync())
            .Select(x => (x.ApplicationId, x.Stage)).ToHashSet();

    private sealed class FakeHistory(IReadOnlyList<JobStatusHistoryRow>? rows) : IJobsStatusHistorySource
    {
        public Task<IReadOnlyList<JobStatusHistoryRow>?> GetStatusHistoryAsync(Guid ownerUserId, CancellationToken ct)
            => Task.FromResult(rows);
    }

    private sealed class FakeTruth : IKnowledgeTruthSource
    {
        public Task<IReadOnlyList<KnowledgeItemTruth>?> GetItemsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<KnowledgeItemTruth>?>([]);
    }

    private sealed class FakeCounts(IReadOnlyDictionary<string, int>? counts) : IJobsStageCounts
    {
        public Task<IReadOnlyDictionary<string, int>?> GetCurrentByStatusAsync(CancellationToken ct)
            => Task.FromResult(counts);
    }

    // ---------- 消费者:每阶段每投递一次;隐含前序阶段;离开不减 ----------

    [Fact]
    public async Task Consumer_EachStagePerApplication_CountedOnce()
    {
        using var db = NewDb();
        await Live(db, Change(App1, "Saved", "Applied"));
        await Live(db, Change(App1, "Applied", "Interview"));
        await Live(db, Change(App1, "Interview", "Rejected"));
        // 再次进入面试(重开)不应新增第二行
        await Live(db, Change(App1, "Rejected", "Saved"));
        await Live(db, Change(App1, "Saved", "Interview"));

        var rows = await db.StageReachedRows.ToListAsync();
        rows.Should().HaveCount(3);
        rows.Select(r => r.Stage).Should().BeEquivalentTo(["Applied", "Screen", "Interview"]);
        rows.Should().OnlyContain(r => r.ApplicationId == App1);
    }

    [Fact]
    public async Task Consumer_ImpliedEarlierStages_InsertedWhenJumpingForward()
    {
        using var db = NewDb();
        // 事件丢失场景:直接收到 Offer,前序 Applied/Screen/Interview 必须补入
        await Live(db, Change(App1, "Interview", "Offer"));

        (await StageSetAsync(db)).Should().BeEquivalentTo(new[]
        {
            (App1, "Applied"), (App1, "Screen"), (App1, "Interview"), (App1, "Offer"),
        });
    }

    [Fact]
    public async Task Consumer_LeavingStatus_DoesNotReduceReached()
    {
        using var db = NewDb();
        await Live(db, Change(App1, "Applied", "Interview"));
        await Live(db, Change(App1, "Interview", "Ghosted"));
        await Live(db, Change(App1, "Ghosted", "Paused"));

        (await StageSetAsync(db)).Should().Contain((App1, "Interview"));
        (await db.StageReachedRows.CountAsync()).Should().Be(3);
    }

    [Fact]
    public async Task Consumer_NonFunnelStatus_RecordsNothing()
    {
        using var db = NewDb();
        await Live(db, Change(App1, "Saved", "Rejected"));
        await Live(db, Change(App1, "Rejected", "Saved"));

        (await db.StageReachedRows.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Consumer_RedeliveredEvent_IsIdempotent()
    {
        using var db = NewDb();
        var id = Guid.NewGuid();
        await Live(db, Change(App1, "Applied", "Screen"), id);
        await Live(db, Change(App1, "Applied", "Screen"), id);

        (await db.StageReachedRows.CountAsync()).Should().Be(2);
    }

    // ---------- 重建 = 实时消费 ----------

    [Fact]
    public async Task Rebuild_ProducesSameRows_AsLiveConsumption()
    {
        using var live = NewDb();
        var events = new[]
        {
            Change(App1, "Saved", "Applied"),
            Change(App1, "Applied", "Interview"),
            Change(App1, "Interview", "Rejected"),
            Change(App2, "Saved", "Applied"),
            Change(App2, "Applied", "Screen"),
            Change(App2, "Screen", "Offer"),
        };
        foreach (var e in events) await Live(live, e);
        var liveSet = await StageSetAsync(live);

        // 历史:Jobs 侧同样的状态流转(含 Saved 初始记录,应被忽略)
        var t0 = DateTimeOffset.UtcNow.AddDays(-10);
        var history = new List<JobStatusHistoryRow>
        {
            new(App1, "Saved", t0), new(App1, "Applied", t0.AddDays(1)),
            new(App1, "Interview", t0.AddDays(2)), new(App1, "Rejected", t0.AddDays(3)),
            new(App2, "Saved", t0), new(App2, "Applied", t0.AddDays(1)),
            new(App2, "Screen", t0.AddDays(2)), new(App2, "Offer", t0.AddDays(3)),
        };

        using var rebuilt = NewDb();
        var handler = new RebuildProjectionCommandHandler(rebuilt, new FakeTruth(), new FakeHistory(history));
        var r = await handler.Handle(new RebuildProjectionCommand(User), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.StageReachedRows.Should().Be(liveSet.Count);
        (await StageSetAsync(rebuilt)).Should().BeEquivalentTo(liveSet);
        r.Value.ProjectionMatchesTruthAfter.Should().BeTrue();
    }

    [Fact]
    public async Task Rebuild_HistoryUnavailable_FailsAndLeavesStageRowsUntouched()
    {
        using var db = NewDb();
        await Live(db, Change(App1, "Applied", "Interview"));
        var before = await StageSetAsync(db);

        var handler = new RebuildProjectionCommandHandler(db, new FakeTruth(), new FakeHistory(null));
        var r = await handler.Handle(new RebuildProjectionCommand(User), default);

        r.IsSuccess.Should().BeFalse();
        (await StageSetAsync(db)).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task Reconcile_StageDrift_ReportsDifference()
    {
        using var db = NewDb();
        // 投影缺了 App1 的 Interview(只到 Applied)
        db.StageReachedRows.Add(new StageReached(User, App1, "Applied", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var history = new List<JobStatusHistoryRow>
        {
            new(App1, "Applied", DateTimeOffset.UtcNow), new(App1, "Interview", DateTimeOffset.UtcNow),
        };

        var handler = new ReconcileProjectionQueryHandler(db, new FakeTruth(), new FakeHistory(history));
        var r = await handler.Handle(new ReconcileProjectionQuery(User), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.IsConsistent.Should().BeFalse();
        r.Value.Differences.Should().Contain(d => d.Scope == "stage" && d.Key == "Interview");
        (await db.StageReachedRows.CountAsync()).Should().Be(1, "对账只读,不得写库");
    }

    [Fact]
    public void Derivation_KeepsEarliestTime_AndIgnoresNonFunnelStatuses()
    {
        var t0 = DateTimeOffset.UtcNow.AddDays(-5);
        var rows = StageReachedDerivation.Derive(User, new[]
        {
            (App1, "Interview", t0.AddDays(2)),
            (App1, "Applied", t0),
            (App1, "Saved", t0.AddDays(-1)),
        });

        // Interview 隐含 Screen 与 Applied;Saved 不是漏斗阶段
        rows.Should().HaveCount(3);
        rows.Single(x => x.Stage == "Applied").FirstReachedAt.Should().Be(t0);
        rows.Single(x => x.Stage == "Screen").FirstReachedAt.Should().Be(t0.AddDays(2));
        rows.Single(x => x.Stage == "Interview").FirstReachedAt.Should().Be(t0.AddDays(2));
    }

    // ---------- 漏斗查询 ----------

    [Fact]
    public async Task Funnel_ReachedConversionAndCurrent_AreLabelledSeparately()
    {
        using var db = NewDb();
        // 4 个投递到达 Applied,3 个到达 Screen,2 个到达 Interview,1 个到达 Offer
        var now = DateTimeOffset.UtcNow;
        var apps = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        for (var i = 0; i < 4; i++) db.StageReachedRows.Add(new StageReached(User, apps[i], "Applied", now));
        for (var i = 0; i < 3; i++) db.StageReachedRows.Add(new StageReached(User, apps[i], "Screen", now));
        for (var i = 0; i < 2; i++) db.StageReachedRows.Add(new StageReached(User, apps[i], "Interview", now));
        db.StageReachedRows.Add(new StageReached(User, apps[0], "Offer", now));
        await db.SaveChangesAsync();

        var current = new Dictionary<string, int> { ["Applied"] = 2, ["Interview"] = 1, ["Offer"] = 1 };
        var handler = new GetFunnelQueryHandler(db, new FakeCounts(current));
        var r = await handler.Handle(new GetFunnelQuery(User), default);

        r.IsSuccess.Should().BeTrue();
        var f = r.Value;
        f.CurrentAvailable.Should().BeTrue();
        f.Stages.Select(s => s.Stage).Should().Equal("Applied", "Screen", "Interview", "Offer", "Accepted");

        var applied = f.Stages[0];
        applied.Reached.Should().Be(4);
        applied.Current.Should().Be(2);
        applied.ConversionFromPrevious.Should().BeNull("首阶段没有前序");

        f.Stages[1].Reached.Should().Be(3);
        f.Stages[1].ConversionFromPrevious.Should().Be(75.0);
        f.Stages[1].Current.Should().Be(0, "Screen 当前无投递");

        f.Stages[2].ConversionFromPrevious.Should().BeApproximately(66.7, 0.05);
        f.Stages[3].ConversionFromPrevious.Should().Be(50.0);

        // Accepted 无人到达:分子 0,分母 1 → 0%;current 缺席 ⇒ 0
        f.Stages[4].Reached.Should().Be(0);
        f.Stages[4].ConversionFromPrevious.Should().Be(0.0);
    }

    [Fact]
    public async Task Funnel_ZeroDenominator_GivesNullConversion_NotZero()
    {
        using var db = NewDb();
        db.StageReachedRows.Add(new StageReached(User, App1, "Interview", DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        var r = await new GetFunnelQueryHandler(db, new FakeCounts(null))
            .Handle(new GetFunnelQuery(User), default);

        r.Value.CurrentAvailable.Should().BeFalse();
        r.Value.Stages.Should().OnlyContain(s => s.Current == null);
        // Applied 为 0 → Screen 的转化率分母为 0 → null(不是 0)
        r.Value.Stages[1].ConversionFromPrevious.Should().BeNull();
    }

    [Fact]
    public async Task Funnel_WindowFiltersByFirstReachedDate()
    {
        using var db = NewDb();
        var day = new DateOnly(2026, 11, 1);
        db.StageReachedRows.Add(new StageReached(User, App1, "Applied",
            new DateTimeOffset(day.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero)));
        db.StageReachedRows.Add(new StageReached(User, App2, "Applied",
            new DateTimeOffset(day.AddDays(10).ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero)));
        await db.SaveChangesAsync();

        var r = await new GetFunnelQueryHandler(db, new FakeCounts(null))
            .Handle(new GetFunnelQuery(User, day, day.AddDays(1)), default);

        r.Value.Stages[0].Reached.Should().Be(1);
        r.Value.From.Should().Be("2026-11-01");
    }

    [Fact]
    public void Validator_RejectsFromAfterTo()
    {
        var v = new GetFunnelQueryValidator();
        v.Validate(new GetFunnelQuery(User, new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1)))
            .IsValid.Should().BeFalse();
    }

    // ---------- 转化率纯函数 ----------

    [Theory]
    [InlineData(1, 3, 33.3)]
    [InlineData(2, 3, 66.7)]
    [InlineData(0, 5, 0.0)]
    [InlineData(5, 5, 100.0)]
    public void ConversionPercent_RoundsToOneDecimal(int reached, int prev, double expected)
        => FunnelMath.ConversionPercent(reached, prev).Should().Be(expected);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 0)]
    public void ConversionPercent_ZeroOrMissingDenominator_IsNull(int reached, int prev)
        => FunnelMath.ConversionPercent(reached, prev).Should().BeNull();

    [Fact]
    public void ConversionPercent_MissingPrevious_IsNull()
        => FunnelMath.ConversionPercent(4, null).Should().BeNull();

    // ---------- 掌握度:取最新行 ----------

    private static MasteryBreakdown Row(DateOnly date, string topic, int total, int mastered)
        => new(User, date, topic, total, mastered, learning: 0, fresh: total - mastered);

    [Fact]
    public void Mastery_CountDropsFromFiveToThree_ShowsThree()
    {
        var d1 = new DateOnly(2026, 11, 1);
        var d2 = new DateOnly(2026, 11, 2);
        var rows = new[] { Row(d1, "C#", 5, 5), Row(d2, "C#", 3, 3) };

        var latest = MasteryReconciliation.LatestPerCategory(rows);

        latest.Should().HaveCount(1);
        latest[0].Total.Should().Be(3);
        latest[0].Mastered.Should().Be(3);
    }

    [Fact]
    public void Mastery_CaseVariantsOfOneCategory_MergeIntoOne()
    {
        var d = new DateOnly(2026, 11, 2);
        var rows = new[] { Row(d, "C#", 2, 1), Row(d, "c#", 3, 0) };

        var latest = MasteryReconciliation.LatestPerCategory(rows);

        latest.Should().HaveCount(1);
        latest[0].Total.Should().Be(5);
        latest[0].Mastered.Should().Be(1);
    }

    [Fact]
    public async Task Dashboard_Mastery_UsesLatestRow_NotMaxAcrossDates()
    {
        using var db = NewDb();
        db.MasteryBreakdowns.Add(Row(new DateOnly(2026, 11, 1), "SQL", 5, 5));
        db.MasteryBreakdowns.Add(Row(new DateOnly(2026, 11, 2), "SQL", 3, 3));
        await db.SaveChangesAsync();

        var masteryRows = await db.MasteryBreakdowns.AsNoTracking().ToListAsync();
        var mastery = MasteryReconciliation.LatestPerCategory(masteryRows);

        mastery.Single().Total.Should().Be(3);
    }
}
