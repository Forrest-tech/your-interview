using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.Services.Assessment.Api;
using YourInterview.Services.Assessment.Infrastructure.Storage;
using YourInterview.SharedContracts.Ai;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

// ============================================================================
//  module-review 2026-12 · S03:Assessment 的语音密钥改由 AiGateway 解析。
//  · 经 IAiGatewayClient.GetCredentialAsync("speech") 取密钥;
//  · 每用户缓存 5 分钟(含"未配置"结果),过期后重新取;
//  · 网关失败不缓存,且不静默回落;
//  · 不再读取环境变量/配置里的密钥(除非 Development + Speech:AllowEnvFallback)。
//  · 旧的语音设置端点返回 410(code = moved)。
// ============================================================================
public sealed class SpeechKeyProviderTests
{
    private sealed class FakeGateway : IAiGatewayClient
    {
        public int SpeechCalls { get; private set; }
        public Func<Guid, ResolvedCredentialDto>? Respond { get; set; }
        public Exception? Fail { get; set; }

        public Task<ResolvedCredentialDto> GetCredentialAsync(string kind, Guid ownerUserId, CancellationToken ct)
        {
            kind.Should().Be("speech");
            SpeechCalls++;
            if (Fail is not null) throw Fail;
            return Task.FromResult(Respond?.Invoke(ownerUserId)
                ?? new ResolvedCredentialDto("speech", false, null, null, null, null, null, null, null, null));
        }

        public Task<AiCompletionResult> CompleteAsync(string purpose, string prompt, string? systemPrompt,
            double? temperature, int? maxTokens, CancellationToken ct) => throw new NotSupportedException();

        public Task<PrepSourceSettingsDto> GetPrepSourceSettingsAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<PrepSourceSearchDto> SearchPrepSourcesAsync(string source, string company, string? role,
            string? stage, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeEnv(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "/";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static (SpeechKeyProvider Provider, FakeGateway Gateway, FakeClock Clock) Build(
        string env = "Production", IDictionary<string, string?>? config = null)
    {
        var gateway = new FakeGateway();
        var services = new ServiceCollection();
        services.AddSingleton<IAiGatewayClient>(gateway);
        var sp = services.BuildServiceProvider();
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(config ?? new Dictionary<string, string?>())
            .Build();
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var provider = new SpeechKeyProvider(sp.GetRequiredService<IServiceScopeFactory>(), cfg,
            new FakeEnv(env), NullLogger<SpeechKeyProvider>.Instance, clock);
        return (provider, gateway, clock);
    }

    [Fact]
    public async Task ReturnsKeyResolvedFromGateway()
    {
        var (provider, gateway, _) = Build();
        var user = Guid.NewGuid();
        gateway.Respond = _ => new ResolvedCredentialDto("speech", true, "gateway-speech-key-0001", null, null, null,
            null, null, "eastus", null);

        var snap = await provider.ResolveAsync(user, default);

        snap.HasKey.Should().BeTrue();
        snap.Key.Should().Be("gateway-speech-key-0001");
        snap.Region.Should().Be("eastus");
        snap.Endpoint.Should().Be("https://eastus.stt.speech.microsoft.com");
    }

    [Fact]
    public async Task ReturnsNullKeyWhenGatewayHasNone()
    {
        var (provider, gateway, _) = Build();

        var snap = await provider.ResolveAsync(Guid.NewGuid(), default);

        snap.HasKey.Should().BeFalse();
        snap.Key.Should().BeNull();
        gateway.SpeechCalls.Should().Be(1);
    }

    [Fact]
    public async Task CachesPerUserForFiveMinutes_ThenRefetches()
    {
        var (provider, gateway, clock) = Build();
        var user = Guid.NewGuid();
        gateway.Respond = _ => new ResolvedCredentialDto("speech", true, "k-cached-0000000001", null, null, null,
            null, null, "canadacentral", null);

        await provider.ResolveAsync(user, default);
        await provider.ResolveAsync(user, default);
        gateway.SpeechCalls.Should().Be(1, "5 分钟内第二次命中缓存");

        clock.Now = clock.Now.AddMinutes(4);
        await provider.ResolveAsync(user, default);
        gateway.SpeechCalls.Should().Be(1);

        clock.Now = clock.Now.AddMinutes(2);
        await provider.ResolveAsync(user, default);
        gateway.SpeechCalls.Should().Be(2, "超过 5 分钟 TTL 后重新向网关取");
    }

    [Fact]
    public async Task NotConfigured_IsNotCached_SoSavingAKeyTakesEffectImmediately()
    {
        var (provider, gateway, _) = Build();
        var user = Guid.NewGuid();

        (await provider.ResolveAsync(user, default)).HasKey.Should().BeFalse();
        gateway.SpeechCalls.Should().Be(1);

        // 用户随后保存了密钥(时钟未前进,远未到 TTL)
        gateway.Respond = _ => new ResolvedCredentialDto("speech", true, "saved-after-miss-0000001", null, null, null,
            null, null, "eastus", null);

        var snap = await provider.ResolveAsync(user, default);

        snap.HasKey.Should().BeTrue("未配置不缓存,下一次解析必须回到网关");
        snap.Key.Should().Be("saved-after-miss-0000001");
        gateway.SpeechCalls.Should().Be(2);
    }

    [Fact]
    public async Task GatewayFailure_IsNotCached_AndPropagates()
    {
        var (provider, gateway, _) = Build();
        var user = Guid.NewGuid();
        gateway.Fail = new AiGatewayException("无法连接 AiGateway", false);

        var act = () => provider.ResolveAsync(user, default);
        await act.Should().ThrowAsync<AiGatewayException>();

        gateway.Fail = null;
        var snap = await provider.ResolveAsync(user, default);
        snap.HasKey.Should().BeFalse();
        gateway.SpeechCalls.Should().Be(2, "失败结果不缓存,网关恢复后立即生效");
    }

    [Fact]
    public async Task EmptyUserId_DoesNotCallGateway()
    {
        var (provider, gateway, _) = Build();

        var snap = await provider.ResolveAsync(Guid.Empty, default);

        snap.HasKey.Should().BeFalse();
        gateway.SpeechCalls.Should().Be(0);
    }

    [Fact]
    public async Task EnvironmentKeyIsIgnoredOutsideDevelopmentOptIn()
    {
        Environment.SetEnvironmentVariable("AZURE_SPEECH_KEY", "env-key-should-not-be-used");
        try
        {
            var (provider, gateway, _) = Build(env: "Production");

            var snap = await provider.ResolveAsync(Guid.NewGuid(), default);

            snap.HasKey.Should().BeFalse("生产环境不得回落到环境变量");
            gateway.SpeechCalls.Should().Be(1);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AZURE_SPEECH_KEY", null);
        }
    }

    [Fact]
    public async Task EnvironmentKeyUsedOnlyInDevelopmentWithOptIn()
    {
        Environment.SetEnvironmentVariable("AZURE_SPEECH_KEY", "env-dev-key-0000000001");
        try
        {
            var (provider, _, _) = Build(env: "Development", config: new Dictionary<string, string?>
            {
                ["Speech:AllowEnvFallback"] = "true",
            });

            var snap = await provider.ResolveAsync(Guid.NewGuid(), default);

            snap.Key.Should().Be("env-dev-key-0000000001");
        }
        finally
        {
            Environment.SetEnvironmentVariable("AZURE_SPEECH_KEY", null);
        }
    }

    [Fact]
    public async Task LegacySpeechEndpoints_Return410WithMovedCode()
    {
        // 这些端点不依赖任何注入服务,可直接以空依赖构造。
        var controller = new AssessmentController(null!, null!, null!, null!, null!);

        var put = controller.SaveSpeechSettings();
        var get = controller.GetSpeechSettings();
        var test = controller.TestSpeechCredential();

        foreach (var r in new[] { put, get, test })
        {
            var problem = Assert.IsType<ProblemHttpResult>(r);
            problem.StatusCode.Should().Be(410);
            problem.ProblemDetails.Extensions["code"].Should().Be("moved");
        }
    }
}
