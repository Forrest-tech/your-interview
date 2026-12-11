using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace YourInterview.BuildingBlocks.ServiceClients;

// ============================================================================
//  S24:服务间只读客户端(以调用方 JWT 转发)。
//
//  为什么转发用户 JWT 而不用服务账号:各下游端点都以 Me(调用方)收口归属 ——
//  用用户自己的令牌调用,天然只能读到自己的数据,不引入跨用户读取面。
//  失败(无令牌 / 非 2xx / 网络 / 解析)一律返回 null,由调用方降级为"不可用"来源,
//  绝不让下游故障挡住出题主流程。
// ============================================================================

public abstract class UserBearerServiceClient(IHttpClientFactory httpFactory, IHttpContextAccessor accessor,
    IConfiguration config, string configKey, string defaultBaseUrl, ILogger logger)
{
    public const string HttpClientName = "UserBearerServiceClient";

    protected async Task<JsonDocument?> GetJsonAsync(string pathAndQuery, CancellationToken ct)
    {
        var auth = accessor.HttpContext?.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(auth)) return null;

        var baseUrl = (config[configKey] ?? defaultBaseUrl).TrimEnd('/');
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + pathAndQuery);
            req.Headers.Authorization = AuthenticationHeaderValue.Parse(auth);
            var http = httpFactory.CreateClient(HttpClientName);
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("服务间读取失败 {Path} HTTP {Status}", pathAndQuery, (int)resp.StatusCode);
                return null;
            }
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "服务间读取异常 {Path}", pathAndQuery);
            return null;
        }
    }
}

/// <summary>Jobs:投递上下文(公司/JD/简历/外链)。</summary>
public sealed class JobsClient(IHttpClientFactory httpFactory, IHttpContextAccessor accessor,
    IConfiguration config, ILogger<JobsClient> logger)
    : UserBearerServiceClient(httpFactory, accessor, config, "Services:Jobs", "http://127.0.0.1:5263", logger)
{
    public Task<JsonDocument?> GetInterviewContextAsync(Guid applicationId, bool includeLinks, CancellationToken ct)
        => GetJsonAsync($"/api/jobs/applications/{applicationId:D}/interview-context?links={includeLinks.ToString().ToLowerInvariant()}", ct);
}

/// <summary>Interviews:某投递及同公司的历史面试题。</summary>
public sealed class InterviewsClient(IHttpClientFactory httpFactory, IHttpContextAccessor accessor,
    IConfiguration config, ILogger<InterviewsClient> logger)
    : UserBearerServiceClient(httpFactory, accessor, config, "Services:Interviews", "http://127.0.0.1:5264", logger)
{
    public Task<JsonDocument?> GetApplicationQuestionsAsync(Guid applicationId, CancellationToken ct)
        => GetJsonAsync($"/api/interviews/by-application/{applicationId:D}/questions", ct);
}

/// <summary>Analytics:能力雷达(按来源)。</summary>
public sealed class AnalyticsClient(IHttpClientFactory httpFactory, IHttpContextAccessor accessor,
    IConfiguration config, ILogger<AnalyticsClient> logger)
    : UserBearerServiceClient(httpFactory, accessor, config, "Services:Analytics", "http://127.0.0.1:5267", logger)
{
    public Task<JsonDocument?> GetRadarAsync(CancellationToken ct)
        => GetJsonAsync("/api/analytics/radar", ct);
}

/// <summary>Knowledge:未来 N 天待复习的知识卡。</summary>
public sealed class KnowledgeClient(IHttpClientFactory httpFactory, IHttpContextAccessor accessor,
    IConfiguration config, ILogger<KnowledgeClient> logger)
    : UserBearerServiceClient(httpFactory, accessor, config, "Services:Knowledge", "http://127.0.0.1:5265", logger)
{
    public Task<JsonDocument?> GetDueAsync(int days, CancellationToken ct)
        => GetJsonAsync($"/api/knowledge/due?days={days}", ct);
}

public static class UserBearerServiceClientsRegistration
{
    /// <summary>注册上述四个只读客户端及其 HttpClient(超时 20 秒)。</summary>
    public static IServiceCollection AddUserBearerServiceClients(this IServiceCollection services)
    {
        services.AddHttpClient(UserBearerServiceClient.HttpClientName, h => h.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<JobsClient>();
        services.AddScoped<InterviewsClient>();
        services.AddScoped<AnalyticsClient>();
        services.AddScoped<KnowledgeClient>();
        return services;
    }
}
