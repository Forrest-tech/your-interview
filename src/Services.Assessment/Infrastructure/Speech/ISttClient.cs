using YourInterview.Services.Assessment.Infrastructure.Storage;

namespace YourInterview.Services.Assessment.Infrastructure.Speech;

/// <summary>
/// 口述作答的语音转写抽象(module-review 2026-12 · S23)。
/// 生产实现 <see cref="AzureSttClient"/>(用户自己的 Speech key);
/// 本地验证实现 <see cref="FakeSttClient"/>(配置 Speech:Provider=Fake 时启用,不需要任何密钥)。
/// </summary>
public interface ISttClient
{
    /// <summary>true = 真实上游,必须先解析用户自己的 Speech key;false = 假实现,不取密钥。</summary>
    bool RequiresUserKey { get; }

    Task<SttResult> TranscribeAsync(byte[] audio, string contentType, SpeechKeySnapshot creds, CancellationToken ct);
}
