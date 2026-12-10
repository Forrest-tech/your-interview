using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using YourInterview.Services.Analytics.Application;

namespace YourInterview.Services.Analytics.Infrastructure.Services;

/// <summary>
/// 服务账号令牌(S22 重建用)。与 Analysis.Worker 的 ServiceTokenProvider 同一口径:
/// 用服务账号(ServiceAccount:Email/Password)经 Identity 正常登录拿 JWT,权限走同一套模型,可审计可撤销。
/// 未配置或登录失败返回 null —— 调用方据此中止重建,绝不降级为匿名调用。
/// </summary>
public sealed class ServiceAccountTokenProvider(IHttpClientFactory httpFactory, IConfiguration config,
    ILogger<ServiceAccountTokenProvider> logger)
{
    private string? _cachedToken;
    private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<string?> GetTokenAsync(CancellationToken ct)
    {
        if (_cachedToken is not null && DateTimeOffset.UtcNow < _expiresAt.AddSeconds(-60))
            return _cachedToken;

        await _lock.WaitAsync(ct);
        try
        {
            if (_cachedToken is not null && DateTimeOffset.UtcNow < _expiresAt.AddSeconds(-60))
                return _cachedToken;

            var email = config["ServiceAccount:Email"];
            var password = config["ServiceAccount:Password"];
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                logger.LogWarning("未配置服务账号(ServiceAccount:Email/Password),无法取 Jobs 投递历史");
                return null;
            }

            var identityUrl = (config["Services:Identity"] ?? "http://127.0.0.1:5262").TrimEnd('/');
            var http = httpFactory.CreateClient(nameof(ServiceAccountTokenProvider));
            using var resp = await http.PostAsJsonAsync($"{identityUrl}/api/auth/login",
                new { email, password }, ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogError("服务账号登录失败 HTTP {Status}", (int)resp.StatusCode);
                return null;
            }

            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct),
                cancellationToken: ct);
            var tokens = doc.RootElement.GetProperty("tokens");
            var token = tokens.GetProperty("accessToken").GetString();
            var expiresIn = tokens.TryGetProperty("expiresIn", out var e) ? e.GetInt32() : 3600;

            _cachedToken = token;
            _expiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
            return token;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException
                                       or InvalidOperationException or InvalidCastException)
        {
            logger.LogError(ex, "获取服务账号令牌失败");
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }
}

/// <summary>
/// 经 Jobs 内部端点取某用户的投递状态历史(S22 重建漏斗读模型的真源)。
/// 归属由 ownerUserId 显式给出,调用方用服务账号令牌(Service 角色 jobs.internal.read)。
/// 失败(无令牌 / 非 200 / 网络 / 解析异常)一律返回 null,重建据此中止且不写库。
/// </summary>
public sealed class HttpJobsStatusHistorySource(
    IHttpClientFactory httpFactory,
    ServiceAccountTokenProvider tokens,
    IConfiguration configuration,
    ILogger<HttpJobsStatusHistorySource> logger) : IJobsStatusHistorySource
{
    public async Task<IReadOnlyList<JobStatusHistoryRow>?> GetStatusHistoryAsync(Guid ownerUserId,
        CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(ct);
        if (token is null) return null;

        var baseUrl = (configuration["Services:Jobs"] ?? "http://127.0.0.1:5263").TrimEnd('/');
        var http = httpFactory.CreateClient(nameof(HttpJobsStatusHistorySource));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{baseUrl}/api/jobs/internal/status-history?ownerUserId={ownerUserId:D}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("Jobs 投递历史请求失败 HTTP {Status}", (int)resp.StatusCode);
                return null;
            }

            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct),
                cancellationToken: ct);
            var rows = new List<JobStatusHistoryRow>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                rows.Add(new JobStatusHistoryRow(
                    el.GetProperty("applicationId").GetGuid(),
                    el.GetProperty("status").GetString() ?? string.Empty,
                    el.GetProperty("changedAt").GetDateTimeOffset()));
            }
            return rows;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException
                                       or InvalidOperationException or FormatException)
        {
            logger.LogWarning(ex, "Jobs 投递历史读取异常,重建中止");
            return null;
        }
    }
}

/// <summary>
/// 当前各状态投递数(S22 漏斗的 current 列)。沿用调用方 JWT 转发 Jobs stats 端点 ——
/// Jobs 以调用方 Me 收口,查到的天然只是自己的数据,不引入跨用户读取。
/// </summary>
public sealed class HttpJobsStageCounts(
    IHttpClientFactory httpFactory,
    IHttpContextAccessor httpContextAccessor,
    IConfiguration configuration,
    ILogger<HttpJobsStageCounts> logger) : IJobsStageCounts
{
    public async Task<IReadOnlyDictionary<string, int>?> GetCurrentByStatusAsync(CancellationToken ct)
    {
        var auth = httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(auth)) return null;

        var baseUrl = (configuration["Services:Jobs"] ?? "http://127.0.0.1:5263").TrimEnd('/');
        var http = httpFactory.CreateClient(nameof(HttpJobsStageCounts));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/jobs/stats");
            req.Headers.Authorization = AuthenticationHeaderValue.Parse(auth);

            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("Jobs stats 请求失败 HTTP {Status},漏斗 current 置空", (int)resp.StatusCode);
                return null;
            }

            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct),
                cancellationToken: ct);
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty("byStatus", out var byStatus)
                && byStatus.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in byStatus.EnumerateObject())
                    result[prop.Name] = prop.Value.GetInt32();
            }
            return result;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException
                                       or FormatException or InvalidCastException or KeyNotFoundException)
        {
            logger.LogWarning(ex, "Jobs stats 读取异常,漏斗 current 置空");
            return null;
        }
    }
}
