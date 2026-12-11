using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Mvc;

namespace YourInterview.BuildingBlocks.Security;

/// <summary>管理员内容查看授权 JWT 的自定义声明(module-review 2026-12 · S09)。</summary>
public static class ContentGrantClaims
{
    /// <summary>授权 ID。存在即表示这是一张"管理员查看"令牌(只读)。</summary>
    public const string ViewGrant = "view_grant";
    /// <summary>签发授权的管理员 ID(sub 是被查看的用户)。</summary>
    public const string Act = "act";
}

/// <summary>授权中间件选项。</summary>
public sealed class ContentGrantOptions
{
    public const string SectionName = "ContentGrant";
    /// <summary>为 true 时本服务拒绝一切授权令牌(AiGateway:密钥永不可经授权查看)。</summary>
    public bool RefuseAll { get; set; }
    /// <summary>本服务名(写入审计详情)。由 UseServiceDefaults 传入。</summary>
    public string ServiceName { get; set; } = "unknown";
}

/// <summary>一次授权核验请求:本服务收到的查看请求。</summary>
public sealed record ContentGrantCheck(Guid GrantId, Guid AdminUserId, Guid TargetUserId, string Service, string Path);

/// <summary>核验结果:Active=false 表示已撤销或已过期。</summary>
public sealed record ContentGrantVerdict(bool Active);

/// <summary>向 Identity 核验授权仍有效并记录一次查看(写审计;同路径每分钟一条)。</summary>
public interface IContentGrantVerifier
{
    Task<ContentGrantVerdict> VerifyAsync(ContentGrantCheck check, CancellationToken ct);
}

/// <summary>
/// 默认实现:服务账号令牌 + 同步调用 Identity 的内部核验端点。
/// 失败即抛出(中间件据此 fail-closed 返回 503),不会在核验不可用时放行。
/// </summary>
public sealed class HttpContentGrantVerifier(
    IHttpClientFactory httpFactory,
    ServiceAccountTokenProvider tokens,
    IConfiguration config) : IContentGrantVerifier
{
    public async Task<ContentGrantVerdict> VerifyAsync(ContentGrantCheck check, CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(ct)
            ?? throw new InvalidOperationException("服务账号令牌不可用,无法核验内容查看授权");
        var identityUrl = config["Services:Identity"] ?? "http://127.0.0.1:5262";

        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"{identityUrl}/api/internal/content-grants/{check.GrantId}/verify")
        {
            Content = JsonContent.Create(new
            {
                adminUserId = check.AdminUserId,
                targetUserId = check.TargetUserId,
                service = check.Service,
                path = check.Path
            })
        };
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var http = httpFactory.CreateClient(ServiceAccountTokenProvider.HttpClientName);
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadFromJsonAsync<ContentGrantVerdict>(cancellationToken: ct);
        return body ?? throw new InvalidOperationException("Identity 返回了空的授权核验结果");
    }
}

/// <summary>
/// 授权令牌中间件(S09)。仅对带 <c>view_grant</c> 声明的请求生效:
/// - 只允许 GET / HEAD,其它方法 403 <c>admin.grantReadOnly</c>;
/// - 本服务若声明 RefuseAll(AiGateway),一律 403 <c>admin.grantNotAllowed</c>;
/// - 向 Identity 核验未撤销未过期并记审计;已撤销/过期 401 <c>admin.grantRevoked</c>;核验不可用 503 <c>admin.grantUnavailable</c>。
/// 普通用户令牌不受影响。必须放在 UseAuthentication 之后。
/// </summary>
public sealed class ContentGrantMiddleware(RequestDelegate next, IOptions<ContentGrantOptions> options,
    ILogger<ContentGrantMiddleware> logger)
{
    private readonly ContentGrantOptions _o = options.Value;

    public async Task InvokeAsync(HttpContext ctx, IContentGrantVerifier verifier)
    {
        var grantRaw = ctx.User.FindFirstValue(ContentGrantClaims.ViewGrant);
        if (grantRaw is null)
        {
            await next(ctx);
            return;
        }

        if (!Guid.TryParse(grantRaw, out var grantId)
            || !Guid.TryParse(ctx.User.FindFirstValue(ContentGrantClaims.Act), out var adminId)
            || !Guid.TryParse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ctx.User.FindFirstValue("sub"), out var targetId))
        {
            await WriteProblem(ctx, StatusCodes.Status401Unauthorized, "admin.grantRevoked", "授权令牌格式无效");
            return;
        }

        if (_o.RefuseAll)
        {
            await WriteProblem(ctx, StatusCodes.Status403Forbidden, "admin.grantNotAllowed",
                "此服务不接受管理员内容查看授权");
            return;
        }

        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method))
        {
            await WriteProblem(ctx, StatusCodes.Status403Forbidden, "admin.grantReadOnly",
                "管理员内容查看为只读,不允许修改数据");
            return;
        }

        ContentGrantVerdict verdict;
        try
        {
            verdict = await verifier.VerifyAsync(
                new ContentGrantCheck(grantId, adminId, targetId, _o.ServiceName, ctx.Request.Path.Value ?? string.Empty),
                ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "内容查看授权核验失败(fail-closed),grant {GrantId}", grantId);
            await WriteProblem(ctx, StatusCodes.Status503ServiceUnavailable, "admin.grantUnavailable",
                "内容查看授权暂时无法核验,请稍后重试");
            return;
        }

        if (!verdict.Active)
        {
            await WriteProblem(ctx, StatusCodes.Status401Unauthorized, "admin.grantRevoked",
                "内容查看授权已撤销或已过期");
            return;
        }

        await next(ctx);
    }

    private static Task WriteProblem(HttpContext ctx, int status, string code, string detail)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = status,
            Title = code,
            Detail = detail,
            Extensions = { ["code"] = code, ["traceId"] = ctx.TraceIdentifier }
        });
    }
}

public static class ContentGrantExtensions
{
    /// <summary>注册授权核验(默认走 HTTP 到 Identity;Identity 自身在其后注册本地实现覆盖)。</summary>
    public static IServiceCollection AddContentGrantGuard(this IServiceCollection services,
        IConfiguration configuration, string serviceName)
    {
        services.Configure<ContentGrantOptions>(configuration.GetSection(ContentGrantOptions.SectionName));
        services.PostConfigure<ContentGrantOptions>(o => o.ServiceName = serviceName);
        services.AddServiceAccountTokens();
        services.TryAddScoped<IContentGrantVerifier, HttpContentGrantVerifier>();
        return services;
    }
}
