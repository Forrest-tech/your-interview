using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.Analysis.Worker.Analysis;
using YourInterview.Analysis.Worker.Consumers;
using YourInterview.BuildingBlocks.Security;
using YourInterview.SharedContracts.Ai;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Analysis.Worker.Tests;

/// <summary>
/// S21 模拟模式(module-review 2026-12):Speech:Provider=Fake 时 Worker 用假识别端到端跑通录音分析;
/// 默认(未配置)仍走 Azure 且仍要求用户自己的密钥。
/// 注意:回写 payload 是 Interviews 服务发布 InterviewAnalysisCompleted 的输入,
/// 这里验证的是 Worker 发给 Interviews 的分析结果,事件本身由 Interviews 发布。
/// </summary>
public sealed class FakeSpeechProviderTests
{
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            if (request.RequestUri!.AbsolutePath == "/api/internal/auth/service-login")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"tokens\":{\"accessToken\":\"svc-token\",\"expiresIn\":3600}}",
                        System.Text.Encoding.UTF8, "application/json"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }

    private sealed class FakeHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>计数的网关替身:用来证明假模式不解析用户密钥、默认模式会解析。</summary>
    private sealed class CountingGateway : IAiGatewayClient
    {
        public int CredentialCalls { get; private set; }

        public Task<ResolvedCredentialDto> GetCredentialAsync(string kind, Guid ownerUserId, CancellationToken ct)
        {
            CredentialCalls++;
            return Task.FromResult(new ResolvedCredentialDto(kind, false, null, null, null, null, null, null, null, null));
        }

        public Task<AiCompletionResult> CompleteAsync(string purpose, string prompt, string? systemPrompt,
            double? temperature, int? maxTokens, CancellationToken ct) => throw new NotSupportedException();

        public Task<PrepSourceSettingsDto> GetPrepSourceSettingsAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<PrepSourceSearchDto> SearchPrepSourcesAsync(string source, string company, string? role,
            string? stage, CancellationToken ct) => throw new NotSupportedException();
    }

    private static IConfiguration Config(string workDir, string? speechProvider) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ServiceAccount:Email"] = "service.analysis@test.local",
            ["ServiceAccount:Password"] = "test-password",
            ["Services:Identity"] = "http://identity.test",
            ["Services:Interviews"] = "http://interviews.test",
            ["Storage:WorkDirectory"] = workDir,
            ["Speech:Provider"] = speechProvider,
        })
        .Build();

    /// <summary>写一个标准 WAV(16kHz / 单声道 / 16bit),时长 seconds 秒的静音。Prepare 阶段会直接放行,无需 ffmpeg。</summary>
    private static string WriteStandardWav(string dir, double seconds)
    {
        const int sampleRate = 16000, channels = 1, bits = 16;
        var dataBytes = (int)(sampleRate * channels * (bits / 8) * seconds);
        var path = Path.Combine(dir, "candidate.wav");
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * bits / 8);
        w.Write((short)(channels * bits / 8));
        w.Write((short)bits);
        w.Write("data"u8.ToArray());
        w.Write(dataBytes);
        w.Write(new byte[dataBytes]);
        return path;
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "s21-fake-speech-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static (InterviewAnalysisRequestedConsumer Consumer, RecordingHandler Http, CountingGateway Gateway)
        BuildConsumer(IConfiguration config, ISpeechRecognizer speech)
    {
        var gateway = new CountingGateway();
        var services = new ServiceCollection();
        services.AddSingleton<IAiGatewayClient>(gateway);
        var scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var resolver = new SpeechCredentialResolver(scopes, config, NullLogger<SpeechCredentialResolver>.Instance);

        var http = new RecordingHandler();
        var factory = new FakeHttpFactory(http);
        var tokens = new ServiceAccountTokenProvider(factory, config,
            NullLogger<ServiceAccountTokenProvider>.Instance);

        // 真实管线阶段(只替换语音识别),与 Program.cs 的阶段顺序一致。
        var stages = new IPipelineStage[]
        {
            new AudioPrepareStage(NullLogger<AudioPrepareStage>.Instance),
            new TranscribeStage(speech, config, NullLogger<TranscribeStage>.Instance),
            new SpeakerLabelStage(NullLogger<SpeakerLabelStage>.Instance),
            new MeasureStage(speech, NullLogger<MeasureStage>.Instance),
            new DiagnoseStage(NullLogger<DiagnoseStage>.Instance),
        };
        var pipeline = new AnalysisPipeline(stages, NullLogger<AnalysisPipeline>.Instance);

        var consumer = new InterviewAnalysisRequestedConsumer(pipeline, factory, tokens, resolver, config,
            NullLogger<InterviewAnalysisRequestedConsumer>.Instance);
        return (consumer, http, gateway);
    }

    // ---------------- 1. 假识别的形状与诚实边界 ----------------

    [Fact]
    public async Task FakeRecognizer_ReturnsFixedTranscript_AndFixedWordTimings()
    {
        var dir = NewTempDir();
        var wav = WriteStandardWav(dir, 3);
        var fake = new FakeSpeechRecognizer();

        var segs = await fake.TranscribeAsync(wav, FakeSpeechRecognizer.LocalCredential, 0, 10, "en-US", CancellationToken.None);
        var words = await fake.AssessPronunciationAsync(wav, FakeSpeechRecognizer.LocalCredential,
            "ignored reference", "en-US", CancellationToken.None);

        segs.Should().ContainSingle();
        segs[0].Text.Should().Be(FakeSpeechRecognizer.Transcript);
        segs[0].StartSeconds.Should().Be(10);
        segs[0].Speaker.Should().Be("UNKNOWN");

        words.Should().HaveCount(FakeSpeechRecognizer.Transcript.Split(' ').Length);
        words[0].Word.Should().Be("I");
        words[0].StartSeconds.Should().Be(0);
        words[1].StartSeconds.Should().BeApproximately(FakeSpeechRecognizer.WordStepSeconds, 1e-9);
        words.Should().OnlyContain(w => w.AccuracyScore == FakeSpeechRecognizer.FixedAccuracyScore);
        words.Should().OnlyContain(w => w.FluencyScore == null, "与真实 F0 层一致:不编造流利度");
    }

    [Fact]
    public async Task FakeRecognizer_RejectsMissingAudio()
    {
        var fake = new FakeSpeechRecognizer();
        var act = () => fake.TranscribeAsync(Path.Combine(NewTempDir(), "nope.wav"),
            FakeSpeechRecognizer.LocalCredential, 0, 0, "en-US", CancellationToken.None);
        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    // ---------------- 2. 开关:默认 Azure,Fake 需显式配置 ----------------

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Azure", false)]
    [InlineData("Fake", true)]
    [InlineData("fake", true)]
    public void SpeechProvider_OnlyExplicitFakeSelectsFake(string? value, bool expected)
    {
        SpeechProviderSelection.IsFake(Config(NewTempDir(), value)).Should().Be(expected);
    }

    // ---------------- 3. 端到端:假模式下整条管线跑通并回写 ----------------

    [Fact]
    public async Task FakeProvider_RunsRecordingEndToEnd_WithoutUserKeyOrAzure_AndWritesExpectedAnalysis()
    {
        var dir = NewTempDir();
        var wav = WriteStandardWav(dir, 3);
        var config = Config(dir, "Fake");
        var (consumer, http, gateway) = BuildConsumer(config, new FakeSpeechRecognizer());
        var entryId = Guid.NewGuid();
        var m = new InterviewAnalysisRequested(entryId, Guid.NewGuid(), Guid.NewGuid(), wav, null);

        await consumer.HandleAsync(m, CancellationToken.None);

        // 不解析用户密钥、不访问 Azure、不上报失败
        gateway.CredentialCalls.Should().Be(0);
        http.Calls.Should().NotContain(c => c.Request.RequestUri!.Host.Contains("cognitive"));
        http.Calls.Should().NotContain(c => c.Request.RequestUri!.AbsolutePath.EndsWith("/failure"));

        // 回写分析结果(Interviews 据此发布 InterviewAnalysisCompleted)
        var write = http.Calls.Single(c => c.Request.RequestUri!.AbsolutePath == $"/api/interviews/{entryId}/analysis");
        using var doc = JsonDocument.Parse(write.Body);
        var root = doc.RootElement;

        root.GetProperty("overall").ValueKind.Should().Be(JsonValueKind.Number);
        root.GetProperty("candidateTranscript").GetString().Should().Be(FakeSpeechRecognizer.Transcript);
        var metrics = root.GetProperty("speechMetrics");
        metrics.GetProperty("wordCount").GetInt32().Should().BeGreaterThan(0);
        metrics.GetProperty("durationSeconds").GetDouble().Should().BeApproximately(3.0, 0.01);
    }

    [Fact]
    public async Task DefaultProvider_StillRequiresUsersOwnKey_AndNeverUsesFake()
    {
        var dir = NewTempDir();
        var wav = WriteStandardWav(dir, 3);
        var config = Config(dir, speechProvider: null);
        var (consumer, http, gateway) = BuildConsumer(config, new FakeSpeechRecognizer());
        var m = new InterviewAnalysisRequested(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), wav, null);

        await consumer.HandleAsync(m, CancellationToken.None);

        gateway.CredentialCalls.Should().Be(1, "默认模式仍按用户解析密钥");
        var failure = http.Calls.Single(c => c.Request.RequestUri!.AbsolutePath.EndsWith("/failure"));
        failure.Body.Should().Contain("\"reason\":\"speech.notConfigured\"");
    }
}
