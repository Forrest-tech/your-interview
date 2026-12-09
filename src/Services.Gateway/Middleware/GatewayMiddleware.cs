namespace YourInterview.Services.Gateway.Middleware;

/// <summary>
/// 关联 ID 中间件 —— 分布式追踪的起点。
///
/// 为什么必须有:用户报"我提交失败了",没有 correlation id 就只能靠时间去猜是哪次请求。
/// 有了它,前端把 id 一并报过来,后端一条命令就能捞出整条链路。
///
/// 规则:进站如果有 X-Correlation-Id 就沿用(链路跨系统延续),没有就生成一个。
/// 无论哪种情况都写回响应头,让前端能拿到。
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[HeaderName].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(correlationId))
            correlationId = Guid.NewGuid().ToString("N");

        context.Items[HeaderName] = correlationId;

        // 写回响应头(OnStarting 确保即使后续中间件改了响应也还在)
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        // 出站请求也要带上 —— YARP 转发的请求会继承它
        context.Request.Headers[HeaderName] = correlationId;

        using (Serilog.Context.LogContext.PushProperty("CorrelationId", correlationId))
        {
            await next(context);
        }
    }
}
