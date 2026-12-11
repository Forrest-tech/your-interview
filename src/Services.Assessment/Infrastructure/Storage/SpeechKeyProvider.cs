using System.Collections.Concurrent;
using YourInterview.SharedContracts.Ai;

namespace YourInterview.Services.Assessment.Infrastructure.Storage;

/// <summary>
/// 语音密钥的解析入口(module-review 2026-12 · S03:密钥统一由 AiGateway 保管)。
/// </summary>
/// <remarks>
/// 解析口径:
///   · 正常路径:经 <see cref="IAiGatewayClient.GetCredentialAsync"/> 以服务账号向 AiGateway 取该用户的 speech 凭据;
///   · 每用户内存缓存 5 分钟,只缓存"已配置"的结果;"未配置"不缓存,用户保存密钥后下一次解析立即生效;
///   · 不再读 AZURE_SPEECH_KEY / appsettings 作为生产兜底。仅当 Speech:AllowEnvFallback=true
///     且运行在 Development 时,才允许回落到环境变量 AZURE_SPEECH_KEY(本机开发用)。
///
/// 为什么仍是 <c>ISpeechKeyProvider</c> 窄接口 + IServiceScopeFactory:
///   PronunciationAssessor 是单例,而 IAiGatewayClient 是 Transient 的 typed client;
///   每次调用开短命 scope 解析,避免单例长期持有。
/// </remarks>
public interface ISpeechKeyProvider
{
    Task<SpeechKeySnapshot> ResolveAsync(Guid userId, CancellationToken ct);
}

public sealed record SpeechKeySnapshot(string? Key, string Region, string? Endpoint)
{
    public bool HasKey => !string.IsNullOrWhiteSpace(Key);
}

public sealed class SpeechKeyProvider(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    IHostEnvironment env,
    ILogger<SpeechKeyProvider> logger,
    TimeProvider? clock = null) : ISpeechKeyProvider
{
    /// <summary>缓存时长:AiGateway 中的改动最迟 5 分钟生效。</summary>
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset Expires, SpeechKeySnapshot Value)> _cache = new();

    public async Task<SpeechKeySnapshot> ResolveAsync(Guid userId, CancellationToken ct)
    {
        var fallbackRegion = config["AzureSpeech:Region"];
        if (string.IsNullOrWhiteSpace(fallbackRegion)) fallbackRegion = "canadacentral";
        fallbackRegion = fallbackRegion.Trim();

        if (userId == Guid.Empty)
            return EnvFallbackOr(fallbackRegion);

        var now = _clock.GetUtcNow();
        if (_cache.TryGetValue(userId, out var hit) && hit.Expires > now)
            return hit.Value;

        SpeechKeySnapshot snapshot;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var gateway = scope.ServiceProvider.GetRequiredService<IAiGatewayClient>();
            var cred = await gateway.GetCredentialAsync("speech", userId, ct);
            snapshot = cred.HasKey
                ? new SpeechKeySnapshot(cred.ApiKey, cred.Region ?? fallbackRegion,
                    string.IsNullOrWhiteSpace(cred.Endpoint)
                        ? $"https://{cred.Region ?? fallbackRegion}.stt.speech.microsoft.com"
                        : cred.Endpoint.Trim())
                : EnvFallbackOr(fallbackRegion);
        }
        catch (AiGatewayException ex)
        {
            // 不缓存失败结果:网关恢复后下一次立即生效。
            logger.LogWarning(ex, "无法从 AiGateway 解析用户语音凭据(网关不可用或凭据读取失败)");
            throw;
        }

        // 只缓存"已配置"结果:未配置不缓存,用户补存密钥后不必等 TTL
        if (snapshot.HasKey)
            _cache[userId] = (now + CacheTtl, snapshot);
        return snapshot;
    }

    /// <summary>仅开发环境且显式允许时,才回落到环境变量 AZURE_SPEECH_KEY。</summary>
    private SpeechKeySnapshot EnvFallbackOr(string region)
    {
        var allow = string.Equals(config["Speech:AllowEnvFallback"], "true", StringComparison.OrdinalIgnoreCase);
        if (allow && env.IsDevelopment())
        {
            var envKey = Environment.GetEnvironmentVariable("AZURE_SPEECH_KEY");
            if (!string.IsNullOrWhiteSpace(envKey))
            {
                logger.LogWarning("Speech:AllowEnvFallback 已开启(Development),使用环境变量 AZURE_SPEECH_KEY");
                return new SpeechKeySnapshot(envKey, region, $"https://{region}.stt.speech.microsoft.com");
            }
        }
        return new SpeechKeySnapshot(null, region, $"https://{region}.stt.speech.microsoft.com");
    }
}
