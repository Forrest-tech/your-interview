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
/// S21(module-review 2026-12):能力事件按来源写入 + 雷达按来源取最新值。
/// 覆盖 spec §8:各消费者写对来源与维度并跳过 null;文本作答跳过口语维度;
/// 最新值按来源取而不混算;无数据维度 hasData=false;重投幂等;趋势按来源。
/// </summary>
public sealed class S21AbilityEventsTests
{
    private static readonly Guid User = Guid.NewGuid();

    private static AnalyticsDbContext NewDb() => new(
        new DbContextOptionsBuilder<AnalyticsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static ConsumeContext<T> Ctx<T>(T msg, Guid? messageId = null) where T : class
    {
        var ctx = Substitute.For<ConsumeContext<T>>();
        ctx.Message.Returns(msg);
        ctx.MessageId.Returns(messageId ?? Guid.NewGuid());
        ctx.CancellationToken.Returns(CancellationToken.None);
        return ctx;
    }

    private static async Task Consume<TEvent, TConsumer>(AnalyticsDbContext db, TConsumer consumer,
        TEvent msg, Guid? messageId = null)
        where TEvent : class
        where TConsumer : IConsumer<TEvent>
        => await consumer.Consume(Ctx(msg, messageId));

    private static Task Interview(AnalyticsDbContext db, InterviewAnalysisCompleted m, Guid? id = null)
        => Consume(db, new InterviewAnalysisCompletedConsumer(db,
            NullLogger<InterviewAnalysisCompletedConsumer>.Instance), m, id);

    private static Task Mock(AnalyticsDbContext db, MockAnswerScored m, Guid? id = null)
        => Consume(db, new MockAnswerScoredConsumer(db,
            NullLogger<MockAnswerScoredConsumer>.Instance), m, id);

    private static Task Practice(AnalyticsDbContext db, PracticeTakeScored m, Guid? id = null)
        => Consume(db, new PracticeTakeScoredConsumer(db,
            NullLogger<PracticeTakeScoredConsumer>.Instance), m, id);

    private static InterviewAnalysisCompleted Iv(int? pron, int? flu, int? sent, int? struc, int? tech, int? rel)
        => new(Guid.NewGuid(), User, pron, flu, sent, struc, tech, rel, DateTimeOffset.UtcNow);

    private static MockAnswerScored Mk(string mode, int? pron, int? flu, int? sent = 60, int? struc = 60,
        int? tech = 60, int? rel = 60)
        => new(User, Guid.NewGuid(), Guid.NewGuid(), mode, pron, flu, sent, struc, tech, rel,
            DateTimeOffset.UtcNow);

    private static AbilitySnapshot Snap(DateOnly date, string dim, int score, string source)
        => new(User, date, dim, score, source);

    // ---------- 消费者:来源 + 维度 + null 跳过 ----------

    [Fact] // 面试:全部六维 → interview 来源;null 维度不写
    public async Task Interview_WritesNonNullDimensionsOnly_WithInterviewSource()
    {
        using var db = NewDb();
        await Interview(db, Iv(70, 75, null, 78, 82, 79));

        var rows = await db.AbilitySnapshots.ToListAsync();
        rows.Should().OnlyContain(r => r.Source == "interview");
        rows.Select(r => r.Dimension).Should().BeEquivalentTo(
            ["pronunciation", "fluency", "structure", "technicalDepth", "relevance"]);
        rows.Should().NotContain(r => r.Dimension == "sentenceIntegrity");
    }

    [Fact] // boundary:文本面试 pronunciation=null → 不写发音,不记 0
    public async Task Interview_NullPronunciation_IsSkippedNotZero()
    {
        using var db = NewDb();
        await Interview(db, Iv(null, 60, null, 60, 60, 60));

        (await db.AbilitySnapshots.AnyAsync(r => r.Dimension == "pronunciation")).Should().BeFalse();
    }

    [Fact] // 模拟文本作答:口语维度(发音/流利度)跳过,其余四维写 mock 来源
    public async Task Mock_TextAnswer_SkipsSpeakingDimensions()
    {
        using var db = NewDb();
        await Mock(db, Mk("text", 80, 80, 61, 62, 63, 64));

        var rows = await db.AbilitySnapshots.ToListAsync();
        rows.Should().OnlyContain(r => r.Source == "mock");
        rows.Select(r => r.Dimension).Should().BeEquivalentTo(
            ["sentenceIntegrity", "structure", "technicalDepth", "relevance"]);
    }

    [Fact] // 模拟语音作答:口语维度计入 mock 来源
    public async Task Mock_VoiceAnswer_KeepsSpeakingDimensions()
    {
        using var db = NewDb();
        await Mock(db, Mk("voice", 80, 70));

        var rows = await db.AbilitySnapshots.ToListAsync();
        rows.Should().Contain(r => r.Dimension == "pronunciation" && r.Score == 80 && r.Source == "mock");
        rows.Should().Contain(r => r.Dimension == "fluency" && r.Score == 70 && r.Source == "mock");
    }

    [Theory] // boundary:未知/空 AnswerMode 按文本处理(保守,不把猜测写进雷达)
    [InlineData("")]
    [InlineData("unknown")]
    public async Task Mock_UnknownAnswerMode_TreatedAsText(string mode)
    {
        using var db = NewDb();
        await Mock(db, Mk(mode, 80, 70));

        (await db.AbilitySnapshots.AnyAsync(r => r.Dimension == "pronunciation")).Should().BeFalse();
        (await db.AbilitySnapshots.AnyAsync(r => r.Dimension == "fluency")).Should().BeFalse();
    }

    [Fact] // 练习录音:发音 + 流利度 → practice 来源;null 跳过
    public async Task Practice_WritesPronunciationAndFluency_WithPracticeSource()
    {
        using var db = NewDb();
        await Practice(db, new PracticeTakeScored(User, Guid.NewGuid(), 88, null, DateTimeOffset.UtcNow));

        var rows = await db.AbilitySnapshots.ToListAsync();
        rows.Should().ContainSingle().Which.Should().Match<AbilitySnapshot>(
            r => r.Dimension == "pronunciation" && r.Score == 88 && r.Source == "practice");
    }

    // ---------- 幂等 ----------

    [Fact] // 重投:同一 MessageId 二次投递 → 台账拦下,分数不被二次覆盖
    public async Task Redelivery_SameMessageId_IsIdempotent()
    {
        using var db = NewDb();
        var id = Guid.NewGuid();
        await Practice(db, new PracticeTakeScored(User, Guid.NewGuid(), 70, 70, DateTimeOffset.UtcNow), id);
        await Practice(db, new PracticeTakeScored(User, Guid.NewGuid(), 10, 10, DateTimeOffset.UtcNow), id);

        var rows = await db.AbilitySnapshots.ToListAsync();
        rows.Should().HaveCount(2);
        rows.Should().OnlyContain(r => r.Score == 70);
        (await db.ProcessedEvents.CountAsync()).Should().Be(1);
    }

    // ---------- 雷达:最新值、按来源、hasData ----------

    [Fact] // 最新值取 Date 最大的一条(不是插入顺序),previous 为其前一条,best 为历史最高
    public void Radar_LatestPerSourceAndDimension_ByDate_NotInsertionOrder()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var rows = new[]
        {
            Snap(today, "structure", 70, "interview"),
            Snap(today.AddDays(-2), "structure", 90, "interview"),
            Snap(today.AddDays(-1), "structure", 60, "interview"),
        };

        var radar = AbilityRadarBuilder.Build(rows);
        var p = radar.Sources.Single(x => x.Source == "interview").Points.Single(x => x.Dimension == "structure");
        p.Current.Should().Be(70);
        p.Previous.Should().Be(60);
        p.Best.Should().Be(90);
        p.ChangeFromPrevious.Should().Be(10);
        p.HasData.Should().BeTrue();
    }

    [Fact] // 不同来源永不混算:interview 与 mock 的同名维度各自取最新
    public void Radar_SourcesNeverMixed()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var rows = new[]
        {
            Snap(today, "fluency", 40, "interview"),
            Snap(today, "fluency", 90, "mock"),
        };

        var radar = AbilityRadarBuilder.Build(rows);
        radar.Sources.Single(x => x.Source == "interview").Points
            .Single(x => x.Dimension == "fluency").Current.Should().Be(40);
        radar.Sources.Single(x => x.Source == "mock").Points
            .Single(x => x.Dimension == "fluency").Current.Should().Be(90);
    }

    [Fact] // boundary:无数据的维度 hasData=false 且 current 为 null(不是 0);四个来源恒在
    public void Radar_NoDataDimensions_FlaggedNotZero()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var radar = AbilityRadarBuilder.Build([Snap(today, "technicalDepth", 55, "knowledge")]);

        radar.Sources.Select(x => x.Source).Should().Equal("interview", "mock", "practice", "knowledge");
        var knowledge = radar.Sources.Single(x => x.Source == "knowledge").Points;
        knowledge.Single(x => x.Dimension == "technicalDepth").HasData.Should().BeTrue();
        var missing = knowledge.Where(x => x.Dimension != "technicalDepth");
        missing.Should().OnlyContain(x => !x.HasData && x.Current == null && x.Best == null);
        var interview = radar.Sources.Single(x => x.Source == "interview").Points;
        interview.Should().OnlyContain(x => !x.HasData && x.Current == null);
    }

    [Fact] // 按来源过滤只返回该来源
    public void Radar_SourceFilter_ReturnsOnlyThatSource()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var radar = AbilityRadarBuilder.Build([Snap(today, "fluency", 50, "mock")], onlySource: "mock");

        radar.Sources.Should().ContainSingle().Which.Source.Should().Be("mock");
    }

    [Fact] // 主来源:interview 优先,其次 mock;都没有 → null
    public void PrimarySource_PrefersInterview_ThenMock_ThenNull()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        AbilityRadarBuilder.PrimarySource([Snap(today, "fluency", 50, "mock"), Snap(today, "fluency", 80, "interview")])
            .Should().Be("interview");
        AbilityRadarBuilder.PrimarySource([Snap(today, "fluency", 50, "mock")]).Should().Be("mock");
        AbilityRadarBuilder.PrimarySource(Array.Empty<AbilitySnapshot>()).Should().BeNull();
    }

    // ---------- 趋势按来源 ----------

    [Fact] // 指定来源:只看该来源的点
    public void Trend_SourceFilter_OnlyThatSource()
    {
        var end = DateOnly.FromDateTime(DateTime.UtcNow);
        var rows = new[]
        {
            Snap(end, "fluency", 40, "interview"),
            Snap(end, "fluency", 95, "mock"),
        };

        var series = AbilityTrendAggregation.Build(rows, end, 30, "interview");
        series.Should().ContainSingle().Which.Latest.Should().Be(40);
    }

    [Fact] // 缺省来源:取主来源(interview 有数据则只用 interview)
    public void Trend_DefaultSource_IsPrimary()
    {
        var end = DateOnly.FromDateTime(DateTime.UtcNow);
        var rows = new[]
        {
            Snap(end, "fluency", 40, "interview"),
            Snap(end, "fluency", 95, "mock"),
        };

        var source = AbilityTrendAggregation.ResolveSource(rows, end, 30);
        source.Should().Be("interview");
        AbilityTrendAggregation.Build(rows, end, 30, source).Single().Latest.Should().Be(40);
    }
}
