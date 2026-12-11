using FluentAssertions;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S21(module-review 2026-12):Assessment 评分发布 MockAnswerScored / PracticeTakeScored 的
/// MassTransit 测试夹具验证。用 AddMassTransitTestHarness 捕获真实 Publish 调用(经 harness.Bus)。
/// DB 门控同仓内先例(SessionHandlerBehaviorTests):连不上测试库时跳过。
/// boundary 类别:AnswerMode 固定 text;PronScore 缺失时回落 AccuracyScore;两者皆空 → null。
/// </summary>
public sealed class S21ScorePublisherTests : IAsyncLifetime
{
    // 测试库连接:优先读 TEST_DB_CONNECTION(scripts/dotnet-in-docker.sh 注入,指向测试库 5434,绝不连真实库 5432)
    private static readonly string Cs = Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=host.docker.internal;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private bool _available;
    private readonly List<Guid> _users = [];

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); }
        catch { _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available || _users.Count == 0) return;
        await using var db = NewDb();
        var sessions = await db.Sessions.IgnoreQueryFilters().Where(s => _users.Contains(s.UserId)).ToListAsync();
        db.Sessions.RemoveRange(sessions);
        var recs = await db.Recordings.IgnoreQueryFilters().Where(r => _users.Contains(r.UserId)).ToListAsync();
        db.Recordings.RemoveRange(recs);
        await db.SaveChangesAsync();
    }

    private static AssessmentDbContext NewDb()
        => new(new DbContextOptionsBuilder<AssessmentDbContext>().UseNpgsql(Cs).Options);

    private Guid NewUser() { var u = Guid.NewGuid(); _users.Add(u); return u; }

    [Fact] // 主路径:模拟题评分落库 → 发布 MockAnswerScored(text、六维原样、会话/题目 id 正确)
    public async Task ScoringMockAnswer_PublishesMockAnswerScored()
    {
        if (!_available) return;
        var user = NewUser();
        var sid = Guid.Empty;
        await using (var db = NewDb())
        {
            var created = await new CreateSessionCommandHandler(db).Handle(
                new CreateSessionCommand(user, "S21 发布测试", SessionMode.FullLoop, null, null, 3, "en", Guid.NewGuid()), default);
            created.IsSuccess.Should().BeTrue();
            sid = created.Value;
        }
        Guid qid;
        await using (var db = NewDb())
        {
            var added = await new AddQuestionsCommandHandler(db).Handle(
                new AddQuestionsCommand(sid, user,
                    [new QuestionDraftIn("解释 TCP 三次握手", "Technical", 3, null)]), default);
            added.IsSuccess.Should().BeTrue();
            qid = added.Value.Single();
        }

        var harness = await StartHarness();
        await using (var db = NewDb())
        {
            var r = await new ScoreQuestionCommandHandler(db, harness.Bus).Handle(
                new ScoreQuestionCommand(sid, qid, user, 70, 60, 80, 75, 65, 55, "评语", null, null, null,
                    []), default);
            r.IsSuccess.Should().BeTrue();
        }

        var sent = harness.Published.Select<MockAnswerScored>().Single().Context.Message;
        sent.UserId.Should().Be(user);
        sent.SessionId.Should().Be(sid);
        sent.QuestionId.Should().Be(qid);
        sent.AnswerMode.Should().Be("text");
        sent.Pronunciation.Should().Be(70);
        sent.Fluency.Should().Be(60);
        sent.SentenceIntegrity.Should().Be(80);
        sent.Structure.Should().Be(75);
        sent.TechnicalDepth.Should().Be(65);
        sent.Relevance.Should().Be(55);
    }

    [Fact] // 主路径:练习录音评分落库 → 发布 PracticeTakeScored(PronScore 优先,四舍五入)
    public async Task SavingPracticeScore_PublishesPracticeTakeScored()
    {
        if (!_available) return;
        var user = NewUser();
        var rec = await SeedRecordingAsync(user);

        var harness = await StartHarness();
        await using (var db = NewDb())
        {
            var r = await new SaveRecordingScoreCommandHandler(db, harness.Bus).Handle(
                new SaveRecordingScoreCommand(user, rec, 86.6, 70.0, 91.4, null, null, "hi", null,
                    "eastus", "hi"), default);
            r.IsSuccess.Should().BeTrue();
        }

        var sent = harness.Published.Select<PracticeTakeScored>().Single().Context.Message;
        sent.UserId.Should().Be(user);
        sent.RecordingId.Should().Be(rec);
        sent.Pronunciation.Should().Be(87);
        sent.Fluency.Should().Be(91);
    }

    [Fact] // boundary:PronScore 缺失 → 回落 AccuracyScore
    public async Task PracticeScore_MissingPronScore_FallsBackToAccuracy()
    {
        if (!_available) return;
        var user = NewUser();
        var rec = await SeedRecordingAsync(user);

        var harness = await StartHarness();
        await using (var db = NewDb())
        {
            await new SaveRecordingScoreCommandHandler(db, harness.Bus).Handle(
                new SaveRecordingScoreCommand(user, rec, null, 64.2, null, null, null, "hi", null,
                    "eastus", "hi"), default);
        }

        var sent = harness.Published.Select<PracticeTakeScored>().Single().Context.Message;
        sent.Pronunciation.Should().Be(64);
        sent.Fluency.Should().BeNull();
    }

    private async Task<Guid> SeedRecordingAsync(Guid user)
    {
        await using var db = NewDb();
        var rec = new PracticeRecording(Guid.NewGuid(), user, Guid.NewGuid(),
            "s21/test.wav", "audio/wav", 100, 1.5);
        db.Recordings.Add(rec);
        await db.SaveChangesAsync();
        return rec.Id;
    }

    private static async Task<ITestHarness> StartHarness()
    {
        var services = new ServiceCollection();
        services.AddMassTransitTestHarness();
        var provider = services.BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        return harness;
    }
}
