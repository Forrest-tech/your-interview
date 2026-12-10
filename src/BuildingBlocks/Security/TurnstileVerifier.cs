using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YourInterview.BuildingBlocks.Security;

/// <summary>Cloudflare Turnstile 配置(节 Turnstile;环境变量 Turnstile__SiteKey / Turnstile__SecretKey)。</summary>
public sealed class TurnstileOptions
{
    public const string SectionName = "Turnstile";
    public const string SiteVerifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";

    /// <summary>站点密钥:公开,经 /api/auth/client-config 下发给前端。</summary>
    public string SiteKey { get; set; } = string.Empty;

    /// <summary>服务端密钥:保密,只用于 siteverify。</summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>默认 true。仅 Development 允许为 false(见 AddTurnstileVerification)。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>siteverify 超时秒数,默认 5。超时即失败关闭。</summary>
    public double TimeoutSeconds { get; set; } = 5;
}

/// <summary>服务端校验 Turnstile 令牌。</summary>
public interface ITurnstileVerifier
{
    /// <summary>令牌有效返回 true。缺失、校验失败、超时、网络异常一律返回 false(失败关闭)。</summary>
    Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default);
}

/// <summary>
/// 调用 https://challenges.cloudflare.com/turnstile/v0/siteverify 校验令牌。
/// 通过 HttpClient 注入,便于测试替换为桩处理器。
/// </summary>
public sealed class TurnstileVerifier(
    HttpClient http,
    IOptions<TurnstileOptions> options,
    IHostEnvironment environment,
    ILogger<TurnstileVerifier> logger) : ITurnstileVerifier
{
    private readonly TurnstileOptions _o = options.Value;

    public async Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default)
    {
        if (!_o.Enabled)
        {
            // 关闭只在 Development 生效(启动时已拦截生产环境的 Enabled=false,这里再兜一层)
            if (environment.IsDevelopment()) return true;
            logger.LogError("Turnstile 被关闭但当前不是 Development 环境,按失败关闭处理");
            return false;
        }

        if (string.IsNullOrWhiteSpace(token)) return false;

        if (string.IsNullOrWhiteSpace(_o.SecretKey))
        {
            logger.LogError("Turnstile:SecretKey 未配置,按失败关闭处理");
            return false;
        }

        var form = new Dictionary<string, string>
        {
            ["secret"] = _o.SecretKey,
            ["response"] = token
        };
        if (!string.IsNullOrWhiteSpace(remoteIp)) form["remoteip"] = remoteIp;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_o.TimeoutSeconds));

        try
        {
            using var resp = await http.PostAsync(TurnstileOptions.SiteVerifyUrl,
                new FormUrlEncodedContent(form), timeout.Token);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("Turnstile siteverify 返回 HTTP {Status},按失败关闭处理", (int)resp.StatusCode);
                return false;
            }

            var body = await resp.Content.ReadFromJsonAsync<SiteVerifyResponse>(timeout.Token);
            if (body?.Success == true) return true;

            logger.LogInformation("Turnstile 校验未通过: {Codes}",
                body?.ErrorCodes is { Length: > 0 } codes ? string.Join(",", codes) : "none");
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            // 超时(TaskCanceledException)与网络异常都归为失败关闭
            logger.LogWarning(ex, "Turnstile siteverify 调用失败,按失败关闭处理");
            return false;
        }
    }

    private sealed class SiteVerifyResponse
    {
        [JsonPropertyName("success")] public bool Success { get; set; }
        [JsonPropertyName("error-codes")] public string[]? ErrorCodes { get; set; }
    }
}

public static class TurnstileServiceCollectionExtensions
{
    /// <summary>
    /// 注册 Turnstile 校验器(类型化 HttpClient,超时由 TimeoutSeconds 控制)。
    /// Enabled=false 在非 Development 环境直接抛异常,使服务启动失败(fail-fast)。
    /// </summary>
    public static IServiceCollection AddTurnstileVerification(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOptions<TurnstileOptions>()
            .Bind(configuration.GetSection(TurnstileOptions.SectionName));

        var enabled = configuration.GetValue($"{TurnstileOptions.SectionName}:Enabled", true);
        if (!enabled && !environment.IsDevelopment())
            throw new InvalidOperationException(
                "Turnstile:Enabled=false 只允许在 Development 环境使用。");

        services.AddHttpClient<ITurnstileVerifier, TurnstileVerifier>();
        return services;
    }
}
