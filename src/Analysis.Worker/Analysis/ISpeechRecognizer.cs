using YourInterview.SharedContracts.Analysis;

namespace YourInterview.Analysis.Worker.Analysis;

/// <summary>
/// 音频分析所用的语音识别抽象(module-review 2026-12 · S21 模拟模式)。
/// 生产实现 <see cref="AzureSpeechClient"/>(用录音所属用户自己的 Speech key);
/// 本地验证实现 <see cref="FakeSpeechRecognizer"/>(配置 Speech:Provider=Fake 时启用,不需要任何密钥)。
/// 默认(未配置或其它值)一律走 Azure,生产行为不变。
/// </summary>
public interface ISpeechRecognizer
{
    Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(string wavPath, SpeechCredential cred,
        int segmentIndex, double offsetSeconds, string language, CancellationToken ct);

    Task<IReadOnlyList<WordPronunciation>> AssessPronunciationAsync(string wavPath, SpeechCredential cred,
        string referenceText, string language, CancellationToken ct);
}

/// <summary>Speech:Provider 配置的读取与判定(唯一入口,避免各处自行比较字符串)。</summary>
public static class SpeechProviderSelection
{
    public const string FakeProvider = "Fake";

    public static bool IsFake(Microsoft.Extensions.Configuration.IConfiguration config) =>
        string.Equals(config["Speech:Provider"], FakeProvider, StringComparison.OrdinalIgnoreCase);
}
