using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace YourInterview.Services.AiGateway.Infrastructure.Speech;

/// <summary>凭据被 Azure 明确拒绝(401/403)。与"网络/上游异常"区分,前者 502 + 拒绝文案。</summary>
public sealed class SpeechCredentialRejectedException(string message) : Exception(message);

/// <summary>
/// 语音凭据的真实连通性探测(S03:保存前必测,不通不入库)。
/// 调用 Azure 令牌签发端点 {region}.api.cognitive.microsoft.com/sts/v1.0/issueToken:
/// 200 = 凭据有效;401/403 = 被拒;其它 = 上游异常(抛 HttpRequestException 之类)。
/// </summary>
public interface IAzureSpeechCredentialProbe
{
    Task ProbeAsync(string key, string region, CancellationToken ct);
}

public sealed class AzureSpeechCredentialProbe(IHttpClientFactory httpFactory, IConfiguration config)
    : IAzureSpeechCredentialProbe
{
    public const string HttpClientName = "azure-sts";

    /// <summary>区域会拼进主机名,必须严格校验,防止注入到别的主机。</summary>
    public static readonly Regex RegionPattern = new("^[a-z0-9]{2,40}$", RegexOptions.CultureInvariant);

    public async Task ProbeAsync(string key, string region, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("未提供可测试的密钥。");
        if (!RegionPattern.IsMatch(region)) throw new InvalidOperationException("区域格式不合法。");

        // 测试/本地可覆盖(例如指向本机桩服务);生产走官方主机。
        var overrideBase = config["AzureSpeech:StsBaseUrl"];
        var baseUrl = string.IsNullOrWhiteSpace(overrideBase)
            ? $"https://{region}.api.cognitive.microsoft.com"
            : overrideBase.TrimEnd('/');

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/sts/v1.0/issueToken");
        req.Headers.Add("Ocp-Apim-Subscription-Key", key);
        req.Content = new ByteArrayContent([]);

        var client = httpFactory.CreateClient(HttpClientName);
        using var resp = await client.SendAsync(req, ct);
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SpeechCredentialRejectedException($"Azure 拒绝该密钥(HTTP {(int)resp.StatusCode})。");
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Azure 令牌端点返回 {(int)resp.StatusCode}。");
    }
}
