using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Ai;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S20 逐题自动复盘 → 弱技术题建议:纯规则、任务状态机(退避/上限/幂等)、以及真库的入队与执行链路。
/// 真库部分门控同 PrepPlanFlowTests:REQUIRE_TEST_DB=1 时不可达即失败,否则跳过。
/// 测试库只走 TEST_DB_CONNECTION(默认 5434),绝不指向 5432。
/// </summary>
public sealed class WeakRulesAndJobStateTests
{
    [Theory]
    [InlineData(59, 80, 80, true)]
    [InlineData(60, 80, 80, false)]
    [InlineData(80, 0, 80, true)]
    [InlineData(80, 80, 59, true)]
    [InlineData(100, 100, 100, false)]
    public void IsWeak_Uses_Strict_Threshold_On_Any_Dimension(int r, int d, int x, bool expected)
    {
        WeakQuestionRules.IsWeak(new WeakQuestionRules.Scores(r, d, x, null)).Should().Be(expected);
    }

    [Fact]
    public void ReadScores_Scales_0_10_To_0_100_And_Reads_Standard_Answer()
    {
        const string json = """
            {"overall":4,"dims":{"relevance":{"score":5,"comment":"","fix":""},
            "depth":{"score":6.5,"comment":"","fix":""},"expression":{"score":4,"comment":"","fix":""},
            "pronunciation":{"score":null,"comment":"","fix":""}},
            "stdSpoken":"口语版","stdTechnical":"技术版"}
            """;

        var s = WeakQuestionRules.ReadScores(json);

        s.Should().NotBeNull();
        s!.Relevance.Should().Be(50);
        s.Depth.Should().Be(65);
        s.Expression.Should().Be(40);
        s.SuggestedAnswer.Should().Be("技术版");
    }

    [Fact]
    public void ReadScores_Falls_Back_To_Spoken_Answer_And_Treats_Missing_Dimension_As_Not_Weak()
    {
        const string json = """{"dims":{"relevance":{"score":3}},"stdSpoken":"口语版"}""";

        var s = WeakQuestionRules.ReadScores(json);

        s!.Relevance.Should().Be(30);
        s.Depth.Should().Be(100);
        s.Expression.Should().Be(100);
        s.SuggestedAnswer.Should().Be("口语版");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"overall\":3}")]
    public void ReadScores_Returns_Null_When_No_Usable_Review(string? json)
    {
        WeakQuestionRules.ReadScores(json).Should().BeNull();
    }

    [Theory]
    [InlineData(QuestionCategory.Technical, true)]
    [InlineData(QuestionCategory.SystemDesign, true)]
    [InlineData(QuestionCategory.HonestyBoundary, true)]
    [InlineData(QuestionCategory.Behavioral, false)]
    [InlineData(QuestionCategory.Screening, false)]
    [InlineData(QuestionCategory.SmallTalk, false)]
    public void Only_Technical_Categories_Count(QuestionCategory category, bool expected)
    {
        WeakQuestionRules.IsTechnical(category).Should().Be(expected);
    }

    [Fact]
    public void Backoff_Doubles_And_Caps_At_Eight_Minutes()
    {
        QuestionReviewJob.BackoffAfter(1).Should().Be(TimeSpan.FromMinutes(1));
        QuestionReviewJob.BackoffAfter(2).Should().Be(TimeSpan.FromMinutes(2));
        QuestionReviewJob.BackoffAfter(3).Should().Be(TimeSpan.FromMinutes(4));
        QuestionReviewJob.BackoffAfter(4).Should().Be(TimeSpan.FromMinutes(8));
        QuestionReviewJob.BackoffAfter(5).Should().Be(TimeSpan.FromMinutes(8));
    }

    [Fact]
    public void Failed_Attempts_Back_Off_Then_Die_At_Max()
    {
        var now = DateTimeOffset.UtcNow;
        var job = new QuestionReviewJob(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now);

        job.MarkAttemptFailed("boom 1", now);
        job.Status.Should().Be(QuestionReviewJobStatus.Pending);
        job.NextAttemptAt.Should().Be(now + TimeSpan.FromMinutes(1));

        for (var i = 2; i < job.MaxAttempts; i++) job.MarkAttemptFailed($"boom {i}", now);
        job.Status.Should().Be(QuestionReviewJobStatus.Pending);

        job.MarkAttemptFailed("final", now);
        job.Status.Should().Be(QuestionReviewJobStatus.Dead);
        job.NextAttemptAt.Should().BeNull();
        job.LastError.Should().Be("final");
    }

    [Fact]
    public void Succeeded_Job_Is_Closed_And_Ignores_Later_Failures()
    {
        var now = DateTimeOffset.UtcNow;
        var job = new QuestionReviewJob(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now);

        job.MarkSucceeded(now);
        job.MarkAttemptFailed("late", now);

        job.Status.Should().Be(QuestionReviewJobStatus.Succeeded);
        job.Attempts.Should().Be(1);
    }
}

/// <summary>真库 + 假 AI:入队门控、逐题复盘链路、弱技术题发布、一轮只发一次、失败退避。</summary>
public sealed class WeakQuestionJobPipelineTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private bool _available;

    /// <summary>可配置的假 AI:记录每次调用的 purpose;按 purpose 返回预设文本或抛错。</summary>
    private sealed class FakeAi(bool hasKey) : IAiGatewayClient
    {
        public List<string> Purposes { get; } = [];
        public Exception? ReviewError { get; set; }
        public string ExtractJson { get; set; } = "[]";

        public Task<ResolvedCredentialDto> GetCredentialAsync(string kind, Guid ownerUserId, CancellationToken ct)
            => Task.FromResult(new ResolvedCredentialDto(kind, hasKey, hasKey ? "sk-test" : null,
                null, null, null, null, null, null, null));

        public Task<AiCompletionResult> CompleteAsync(string purpose, string prompt, string? systemPrompt,
            double? temperature, int? maxTokens, CancellationToken ct)
            => Complete(purpose);

        public Task<AiCompletionResult> CompleteForUserAsync(Guid ownerUserId, string purpose, string prompt,
            string? systemPrompt, double? temperature, int? maxTokens, CancellationToken ct)
            => Complete(purpose);

        private Task<AiCompletionResult> Complete(string purpose)
        {
            Purposes.Add(purpose);
            if (purpose == "question-review-auto" && ReviewError is not null) throw ReviewError;
            var text = purpose == "round-qa-extract" ? ExtractJson : ReviewJson;
            return Task.FromResult(new AiCompletionResult(text, "fake", 1, 1, 1));
        }

        public Task<PrepSourceSettingsDto> GetPrepSourceSettingsAsync(CancellationToken ct)
            => throw new NotSupportedException();

        public Task<PrepSourceSearchDto> SearchPrepSourcesAsync(string source, string company,
            string? role, string? stage, CancellationToken ct)
            => throw new NotSupportedException();

        /// <summary>Q1 技术题弱(relevance 3 → 30);Q2 技术题强;Q3 行为题弱但不计入。</summary>
        public const string ReviewJson = """
            {"round":{"overall":50},"questions":[
              {"sequence":1,"overall":3,"verdict":"偏题","dims":{
                "relevance":{"score":3,"comment":"","fix":""},"depth":{"score":5,"comment":"","fix":""},
                "expression":{"score":7,"comment":"","fix":""},"pronunciation":{"score":null,"comment":"","fix":""}},
                "stdSpoken":"口语A","stdTechnical":"技术A"},
              {"sequence":2,"overall":8,"verdict":"好","dims":{
                "relevance":{"score":8,"comment":"","fix":""},"depth":{"score":8,"comment":"","fix":""},
                "expression":{"score":8,"comment":"","fix":""},"pronunciation":{"score":null,"comment":"","fix":""}},
                "stdSpoken":"口语B","stdTechnical":"技术B"},
              {"sequence":3,"overall":2,"verdict":"差","dims":{
                "relevance":{"score":2,"comment":"","fix":""},"depth":{"score":2,"comment":"","fix":""},
                "expression":{"score":2,"comment":"","fix":""},"pronunciation":{"score":null,"comment":"","fix":""}},
                "stdSpoken":"口语C","stdTechnical":"技术C"}
            ]}
            """;
    }

    public async Task InitializeAsync()
    {
        await using var db = NewDb(Guid.Empty);
        try
        {
            _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available);
            if (_available) await TestDbMigrator.MigrateOnceAsync(db);
        }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static InterviewsDbContext NewDb(Guid userId)
    {
        // 镜像 Program.cs 的 history 表配置(见 MailboxBackfillResumeTests 注释)
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>()
            .UseNpgsql(Cs, npgsql => npgsql.MigrationsHistoryTable(
                "__ef_migrations_history", InterviewsDbContext.Schema))
            .Options;
        return new InterviewsDbContext(opts, new TestCurrentUser());
    }

    /// <summary>建一个条目 + 一轮 + 三道题(Q1/Q2 技术、Q3 行为)。返回 (用户, 条目 id, 轮次 id)。</summary>
    private static async Task<(Guid User, Guid Entry, Guid Round)> SeedWithQuestionsAsync(InterviewsDbContext db)
    {
        var user = Guid.NewGuid();
        var e = new InterviewEntry(Guid.NewGuid(), "S20Co-" + Guid.NewGuid().ToString("N")[..6],
            "Backend Engineer", null, user);
        db.Entries.Add(e);
        await db.SaveChangesAsync();
        var round = e.AddRound("Technical");
        await db.SaveChangesAsync();
        e.AddQuestion("请解释 DI 容器的生命周期", "作用域与单例", QuestionCategory.Technical, 3, round.Id, "面试官 1");
        e.AddQuestion("如何设计限流?", "令牌桶", QuestionCategory.SystemDesign, 3, round.Id, "面试官 1");
        e.AddQuestion("讲讲你的团队冲突", "沟通", QuestionCategory.Behavioral, 3, round.Id, "面试官 2");
        await db.SaveChangesAsync();
        return (user, e.Id, round.Id);
    }

    [Fact]
    public async Task Without_Llm_Key_No_Job_Is_Enqueued()
    {
        if (!_available) return;
        await using var db = NewDb(Guid.Empty);
        var (user, entryId, _) = await SeedWithQuestionsAsync(db);
        var entry = await LoadEntry(db, entryId);

        await QuestionReviewJobs.EnqueueAfterAnalysisAsync(db, new FakeAi(hasKey: false), entry, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();

        (await db.QuestionReviewJobs.IgnoreQueryFilters().AnyAsync(j => j.UserId == user)).Should().BeFalse();
    }

    [Fact]
    public async Task Credential_Lookup_Failure_Means_No_Job_And_Does_Not_Fail_Analysis()
    {
        if (!_available) return;
        await using var db = NewDb(Guid.Empty);
        var (user, entryId, _) = await SeedWithQuestionsAsync(db);
        var entry = await LoadEntry(db, entryId);

        // 基类默认实现抛 NotSupportedException:等同服务令牌未配置
        var ai = new UnconfiguredAi();
        await QuestionReviewJobs.EnqueueAfterAnalysisAsync(db, ai, entry, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();

        (await db.QuestionReviewJobs.IgnoreQueryFilters().AnyAsync(j => j.UserId == user)).Should().BeFalse();
    }

    private sealed class UnconfiguredAi : IAiGatewayClient
    {
        public Task<AiCompletionResult> CompleteAsync(string purpose, string prompt, string? systemPrompt,
            double? temperature, int? maxTokens, CancellationToken ct) => throw new NotSupportedException();
        public Task<PrepSourceSettingsDto> GetPrepSourceSettingsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<PrepSourceSearchDto> SearchPrepSourcesAsync(string source, string company, string? role, string? stage, CancellationToken ct)
            => throw new NotSupportedException();
    }

    [Fact]
    public async Task With_Key_One_Job_Per_Round_And_Never_Requeued_Once_Succeeded()
    {
        if (!_available) return;
        await using var db = NewDb(Guid.Empty);
        var (user, entryId, roundId) = await SeedWithQuestionsAsync(db);
        var ai = new FakeAi(hasKey: true);

        await QuestionReviewJobs.EnqueueAfterAnalysisAsync(db, ai, await LoadEntry(db, entryId), DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();
        // 第二次分析回写:同一轮已有 Pending 任务,不再入队
        await QuestionReviewJobs.EnqueueAfterAnalysisAsync(db, ai, await LoadEntry(db, entryId), DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();

        var jobs = await db.QuestionReviewJobs.AsNoTracking().Where(j => j.UserId == user).ToListAsync();
        jobs.Should().ContainSingle(j => j.RoundId == roundId);
    }

    [Fact]
    public async Task Run_Publishes_Only_Weak_Technical_Questions_Once_And_Closes_Job()
    {
        if (!_available) return;
        await using var db = NewDb(Guid.Empty);
        var (user, entryId, roundId) = await SeedWithQuestionsAsync(db);
        var ai = new FakeAi(hasKey: true);
        var job = new QuestionReviewJob(user, entryId, roundId, DateTimeOffset.UtcNow);
        db.QuestionReviewJobs.Add(job);
        await db.SaveChangesAsync();

        var published = new List<WeakQuestionsIdentified>();
        await QuestionReviewJobs.RunAsync(db, ai, job,
            (evt, _) => { published.Add(evt); return Task.CompletedTask; }, DateTimeOffset.UtcNow, default);
        await db.SaveChangesAsync();

        // 题已存在 → 不抽题;只跑一次逐题复盘,用途标签为 question-review-auto
        ai.Purposes.Should().Equal("question-review-auto");
        published.Should().ContainSingle();
        var evt = published[0];
        evt.UserId.Should().Be(user);
        evt.EntryId.Should().Be(entryId);
        evt.RoundId.Should().Be(roundId);
        // Q1 技术弱 → 入选;Q2 技术强 → 不入选;Q3 行为 → 即使弱也不入选
        evt.Questions.Should().ContainSingle();
        evt.Questions[0].Text.Should().Be("请解释 DI 容器的生命周期");
        evt.Questions[0].Relevance.Should().Be(30);
        evt.Questions[0].SuggestedAnswer.Should().Be("技术A");

        var reloaded = await db.QuestionReviewJobs.AsNoTracking().FirstAsync(j => j.Id == job.Id);
        reloaded.Status.Should().Be(QuestionReviewJobStatus.Succeeded);
    }

    [Fact]
    public async Task Run_Without_Questions_Extracts_First_Then_Reviews()
    {
        if (!_available) return;
        await using var db = NewDb(Guid.Empty);
        var user = Guid.NewGuid();
        var e = new InterviewEntry(Guid.NewGuid(), "S20Extract-" + Guid.NewGuid().ToString("N")[..6],
            "Backend Engineer", null, user);
        db.Entries.Add(e);
        await db.SaveChangesAsync();
        var round = e.AddRound("Technical");
        await db.SaveChangesAsync();
        e.AttachAsset(AssetKind.Transcript, "t.txt", "text/plain", 10, null, null,
            transcriptText: "面试官: 说说 DI 生命周期\n候选人: 单例与作用域……", roundId: round.Id);
        await db.SaveChangesAsync();

        var ai = new FakeAi(hasKey: true)
        {
            ExtractJson = """[{"question":"说说 DI 生命周期","answer":"单例与作用域","askedBy":"面试官 1","category":"Technical"}]"""
        };
        var job = new QuestionReviewJob(user, e.Id, round.Id, DateTimeOffset.UtcNow);
        db.QuestionReviewJobs.Add(job);
        await db.SaveChangesAsync();

        var published = new List<WeakQuestionsIdentified>();
        await QuestionReviewJobs.RunAsync(db, ai, job,
            (evt, _) => { published.Add(evt); return Task.CompletedTask; }, DateTimeOffset.UtcNow, default);

        await db.SaveChangesAsync();

        ai.Purposes.Should().Equal("round-qa-extract", "question-review-auto");
        published.Should().ContainSingle();
        (await db.QuestionReviewJobs.AsNoTracking().FirstAsync(j => j.Id == job.Id)).Status
            .Should().Be(QuestionReviewJobStatus.Succeeded);
    }

    [Fact]
    public async Task Review_Failure_Keeps_Job_Pending_With_Backoff_And_Publishes_Nothing()
    {
        if (!_available) return;
        await using var db = NewDb(Guid.Empty);
        var (user, entryId, roundId) = await SeedWithQuestionsAsync(db);
        var ai = new FakeAi(hasKey: true) { ReviewError = new AiGatewayException("上游限流") };
        var job = new QuestionReviewJob(user, entryId, roundId, DateTimeOffset.UtcNow);
        db.QuestionReviewJobs.Add(job);
        await db.SaveChangesAsync();

        var published = new List<WeakQuestionsIdentified>();
        await QuestionReviewJobs.RunAsync(db, ai, job,
            (evt, _) => { published.Add(evt); return Task.CompletedTask; }, DateTimeOffset.UtcNow, default);

        published.Should().BeEmpty();
        job.Status.Should().Be(QuestionReviewJobStatus.Pending);
        job.Attempts.Should().Be(1);
        job.NextAttemptAt.Should().NotBeNull();
        job.LastError.Should().Contain("上游限流");
    }

    private static async Task<InterviewEntry> LoadEntry(InterviewsDbContext db, Guid id)
        => await db.Entries.IgnoreQueryFilters()
            .Include(x => x.Rounds).Include(x => x.Questions).Include(x => x.Assets)
            .FirstAsync(x => x.Id == id);

    [Fact]
    public async Task Lost_Lease_Stops_Without_Llm_Call_Or_Publish()
    {
        if (!_available) return;
        await using var db = NewDb(Guid.Empty);
        var (user, entryId, roundId) = await SeedWithQuestionsAsync(db);
        var ai = new FakeAi(hasKey: true);
        var job = new QuestionReviewJob(user, entryId, roundId, DateTimeOffset.UtcNow);
        db.QuestionReviewJobs.Add(job);
        await db.SaveChangesAsync();

        // owner-A 认领后卡顿,租约被 owner-C 接管(A 的租约已不再属于 A)
        await using (var claim = NewDb(Guid.Empty))
        {
            (await QuestionReviewJobs.ClaimDueAsync(claim, "owner-A", DateTimeOffset.UtcNow,
                TimeSpan.FromMinutes(10), 1000, default)).Select(j => j.Id).Should().Contain(job.Id);
        }
        await using (var takeover = NewDb(Guid.Empty))
        {
            await takeover.QuestionReviewJobs.Where(j => j.Id == job.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.LockedBy, "owner-C"));
        }

        var published = new List<WeakQuestionsIdentified>();
        var run = () => QuestionReviewJobs.RunAsync(db, ai, job,
            (evt, _) => { published.Add(evt); return Task.CompletedTask; }, DateTimeOffset.UtcNow, default,
            new ReviewLeaseGuard("owner-A", TimeSpan.FromMinutes(10)));

        await run.Should().ThrowAsync<QuestionReviewLeaseLostException>();
        published.Should().BeEmpty("租约丢失后不得发布");
        ai.Purposes.Should().BeEmpty("续租被拒应在任何 LLM 调用之前停止");

        await using var check = NewDb(Guid.Empty);
        var row = await check.QuestionReviewJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id);
        row.Status.Should().Be(QuestionReviewJobStatus.Pending, "由新持有者负责,本副本不改写终态");
        row.LockedBy.Should().Be("owner-C");
    }
}
