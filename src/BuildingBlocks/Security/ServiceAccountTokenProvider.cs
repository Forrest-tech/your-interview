using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace YourInterview.BuildingBlocks.Security;

/// <summary>
/// 服务间调用令牌(module-review 2026-12 · S03:由 Analysis.Worker 的 ServiceTokenProvider 上移至 BuildingBlocks)。
///
/// 为什么服务不能匿名调用:写端点与内部凭据端点都要求具名权限。让服务绕过鉴权
/// (比如加个内网白名单)会削弱整个权限模型 —— 内网可达就能读写任何人的数据。
///
/// 正确做法:服务用**服务账号**正常登录 Identity 拿 token,权限模型只有一套,
/// 服务账号的权限可审计、可撤销。配置:<c>ServiceAccount:Email</c> /
/// <c>ServiceAccount:Password</c>,Identity 地址取 <c>Services:Identity</c>。
/// </summary>
public sealed class ServiceAccountTokenProvider(IHttpClientFactory httpFactory, IConfiguration config,
    ILogger<ServiceAccountTokenProvider> logger)
{
    /// <summary>服务账号令牌专用 HttpClient 名(由 <see cref="AddServiceAccountTokens"/> 注册)。</summary>
    public const string HttpClientName = "identity";

    private string? _cachedToken;
    private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<string?> GetTokenAsync(CancellationToken ct)
    {
        // 内存缓存 + 提前 60 秒续期,避免临界点刚好过期
        if (_cachedToken is not null && DateTimeOffset.UtcNow < _expiresAt.AddSeconds(-60))
            return _cachedToken;

        await _lock.WaitAsync(ct);
        try
        {
            if (_cachedToken is not null && DateTimeOffset.UtcNow < _expiresAt.AddSeconds(-60))
                return _cachedToken;

            var identityUrl = config["Services:Identity"] ?? "http://127.0.0.1:5262";
            var email = config["ServiceAccount:Email"];
            var password = config["ServiceAccount:Password"];

            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                logger.LogWarning("未配置服务账号(ServiceAccount:Email/Password),服务间调用将失败");
                return null;
            }

            var http = httpFactory.CreateClient(HttpClientName);
            using var resp = await http.PostAsJsonAsync($"{identityUrl}/api/internal/auth/service-login",
                new { email, password }, ct);

            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                logger.LogError("服务账号登录失败 {Status}:{Body}", (int)resp.StatusCode,
                    body[..Math.Min(200, body.Length)]);
                return null;
            }

            var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var token = json.GetProperty("tokens").GetProperty("accessToken").GetString();
            var expiresIn = json.GetProperty("tokens").TryGetProperty("expiresIn", out var e)
                ? e.GetInt32()
                : 3600;

            _cachedToken = token;
            _expiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
            logger.LogInformation("服务账号令牌获取成功,{Seconds}s 后过期", expiresIn);

            return token;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "获取服务令牌失败");
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>给请求带上 Bearer 头。没有令牌时返回 false,由调用方决定怎么处理。</summary>
    public async Task<bool> AuthorizeAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var token = await GetTokenAsync(ct);
        if (token is null) return false;
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return true;
    }
}

public static class ServiceAccountTokenRegistration
{
    /// <summary>注册服务账号令牌提供者与其 Identity HttpClient(幂等)。</summary>
    public static IServiceCollection AddServiceAccountTokens(this IServiceCollection services)
    {
        services.AddHttpClient(ServiceAccountTokenProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<ServiceAccountTokenProvider>();
        return services;
    }
}
