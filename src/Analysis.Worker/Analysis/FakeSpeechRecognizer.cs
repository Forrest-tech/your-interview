using YourInterview.SharedContracts.Analysis;

namespace YourInterview.Analysis.Worker.Analysis;

/// <summary>
/// 假语音识别(module-review 2026-12 · S21 模拟模式)。仅当配置 Speech:Provider=Fake 时注册。
///
/// 不联网、不需要任何密钥。接受与 <see cref="AzureSpeechClient"/> 相同的输入形状(已规整的 WAV 路径),
/// 返回固定转写与固定逐词时间轴,使"录音 → 规整 → 转写 → 指标 → 回写"整条 Worker 管线可以确定性地端到端验证。
///
/// 诚实边界(与真实 Free F0 层一致):只返回 AccuracyScore,FluencyScore 为 null,不编造流利度。
/// 不验证音频内容是否可识别 —— 那是真实 Azure key 的 verify 项。
/// </summary>
public sealed class FakeSpeechRecognizer : ISpeechRecognizer
{
    public const string Transcript =
        "I would start by explaining the trade-offs and then give a concrete example from my last project.";

    /// <summary>固定逐词节奏:每词起点间隔 0.35s,词时长 0.30s。</summary>
    public const double WordStepSeconds = 0.35;
    public const double WordDurationSeconds = 0.30;

    /// <summary>固定准确度分(仅作为假数据,不代表任何真实评估)。</summary>
    public const double FixedAccuracyScore = 90;

    /// <summary>假模式下使用的占位凭据(不会发往任何上游)。</summary>
    public static readonly SpeechCredential LocalCredential = new("fake-speech-key", "fake", "fake://local");

    public Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(string wavPath, SpeechCredential cred,
        int segmentIndex, double offsetSeconds, string language, CancellationToken ct)
    {
        RequireAudio(wavPath);
        ct.ThrowIfCancellationRequested();

        var words = FixedWords();
        var end = offsetSeconds + words[^1].EndSeconds;
        IReadOnlyList<TranscriptSegment> result =
            [new TranscriptSegment(segmentIndex, offsetSeconds, end, Transcript, "UNKNOWN")];
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<WordPronunciation>> AssessPronunciationAsync(string wavPath, SpeechCredential cred,
        string referenceText, string language, CancellationToken ct)
    {
        RequireAudio(wavPath);
        ct.ThrowIfCancellationRequested();

        // FluencyScore 固定为 null:与真实 F0 层一致,不用 0 或编造值冒充。
        IReadOnlyList<WordPronunciation> result = FixedWords()
            .Select(w => new WordPronunciation(w.Word, FixedAccuracyScore, null, w.StartSeconds, w.EndSeconds))
            .ToList();
        return Task.FromResult(result);
    }

    /// <summary>固定词表与时间轴(两个方法共用,保证转写与逐词评估的时间一致)。</summary>
    internal static List<(string Word, double StartSeconds, double EndSeconds)> FixedWords()
    {
        var list = new List<(string Word, double StartSeconds, double EndSeconds)>();
        var t = 0.0;
        foreach (var w in Transcript.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            list.Add((w, t, t + WordDurationSeconds));
            t += WordStepSeconds;
        }
        return list;
    }

    private static void RequireAudio(string wavPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wavPath);
        if (!File.Exists(wavPath))
            throw new FileNotFoundException("假语音识别:音频文件不存在", wavPath);
        if (new FileInfo(wavPath).Length == 0)
            throw new InvalidOperationException("假语音识别:音频文件为空");
    }
}
