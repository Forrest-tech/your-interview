using System.Net.Http.Headers;
using System.Text.Json;
using YourInterview.Services.Assessment.Infrastructure.Storage;

namespace YourInterview.Services.Assessment.Infrastructure.Speech;

/// <summary>Azure 上游语音调用失败(HTTP 非 2xx)。控制器映射为 502,不泄露上游细节。</summary>
public sealed class SpeechUpstreamException(int statusCode)
    : Exception($"Azure 语音服务返回 HTTP {statusCode}")
{
    public int StatusCode { get; } = statusCode;
}

public sealed record SttWord(string Word, double StartSeconds, double DurationSeconds);

/// <summary>转写结果。Status 为 Azure 的 RecognitionStatus(Success / NoMatch / ...)。</summary>
public sealed record SttResult(string Text, IReadOnlyList<SttWord> Words, string Status);

/// <summary>
/// 模拟口述作答的语音转写(module-review 2026-12 · S23)。
/// 使用用户自己的 Speech key(经 ISpeechKeyProvider → AiGateway),调用 Azure 短音频 REST(format=detailed)。
/// 短音频接口单次上限 60 秒,超出由调用方在入口拒绝(见 VoiceAnswerLimits)。
/// </summary>
public sealed class AzureSttClient(IHttpClientFactory httpFactory, ILogger<AzureSttClient> logger) : ISttClient
{
    /// <summary>Azure 官方:短音频 REST 单次请求最多 60 秒。</summary>
    public const double MaxShortAudioSeconds = 60.0;

    // Azure 接入层会拒收不带 User-Agent 的请求(见 PronunciationAssessor 的踩坑记录)。
    private const string UserAgent = "YourInterview/1.0 (assessment-service)";

    public bool RequiresUserKey => true;

    public async Task<SttResult> TranscribeAsync(byte[] audio, string contentType,
        SpeechKeySnapshot creds, CancellationToken ct)
    {
        var baseUrl = (creds.Endpoint ?? $"https://{creds.Region}.stt.speech.microsoft.com").TrimEnd('/');
        var url = $"{baseUrl}/speech/recognition/conversation/cognitiveservices/v1?language=en-US&format=detailed";

        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(audio) };
        req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        req.Headers.Add("Ocp-Apim-Subscription-Key", creds.Key);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        var client = httpFactory.CreateClient("azure-speech");
        using var resp = await client.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            logger.LogWarning("Azure STT 返回 HTTP {Status}", (int)resp.StatusCode);
            throw new SpeechUpstreamException((int)resp.StatusCode);
        }
        return Parse(body);
    }

    /// <summary>解析 detailed 格式响应。偏移与时长单位为 100 纳秒 tick。</summary>
    public static SttResult Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var status = root.TryGetProperty("RecognitionStatus", out var st) ? st.GetString() ?? "Unknown" : "Unknown";
        var text = root.TryGetProperty("DisplayText", out var dt) ? dt.GetString() ?? string.Empty : string.Empty;

        var words = new List<SttWord>();
        if (root.TryGetProperty("NBest", out var nbest) && nbest.ValueKind == JsonValueKind.Array
            && nbest.GetArrayLength() > 0
            && nbest[0].TryGetProperty("Words", out var ws) && ws.ValueKind == JsonValueKind.Array)
        {
            foreach (var w in ws.EnumerateArray())
            {
                var word = w.TryGetProperty("Word", out var wv) ? wv.GetString() ?? string.Empty : string.Empty;
                var start = w.TryGetProperty("Offset", out var o) ? o.GetInt64() / 1e7 : 0;
                var dur = w.TryGetProperty("Duration", out var d) ? d.GetInt64() / 1e7 : 0;
                if (word.Length > 0) words.Add(new SttWord(word, start, dur));
            }
        }
        return new SttResult(text.Trim(), words, status);
    }
}
