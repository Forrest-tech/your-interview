using System.Collections.Concurrent;
using YourInterview.SharedContracts.Ai;

namespace YourInterview.Analysis.Worker.Analysis;

/// <summary>
/// 录音所属用户的 Azure Speech 凭据(仅内存持有,不落盘、不进日志)。
/// <see cref="ToString"/> 被覆盖以免密钥经由日志或调试输出泄漏。
/// </summary>
public sealed record SpeechCredential(string Key, string Region, string Endpoint)
{
    public override string ToString() => $"SpeechCredential(Region={Region}, Key=***)";
}

/// <summary>
/// 按用户解析 Speech 凭据(module-review 2026-12 · S04)。
///
/// 来源只有一个:AiGateway 的内部凭据端点(S03),以服务账号身份调用 <c>GetCredentialAsync("speech", userId)</c>。
/// Worker 不再读取全局 AzureSpeech:Key 或 AZURE_SPEECH_KEY。
///
/// 缓存:每用户 5 分钟,只缓存"已配置"的结果。
/// "未配置"不缓存,所以用户保存密钥后下一次分析立即生效。
/// 网关失败抛出 <see cref="AiGatewayException"/>,同样不缓存。
/// 每次解析开短命 scope(IAiGatewayClient 是 typed client),避免单例长期持有。
/// </summary>
public sealed class SpeechCredentialResolver(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    ILogger<SpeechCredentialResolver> logger,
    TimeProvider? clock = null)
{
    /// <summary>缓存时长:AiGateway 中的改动最迟 5 分钟生效。</summary>
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset Expires, SpeechCredential Value)> _cache = new();

    /// <summary>返回用户的凭据;该用户未配置语音密钥时返回 null。</summary>
    public async Task<SpeechCredential?> ResolveAsync(Guid userId, CancellationToken ct)
    {
        if (userId == Guid.Empty) return null;

        var now = _clock.GetUtcNow();
        if (_cache.TryGetValue(userId, out var hit) && hit.Expires > now)
            return hit.Value;

        ResolvedCredentialDto cred;
        using (var scope = scopeFactory.CreateScope())
        {
            var gateway = scope.ServiceProvider.GetRequiredService<IAiGatewayClient>();
            try
            {
                cred = await gateway.GetCredentialAsync("speech", userId, ct);
            }
            catch (AiGatewayException ex)
            {
                logger.LogWarning(ex, "无法从 AiGateway 解析用户语音凭据(网关不可用或凭据读取失败)");
                throw;
            }
        }

        if (!cred.HasKey || string.IsNullOrWhiteSpace(cred.ApiKey))
            return null; // 不缓存:用户随时可能补上密钥

        var fallbackRegion = config["AzureSpeech:Region"];
        if (string.IsNullOrWhiteSpace(fallbackRegion)) fallbackRegion = "canadacentral";
        var region = string.IsNullOrWhiteSpace(cred.Region) ? fallbackRegion.Trim() : cred.Region.Trim();
        var endpoint = string.IsNullOrWhiteSpace(cred.Endpoint)
            ? $"https://{region}.api.cognitive.microsoft.com"
            : cred.Endpoint.Trim().TrimEnd('/');

        var resolved = new SpeechCredential(cred.ApiKey!, region, endpoint);
        _cache[userId] = (now + CacheTtl, resolved);
        return resolved;
    }
}
