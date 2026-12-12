using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Serilog;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Gateway.Middleware;
using YourInterview.SharedContracts.Security;

var builder = WebApplication.CreateBuilder(args);

// ★ 2026-09-26(Forrest 413 修复):网关是所有请求的第一跳,它自己的
//   Kestrel 默认 30MB 上限会在音频上传/评分时代理转发前就掐断请求(413)。
//   与 Assessment 服务对齐放宽到 64MB;YARP 本身不做二次限制。
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64 * 1024 * 1024);

// ---------- 日志 ----------
builder.Host.UseSerilog((ctx, cfg) => cfg
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3}] [gateway] {Message:lj}{NewLine}{Exception}"));

// =====================================================================================
//  YARP 反向代理 —— 全平台的唯一入口
//
//  路由表来自 appsettings.json 的 ReverseProxy 节点(配置驱动)。
//  选配置驱动而不是代码里硬编码:改路由/加服务不需要重新编译部署,
//  这对"微服务数量还会继续增长"的项目是刚需。
// =====================================================================================
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

// ---------- 网关鉴权(S01):真正验签 ----------
// 与下游同一份校验参数(SharedContracts.JwtValidation,ARC-09 唯一定义)。
// 下游仍会自己验签 —— 网关是第一道边界,不是唯一边界(纵深防御)。
// 缺签名密钥在这里就抛异常 → 启动即失败(不等第一个请求才 500)。
var legacyParams = JwtValidation.Build(builder.Configuration);
var logto = builder.Configuration.GetSection(LogtoOptions.SectionName).Get<LogtoOptions>() ?? new LogtoOptions();
if (logto.Enabled)
{
    // 配了 Logto 时与下游同一套双轨路由:选择器按未验证 iss 路由,选中 scheme 再完整验签。
    // 网关只负责验签放行;映射表门(审批/停用)是下游的职责,不在网关做。
    builder.Services
        .AddAuthentication(LogtoSchemeSelector.PolicyScheme)
        .AddPolicyScheme(LogtoSchemeSelector.PolicyScheme, "LogtoOrLegacy", o =>
            o.ForwardDefaultSelector = ctx => LogtoSchemeSelector.SelectScheme(ctx, logto))
        .AddJwtBearer(LogtoSchemeSelector.LogtoScheme, o =>
        {
            o.MetadataAddress = LogtoIssuerNormalizer.Normalize(logto.Issuer) + "/.well-known/openid-configuration";
            o.RequireHttpsMetadata = logto.Issuer.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            o.TokenValidationParameters = LogtoTokenValidation.Build(logto);
        })
        .AddJwtBearer(LogtoSchemeSelector.LegacyScheme, o => o.TokenValidationParameters = legacyParams);
}
else
{
    builder.Services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(o => o.TokenValidationParameters = legacyParams);
}

// YARP 路由通过 AuthorizationPolicy 引用这两个名字:
//   "authenticated" → 必须有效 token;"anonymous" 为 YARP 内置的匿名放行(路由 appsettings 中显式声明)。
builder.Services.AddAuthorization(o =>
    o.AddPolicy("authenticated", p => p.RequireAuthenticatedUser()));

// ---------- 健康检查:网关盯着**已启用**的下游 ----------
//
// 为什么不是"盯着所有下游"(2026-09-15 踩坑):
//   本地调试时只起部分服务(例如只起 identity + assessment),
//   但 Clusters 里还留着 jobs/interviews/knowledge/analytics —— 它们没在跑,
//   探活必然失败 ⇒ 整体 Unhealthy ⇒ /health/live 恒返 503。
//   后果很隐蔽:网关自己其实完全健康,调用链也没问题,但任何依赖
//   /health/live 的东西(启动脚本、编排健康检查)都会误判它"没起来"。
//
// 解法:配置项 ReverseProxy:HealthChecks:EnabledClusters 显式列出要探的集群。
//   不配 = 保持旧行为(全探),所以全容器化场景不受影响;
//   混合调试时在 compose/.env 里填 identity,assessment 即可。
var health = builder.Services.AddHealthChecks();
var allClusters = builder.Configuration
    .GetSection("ReverseProxy:Clusters")
    .GetChildren()
    .ToList();

// 两种写法都支持,推荐逗号分隔(一个键、零索引歧义):
//   ReverseProxy:HealthChecks:EnabledClusters = "identity,assessment"
// 也兼容 JSON 数组写法 [ "identity", "assessment" ]。
var enabledClustersRaw = builder.Configuration["ReverseProxy:HealthChecks:EnabledClusters"];
var enabledClusters = string.IsNullOrWhiteSpace(enabledClustersRaw)
    ? builder.Configuration
        .GetSection("ReverseProxy:HealthChecks:EnabledClusters")
        .Get<string[]>()
    : enabledClustersRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
var enabledSet = enabledClusters?
    .Where(n => !string.IsNullOrWhiteSpace(n))
    .Select(n => n.Trim())
    .ToHashSet(StringComparer.OrdinalIgnoreCase);

var clustersToProbe = enabledSet is { Count: > 0 }
    ? allClusters.Where(c => enabledSet.Contains(c.Key))
    : allClusters;

var clusterUrls = clustersToProbe
    .SelectMany(c => c.GetSection("Destinations").GetChildren())
    .Select(d => d["Address"])
    .Where(a => !string.IsNullOrWhiteSpace(a))
    .Select(a => a!)
    .Distinct()
    .ToList();

foreach (var url in clusterUrls)
{
    // 探活路径统一用 /health/live —— 每个服务都实现了它
    var probe = url.TrimEnd('/') + "/health/live";
    health.AddUrlGroup(new Uri(probe), name: new Uri(url).Host + ":" + new Uri(url).Port);
}

Log.Information("网关探活下游 {Count} 个: {Urls}", clusterUrls.Count,
    clusterUrls.Count == 0 ? "(无)" : string.Join(", ", clusterUrls));

// ---------- CORS:前端 SPA 与网关不同源(S26) ----------
// 只有网关处理浏览器 Origin;下游服务默认不开 CORS(见 ServiceDefaults 的 Cors:Enabled)。
// 白名单只来自配置键 Cors:AllowedOrigins(生产经环境变量 Cors__AllowedOrigins__0... 注入)。
// 规则:
//   · 生产(Production)白名单为空 → 启动即失败(fail closed),不回落到 localhost。
//   · 任何环境都不接受通配 "*"(与 AllowCredentials 组合即为全放行+凭据,禁止)。
//   · 本地开发(Development)白名单为空时回落到 localhost 三项,仅供 ng serve 使用。
var allowedOrigins = ResolveGatewayCorsOrigins(builder.Configuration, builder.Environment);

builder.Services.AddCors(o => o.AddPolicy("spa", p => p
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));

// =====================================================================================
//  限流 —— 网关的第一道防线
//
//  按用户(已认证)或 IP(未认证)分区限流。
//  为什么不按路径:攻击者换路径就行;按身份/来源限制才真正控制住单点消耗。
// =====================================================================================
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        // S01:ctx.User 已由 JwtBearer 验签填充;按已认证用户分区,未认证回落 IP。
        var key = ctx.User.Identity?.IsAuthenticated == true
            ? ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
              ?? ctx.User.FindFirst("sub")?.Value
              ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous"
            : ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 300,              // 每 10 秒 300 次 —— 正常使用远低于此
            Window = TimeSpan.FromSeconds(10),
            QueueLimit = 0,                 // 不排队,超了直接 429(排队会让延迟失控)
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    });

    // 认证端点单独更严:防暴力破解
    options.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions
        {
            // 默认每 IP 每分钟 20 次；E2E 在 CI 同一 IP 上反复登录，由 CI 通过环境变量放宽（见 ci.yml）。
            PermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitPerMinute", 20),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    // 刷新令牌与登录分桶:前端在 token 过期时自动调 refresh,和登录共用 20/分钟会把正常会话挤出 429。
    // 单独一桶(默认 60/分钟,按 IP),登录的暴力破解防护不受影响。
    options.AddPolicy("auth-refresh", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimiting:AuthRefreshPermitPerMinute", 60),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    // S01:OCR 按用户限 30 次/分钟(令牌桶,容量 30,每分钟回满)。未认证请求不会走到这里(先被 401 拦下)。
    options.AddPolicy("ocr", ctx =>
    {
        var user = ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                   ?? ctx.User.FindFirst("sub")?.Value
                   ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous";
        return RateLimitPartition.GetTokenBucketLimiter(user, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 30,
            TokensPerPeriod = 30,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            AutoReplenishment = true,
            QueueLimit = 0,
        });
    });
});

var app = builder.Build();

// ---------- 链路追踪头:进站生成/沿用 correlation id,出站透传 ----------
app.UseMiddleware<CorrelationIdMiddleware>();

app.UseSerilogRequestLogging(o =>
{
    o.MessageTemplate = "HTTP {RequestMethod} {RequestPath} → {StatusCode} in {Elapsed:0.0}ms";
});

app.UseCors("spa");
// S22(内部路径拒绝规则):/api/jobs/internal/** 只供服务间调用(Service 角色),网关不对外转发,
// 直接给与未知路由相同的 404 ProblemDetails,不泄露存在性。
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api/jobs/internal", StringComparison.OrdinalIgnoreCase))
    {
        await Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Route not found",
            detail: "The requested API route does not exist.",
            extensions: new Dictionary<string, object?> { ["code"] = "gateway.routeNotFound" })
            .ExecuteAsync(ctx);
        return;
    }
    await next();
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/health/live");
app.MapHealthChecks("/health/ready");

// 网关自己的信息端点(前端用来探测后端可用性)
app.MapGet("/api/gateway/info", (IConfiguration cfg) => Results.Ok(new
{
    service = "your-interview-gateway",
    version = "1.0.0",
    proxy = "YARP",
    routes = cfg.GetSection("ReverseProxy:Routes").GetChildren().Select(r => new
    {
        id = r["RouteId"],
        path = r["Match:Path"]
    }).ToList()
}));

// S05:开发态出站表端点(/api/auth/dev/**,只为 E2E 读验证链接)。
// 默认 Gateway:AllowDevRoutes=false → 直接 404,不代理到 Identity;只有 E2E/CI 显式开启才放行。
var allowDevRoutes = builder.Configuration.GetValue<bool>("Gateway:AllowDevRoutes");
app.Use(async (ctx, next) =>
{
    if (!allowDevRoutes && ctx.Request.Path.StartsWithSegments("/api/auth/dev", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        ctx.Response.ContentType = "application/problem+json";
        await ctx.Response.WriteAsJsonAsync(new
        {
            status = 404,
            title = "Route not found",
            detail = "The requested API route does not exist.",
            code = "gateway.routeNotFound"
        });
        return;
    }
    await next();
});
// S03:/api/ai/internal/** 只供服务间直连 AiGateway 内部地址使用(返回明文凭据),
// 网关对外一律 404,且不论认证与否都不转发。字面量段比 /api/ai/{**catch-all} 更具体,优先命中。
app.MapMethods("/api/ai/internal/{**rest}",
    new[] { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS" },
    () => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Route not found",
        detail: "The requested API route does not exist.",
        extensions: new Dictionary<string, object?> { ["code"] = "gateway.routeNotFound" }))
    .AllowAnonymous();

app.MapReverseProxy();

// S01:未知 /api 路径 → 网关自己的 404 ProblemDetails(不再代理到 Identity 的 catch-all)。
app.MapFallback("/api/{**path}", () => Results.Problem(
    statusCode: StatusCodes.Status404NotFound,
    title: "Route not found",
    detail: "The requested API route does not exist.",
    extensions: new Dictionary<string, object?> { ["code"] = "gateway.routeNotFound" }));

app.Run();

// 供 Services.Gateway.Tests 的 WebApplicationFactory<Program> 引用(顶层语句默认 internal)。

/// <summary>
/// S26:网关 CORS 白名单解析(纯函数口径,供 Program 与测试共用语义)。
/// 归一化(去空白/去尾斜杠/去重);含 * 的条目直接抛错,不静默丢弃。
/// </summary>
static string[] ResolveGatewayCorsOrigins(IConfiguration configuration, IHostEnvironment environment)
{
    var configured = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    var origins = configured
        .Where(o => !string.IsNullOrWhiteSpace(o))
        .Select(o => o.Trim().TrimEnd('/'))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    if (origins.Any(o => o.Contains('*')))
        throw new InvalidOperationException("Cors:AllowedOrigins must not contain wildcards when credentials are allowed.");

    if (origins.Length > 0)
        return origins;

    if (environment.IsDevelopment())
        return ["http://localhost:4200", "http://localhost:5100", "http://127.0.0.1:4200"];

    throw new InvalidOperationException(
        $"Cors:AllowedOrigins is empty in environment '{environment.EnvironmentName}'. " +
        "Set Cors__AllowedOrigins__0 (for example https://<public-domain>).");
}

public partial class Program;
