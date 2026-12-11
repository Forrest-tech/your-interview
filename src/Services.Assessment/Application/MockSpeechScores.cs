using System.Text.Json;

namespace YourInterview.Services.Assessment.Application;

/// <summary>
/// 模拟口述作答的规则评分结果(S23)。作答时写入 mock_questions.SpeechScoresJson,评分时并入六维。
/// null = 未测量(打字作答或没有可用结果),绝不以 0 或猜测值代替。
/// </summary>
public sealed record MockSpeechScores(int? Pronunciation, int? Fluency, int? SentenceIntegrity)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>解析失败或为空时返回 null(即"未测量"),不抛异常。</summary>
    public static MockSpeechScores? FromJson(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<MockSpeechScores>(raw, Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>只对测到的值取整数均值;一个都没有则为 null。</summary>
    public static int? AverageMeasured(IEnumerable<int?> values)
    {
        var v = values.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        return v.Count == 0 ? null : (int)Math.Round(v.Average());
    }
}
