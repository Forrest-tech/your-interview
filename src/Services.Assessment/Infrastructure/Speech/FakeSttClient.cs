using YourInterview.Services.Assessment.Infrastructure.Storage;

namespace YourInterview.Services.Assessment.Infrastructure.Speech;

/// <summary>
/// 假语音转写(module-review 2026-12 · S23 模拟模式)。仅当配置 Speech:Provider=Fake 时注册。
/// 不联网、不需要密钥;接受任意已通过入口校验的音频(webm / ogg),返回固定转写与逐词时间轴,
/// 使口述作答的整条管线(存音频 → 转写 → 规则评分 → 落库)可以确定性地测试。
/// 注意:它不验证音频是否可解码,也不验证 Azure 是否接受 webm —— 那是真实密钥的 verify 项。
/// </summary>
public sealed class FakeSttClient : ISttClient
{
    public const string Transcript = "I would start by explaining the trade-offs and then give a concrete example from my last project.";

    public bool RequiresUserKey => false;

    public Task<SttResult> TranscribeAsync(byte[] audio, string contentType, SpeechKeySnapshot creds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(audio);
        if (audio.Length == 0) throw new ArgumentException("audio must not be empty", nameof(audio));

        var words = new List<SttWord>();
        var t = 0.0;
        foreach (var w in Transcript.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            words.Add(new SttWord(w, t, 0.3));
            t += 0.35;
        }
        return Task.FromResult(new SttResult(Transcript, words, "Success"));
    }
}
