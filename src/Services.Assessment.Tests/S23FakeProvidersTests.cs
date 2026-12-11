using FluentAssertions;
using MassTransit;
using MassTransit.Testing;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using YourInterview.BuildingBlocks.Ai;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Infrastructure.Persistence;
using YourInterview.Services.Assessment.Infrastructure.Speech;
using YourInterview.Services.Assessment.Infrastructure.Storage;
using YourInterview.SharedContracts.Ai;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// module-review 2026-12 · S23/S21:模拟提供方(Speech:Provider=Fake、Llm:Provider=Fake)的验证。
/// 覆盖:webm 上传通过假语音管线;诚实评分(未测量维度为 null);假 LLM 输出解析为现有 DTO;
/// 口述作答的 S21 事件(MockAnswerScored)经假提供方发布。
/// 纯逻辑用例无需数据库;DB 用例沿用仓内门控(连不上测试库 TEST_DB_CONNECTION 时跳过)。
/// </summary>
public sealed class S23FakeProvidersTests : IAsyncLifetime
{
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
        await db.SaveChangesAsync();
    }

    private static AssessmentDbContext NewDb()
        => new(new DbContextOptionsBuilder<AssessmentDbContext>().UseNpgsql(Cs).Options);

    private Guid NewUser() { var u = Guid.NewGuid(); _users.Add(u); return u; }

    private static readonly SpeechKeySnapshot NoCreds = new(null, "fake", null);

    // ---------------- 假语音转写 ----------------

    [Fact] // 主路径:webm 上传经假转写 → Success、固定转写、逐词时间轴
    public async Task Fake_stt_accepts_webm_upload_and_returns_fixed_transcript()
    {
        var stt = new FakeSttClient();
        var r = await stt.TranscribeAsync([1, 2, 3, 4], "audio/webm", NoCreds, default);

        r.Status.Should().Be("Success");
        r.Text.Should().Be(FakeSttClient.Transcript);
        r.Words.Should().HaveCount(FakeSttClient.Transcript.Split(' ').Length);
        r.Words[0].Word.Should().Be("I");
        r.Words[1].StartSeconds.Should().BeGreaterThan(r.Words[0].StartSeconds);
    }

    [Fact] // boundary:ogg 同样通过;空音频被拒(假实现也不接受空输入)
    public async Task Fake_stt_accepts_ogg_and_rejects_empty_audio()
    {
        var stt = new FakeSttClient();
        (await stt.TranscribeAsync([9], "audio/ogg", NoCreds, default)).Status.Should().Be("Success");

        var act = () => stt.TranscribeAsync([], "audio/webm", NoCreds, default);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact] // 生产默认:真实 Azure 客户端仍要求用户自己的密钥;假实现不要求
    public void Only_the_real_client_requires_a_user_speech_key()
    {
        ISttClient azure = new AzureSttClient(Substitute.For<IHttpClientFactory>(),
            Substitute.For<Microsoft.Extensions.Logging.ILogger<AzureSttClient>>());
        azure.RequiresUserKey.Should().BeTrue();
        new FakeSttClient().RequiresUserKey.Should().BeFalse();
    }

    // ---------------- 假 LLM ----------------

    [Fact] // 开关:仅 Llm:Provider=Fake 启用;未配置或其它值 = 真实 provider
    public void Fake_llm_is_enabled_only_by_explicit_configuration()
    {
        static IConfiguration Cfg(string? v) => new ConfigurationBuilder()
            .AddInMemoryCollection(v is null ? [] : new Dictionary<string, string?> { ["Llm:Provider"] = v })
            .Build();

        FakeLlmClient.IsEnabled(Cfg("Fake")).Should().BeTrue();
        FakeLlmClient.IsEnabled(Cfg("fake")).Should().BeTrue();
        FakeLlmClient.IsEnabled(Cfg("Real")).Should().BeFalse();
        FakeLlmClient.IsEnabled(Cfg(null)).Should().BeFalse();
    }

    [Fact] // 假 LLM 输出被现有解析器解析为出题 DTO(类型、难度、预期要点齐全)
    public async Task Fake_llm_output_parses_into_question_drafts()
    {
        var resp = await new FakeLlmClient().CompleteAsync(new LlmRequest("generate"), default);
        var drafts = MockAiParsing.ParseQuestions(resp.Text, 5);

        drafts.Should().HaveCount(2);
        drafts[0].QuestionText.Should().StartWith("Explain how a TCP");
        drafts[0].Type.Should().Be("Technical");
        drafts[0].Difficulty.Should().Be(3);
        drafts[0].ExpectedPointsJson.Should().Be("SYN, SYN-ACK, ACK");
        drafts[1].Type.Should().Be("Behavioral");
        resp.Model.Should().Be(FakeLlmClient.ModelName);
    }

    [Fact] // 假 LLM 输出被解析为内容评分 DTO:三内容维度为固定夹具值;口述三维恒为 null(不由 LLM 评分)
    public async Task Fake_llm_scores_map_to_content_dimensions_and_leave_speaking_null()
    {
        var resp = await new FakeLlmClient().CompleteAsync(new LlmRequest("score"), default);
        var parsed = MockAiParsing.ParseScore(resp.Text);

        parsed.Should().NotBeNull();
        parsed!.Structure.Should().Be(FakeLlmClient.Structure);
        parsed.TechnicalDepth.Should().Be(FakeLlmClient.TechnicalDepth);
        parsed.Relevance.Should().Be(FakeLlmClient.Relevance);
        parsed.Pronunciation.Should().BeNull();
        parsed.Fluency.Should().BeNull();
        parsed.SentenceIntegrity.Should().BeNull();
        parsed.Issues.Should().ContainSingle(i => i.Dimension == "structure");
    }

    // ---------------- 端到端(需测试库) ----------------

    [Fact] // 主路径:webm 口述作答 → 假转写 → 规则评分 → 假 LLM 内容评分 → 发布 MockAnswerScored(voice)
    public async Task Voice_webm_answer_with_fake_providers_scores_and_publishes_mock_answer_scored()
    {
        if (!_available) return;
        var user = NewUser();
        var (sid, qid) = await CreateSessionWithQuestion(user);

        var harness = await StartHarness();
        var sender = FakeSender(harness);
        var audio = Substitute.For<IAudioStore>();
        audio.SaveAsync(default, default, default, default!, default)
            .ReturnsForAnyArgs(Task.FromResult("fake/answer.webm"));

        await using (var db = NewDb())
        {
            var voice = await new AnswerVoiceQuestionCommandHandler(db, Substitute.For<ISpeechKeyProvider>(),
                audio, new FakeSttClient(), sender).Handle(
                new AnswerVoiceQuestionCommand(sid, qid, user, [1, 2, 3, 4, 5], "audio/webm", 12.0), default);
            voice.IsSuccess.Should().BeTrue();
        }

        await using (var db = NewDb())
        {
            var ai = FakeAiGateway();
            var scored = await new ScoreQuestionWithAiCommandHandler(db, ai, sender).Handle(
                new ScoreQuestionWithAiCommand(sid, qid, user), default);
            scored.IsSuccess.Should().BeTrue();
        }

        await using (var db = NewDb())
        {
            var q = await db.Questions.AsNoTracking().SingleAsync(x => x.Id == qid);
            q.AnswerMode.Should().Be(AnswerModes.Voice);
            q.AnswerText.Should().Be(FakeSttClient.Transcript);
            q.Scores!.Pronunciation.Should().BeNull("pronunciation is never guessed for unscripted speech");
            q.Scores!.Structure.Should().Be(FakeLlmClient.Structure);
        }

        var sent = harness.Published.Select<MockAnswerScored>().Single().Context.Message;
        sent.AnswerMode.Should().Be(AnswerModes.Voice);
        sent.UserId.Should().Be(user);
        sent.Pronunciation.Should().BeNull();
        sent.Structure.Should().Be(FakeLlmClient.Structure);
        sent.TechnicalDepth.Should().Be(FakeLlmClient.TechnicalDepth);
        sent.Relevance.Should().Be(FakeLlmClient.Relevance);
    }

    [Fact] // 诚实评分:打字作答 → 口述三维恒为 null,事件中也为 null(text 模式)
    public async Task Typed_answer_with_fake_llm_keeps_speaking_dimensions_null()
    {
        if (!_available) return;
        var user = NewUser();
        var (sid, qid) = await CreateSessionWithQuestion(user);

        var harness = await StartHarness();
        var sender = FakeSender(harness);
        await using (var db = NewDb())
        {
            var answered = await new AnswerQuestionCommandHandler(db).Handle(
                new AnswerQuestionCommand(sid, qid, user, "A typed answer.", null, null, null), default);
            answered.IsSuccess.Should().BeTrue();
        }
        await using (var db = NewDb())
        {
            var scored = await new ScoreQuestionWithAiCommandHandler(db, FakeAiGateway(), sender).Handle(
                new ScoreQuestionWithAiCommand(sid, qid, user), default);
            scored.IsSuccess.Should().BeTrue();
        }

        await using (var db = NewDb())
        {
            var q = await db.Questions.AsNoTracking().SingleAsync(x => x.Id == qid);
            q.Scores!.Pronunciation.Should().BeNull();
            q.Scores!.Fluency.Should().BeNull();
            q.Scores!.SentenceIntegrity.Should().BeNull();
        }

        var sent = harness.Published.Select<MockAnswerScored>().Single().Context.Message;
        sent.AnswerMode.Should().Be(AnswerModes.Text);
        sent.Pronunciation.Should().BeNull();
        sent.Fluency.Should().BeNull();
        sent.SentenceIntegrity.Should().BeNull();
    }

    // ---------------- 测试替身与夹具 ----------------

    /// <summary>AiGateway 替身:把补全请求转交假 LLM(与网关在 Llm:Provider=Fake 时的行为一致)。</summary>
    private static IAiGatewayClient FakeAiGateway()
    {
        var ai = Substitute.For<IAiGatewayClient>();
        ai.CompleteAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(),
                Arg.Any<double?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                var r = await new FakeLlmClient().CompleteAsync(new LlmRequest(ci.ArgAt<string>(1)), default);
                return new AiCompletionResult(r.Text, r.Model, null, null, null);
            });
        return ai;
    }

    /// <summary>ISender 替身:把命令分派给真实 handler(与生产 MediatR 分派等价,但无需装配容器)。</summary>
    private ISender FakeSender(ITestHarness harness)
    {
        var sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<IRequest<Result<Guid>>>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                await using var db = NewDb();
                return await new AnswerQuestionCommandHandler(db).Handle(
                    (AnswerQuestionCommand)ci.Arg<IRequest<Result<Guid>>>(), ci.Arg<CancellationToken>());
            });
        sender.Send(Arg.Any<IRequest<Result>>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                await using var db = NewDb();
                return await new ScoreQuestionCommandHandler(db, harness.Bus).Handle(
                    (ScoreQuestionCommand)ci.Arg<IRequest<Result>>(), ci.Arg<CancellationToken>());
            });
        return sender;
    }

    private async Task<(Guid Sid, Guid Qid)> CreateSessionWithQuestion(Guid user)
    {
        Guid sid;
        await using (var db = NewDb())
        {
            var created = await new CreateSessionCommandHandler(db).Handle(
                new CreateSessionCommand(user, "S23 假提供方测试", SessionMode.FullLoop, null, null, 3, "en", Guid.NewGuid()), default);
            created.IsSuccess.Should().BeTrue();
            sid = created.Value;
        }
        Guid qid;
        await using (var db = NewDb())
        {
            var added = await new AddQuestionsCommandHandler(db).Handle(
                new AddQuestionsCommand(sid, user,
                    [new QuestionDraftIn("Explain TCP handshake", "Technical", 3, null)]), default);
            added.IsSuccess.Should().BeTrue();
            qid = added.Value.Single();
        }
        return (sid, qid);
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
