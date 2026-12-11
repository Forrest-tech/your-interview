using System.Net;
using System.Net.Http.Headers;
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
/// S04:Worker 使用录音所属用户自己的 Speech 密钥(module-review 2026-12)。
/// 覆盖:密钥按调用传入(不用全局)、解析缓存 5 分钟且不缓存"未配置"、
/// 音频分析无密钥 → speech.notConfigured 且不跑管线、纯文本分析不受影响。
/// </summary>
public sealed class SpeechCredentialTests
{
    private const string AliceKey = "alice-speech-key-0001";
    private const string BobKey = "bob-speech-key-0002";

    // ---------------- 测试替身 ----------------

    /// <summary>记录每个请求(URL、头、正文),按路由返回固定响应。</summary>
    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            return respond(request);
        }
    }

    private sealed class FakeHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeAiGateway : IAiGatewayClient
    {
        public int CredentialCalls { get; private set; }
        public ResolvedCredentialDto? Speech { get; set; }

        public Task<ResolvedCredentialDto> GetCredentialAsync(string kind, Guid ownerUserId, CancellationToken ct)
        {
            CredentialCalls++;
            return Task.FromResult(Speech ?? new ResolvedCredentialDto(kind, false, null, null, null, null, null, null, null, null));
        }

        public Task<AiCompletionResult> CompleteAsync(string purpose, string prompt, string? systemPrompt,
            double? temperature, int? maxTokens, CancellationToken ct) => throw new NotSupportedException();

        public Task<PrepSourceSettingsDto> GetPrepSourceSettingsAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<PrepSourceSearchDto> SearchPrepSourcesAsync(string source, string company, string? role,
            string? stage, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>计数的管线阶段:用来证明"管线是否真的跑了"。</summary>
    private sealed class SpyStage(string name) : IPipelineStage
    {
        public string Name { get; } = name;
        public int Runs { get; private set; }
        public bool CanRun(PipelineContext context, PipelineState state) => true;

        public Task<PipelineState> ExecuteAsync(PipelineContext context, PipelineState state, CancellationToken ct)
        {
            Runs++;
            return Task.FromResult(state);
        }
    }

    private static SpeechCredential Cred(string key, string region = "eastus") =>
        new(key, region, $"https://{region}.api.cognitive.microsoft.com");

    private static ResolvedCredentialDto Configured(string key) =>
        new("speech", true, key, null, null, null, null, null, "eastus", null);

    private static IConfiguration Config(string workDir) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ServiceAccount:Email"] = "service.analysis@test.local",
            ["ServiceAccount:Password"] = "test-password",
            ["Services:Identity"] = "http://identity.test",
            ["Services:Interviews"] = "http://interviews.test",
            ["Storage:WorkDirectory"] = workDir,
        })
        .Build();

    /// <summary>身份登录返回令牌;其余(Interviews 回调)一律 204。</summary>
    private static HttpResponseMessage Respond(HttpRequestMessage req)
    {
        if (req.RequestUri!.AbsolutePath == "/api/internal/auth/service-login")
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"tokens\":{\"accessToken\":\"svc-token\",\"expiresIn\":3600}}",
                    System.Text.Encoding.UTF8, "application/json"),
            };
        }
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "s04-speech-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string WriteFakeWav(string dir)
    {
        var path = Path.Combine(dir, "candidate.wav");
        File.WriteAllBytes(path, new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0 });
        return path;
    }

    private static (InterviewAnalysisRequestedConsumer Consumer, RecordingHandler Http, FakeAiGateway Gateway,
        SpyStage Spy, SpeechCredentialResolver Resolver, ManualClock Clock) BuildConsumer(string workDir)
    {
        var gateway = new FakeAiGateway();
        var services = new ServiceCollection();
        services.AddSingleton<IAiGatewayClient>(gateway);
        var scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

        var clock = new ManualClock(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
        var config = Config(workDir);
        var resolver = new SpeechCredentialResolver(scopes, config,
            NullLogger<SpeechCredentialResolver>.Instance, clock);

        var http = new RecordingHandler(Respond);
        var factory = new FakeHttpFactory(http);
        var tokens = new ServiceAccountTokenProvider(factory, config,
            NullLogger<ServiceAccountTokenProvider>.Instance);

        var spy = new SpyStage("Measure");
        var pipeline = new AnalysisPipeline([spy], NullLogger<AnalysisPipeline>.Instance);

        var consumer = new InterviewAnalysisRequestedConsumer(pipeline, factory, tokens, resolver, config,
            NullLogger<InterviewAnalysisRequestedConsumer>.Instance);
        return (consumer, http, gateway, spy, resolver, clock);
    }

    // ---------------- 1. 密钥按调用传入 ----------------

    [Fact]
    public async Task Transcribe_SendsTheRequestingUsersOwnKey_NotAnyGlobalKey()
    {
        var dir = NewTempDir();
        var wav = WriteFakeWav(dir);
        var http = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"RecognitionStatus\":\"Success\",\"DisplayText\":\"hello\",\"Duration\":\"PT1S\"}",
                System.Text.Encoding.UTF8, "application/json"),
        });
        var client = new AzureSpeechClient(new FakeHttpFactory(http), NullLogger<AzureSpeechClient>.Instance);

        await client.TranscribeAsync(wav, Cred(AliceKey), 0, 0, "en-US", CancellationToken.None);
        await client.TranscribeAsync(wav, Cred(BobKey, "canadacentral"), 1, 45, "en-US", CancellationToken.None);

        http.Calls.Should().HaveCount(2);
        http.Calls[0].Request.Headers.GetValues("Ocp-Apim-Subscription-Key").Should().ContainSingle(AliceKey);
        http.Calls[0].Request.RequestUri!.Host.Should().Be("eastus.api.cognitive.microsoft.com");
        http.Calls[1].Request.Headers.GetValues("Ocp-Apim-Subscription-Key").Should().ContainSingle(BobKey);
        http.Calls[1].Request.RequestUri!.Host.Should().Be("canadacentral.api.cognitive.microsoft.com");
    }

    [Fact]
    public void SpeechCredential_ToString_DoesNotLeakTheKey()
    {
        Cred(AliceKey).ToString().Should().NotContain(AliceKey);
    }

    // ---------------- 2. 解析与缓存 ----------------

    [Fact]
    public async Task Resolver_CachesConfiguredKeyForFiveMinutes()
    {
        var (_, _, gateway, _, resolver, clock) = BuildConsumer(NewTempDir());
        gateway.Speech = Configured(AliceKey);

        var userId = Guid.NewGuid();
        var first = await resolver.ResolveAsync(userId, CancellationToken.None);
        var again = await resolver.ResolveAsync(userId, CancellationToken.None);

        first!.Key.Should().Be(AliceKey);
        again!.Key.Should().Be(AliceKey);
        gateway.CredentialCalls.Should().Be(1, "同一用户第二次命中缓存,不再请求 AiGateway");

        clock.Now = clock.Now.AddMinutes(4);
        await resolver.ResolveAsync(userId, CancellationToken.None);
        gateway.CredentialCalls.Should().Be(1, "4 分钟内仍在缓存期内");

        clock.Now = clock.Now.AddMinutes(2);
        await resolver.ResolveAsync(userId, CancellationToken.None);
        gateway.CredentialCalls.Should().Be(2, "超过 5 分钟后过期,需重新向 AiGateway 解析");
    }

    [Fact]
    public async Task Resolver_NoKey_ReturnsNull_AndIsNotCached()
    {
        var (_, _, gateway, _, resolver, _) = BuildConsumer(NewTempDir());
        var userId = Guid.NewGuid();

        (await resolver.ResolveAsync(userId, CancellationToken.None)).Should().BeNull();

        // 用户随后保存了密钥,下一次立即生效(未配置结果不缓存)
        gateway.Speech = Configured(AliceKey);
        var cred = await resolver.ResolveAsync(userId, CancellationToken.None);
        cred!.Key.Should().Be(AliceKey);
        gateway.CredentialCalls.Should().Be(2);
    }

    // ---------------- 3. 消费者:无密钥的音频分析 ----------------

    [Fact]
    public async Task AudioAnalysis_WithoutSpeechKey_ReportsSpeechNotConfigured_AndSkipsPipeline()
    {
        var dir = NewTempDir();
        var wav = WriteFakeWav(dir);
        var (consumer, http, gateway, spy, _, _) = BuildConsumer(dir);
        var entryId = Guid.NewGuid();
        var m = new InterviewAnalysisRequested(entryId, Guid.NewGuid(), Guid.NewGuid(), wav, null);

        await consumer.HandleAsync(m, CancellationToken.None);

        spy.Runs.Should().Be(0, "没有密钥时管线不得运行");
        gateway.CredentialCalls.Should().Be(1);
        var failure = http.Calls.Single(c => c.Request.RequestUri!.AbsolutePath.EndsWith("/failure"));
        failure.Request.RequestUri!.AbsolutePath.Should().Be($"/api/interviews/{entryId}/failure");
        failure.Body.Should().Contain("\"reason\":\"speech.notConfigured\"");
    }

    [Fact]
    public async Task AudioAnalysis_WithSpeechKey_RunsPipelineWithThatUsersCredential()
    {
        var dir = NewTempDir();
        var wav = WriteFakeWav(dir);
        var (consumer, http, gateway, spy, _, _) = BuildConsumer(dir);
        gateway.Speech = Configured(AliceKey);
        var m = new InterviewAnalysisRequested(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), wav, null);

        await consumer.HandleAsync(m, CancellationToken.None);

        spy.Runs.Should().Be(1, "有密钥时音频管线照常运行");
        http.Calls.Should().NotContain(c => c.Body.Contains("speech.notConfigured"));
    }

    // ---------------- 4. 纯文本分析不受影响 ----------------

    [Fact]
    public async Task TextOnlyAnalysis_WithoutSpeechKey_StillRunsPipeline_AndNeverAsksForKey()
    {
        var dir = NewTempDir();
        var (consumer, http, gateway, spy, _, _) = BuildConsumer(dir);
        var m = new InterviewAnalysisRequested(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            StoragePath: Path.Combine(dir, "does-not-exist.m4a"),
            TranscriptText: "I built a small event pipeline with retries and idempotent consumers.");

        await consumer.HandleAsync(m, CancellationToken.None);

        spy.Runs.Should().Be(1, "文本模式不需要 Speech 密钥");
        gateway.CredentialCalls.Should().Be(0, "文本模式不得解析 Speech 凭据");
        http.Calls.Should().NotContain(c => c.Body.Contains("speech.notConfigured"));
    }
}
