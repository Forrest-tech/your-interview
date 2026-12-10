namespace YourInterview.Services.AiGateway.Domain;

/// <summary>
/// 用户级 Azure Speech 凭据(module-review 2026-12 · S03 · M2 密钥统一保管)。
///
/// 语音密钥与 LLM 密钥同在 AiGateway 保管:凭据只存一处,由 AiGateway 加密。
/// 从 Assessment 的 assessment.speech_settings 一次性复制而来(迁移 S03_SpeechSettingsAndEncryption),
/// 之后 Assessment 通过服务账号调用 /api/ai/internal/credentials/speech 解析。
///
/// KeyCipher 存的是 v1: 密文(静态加密);迁移刚复制过来的行是旧明文,由
/// CredentialReencryptionService 在开关打开时改写成密文。主键 UserId,一人一条。
/// </summary>
public sealed class SpeechSetting
{
    private SpeechSetting() { }

    public SpeechSetting(Guid userId, string storedKey, string region, string? endpoint)
    {
        UserId = userId;
        KeyCipher = storedKey;
        Region = region;
        Endpoint = endpoint;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public Guid UserId { get; private set; }

    /// <summary>Speech 密钥的存储值(v1: 密文或迁移前的旧明文)。⚠️ 任何接口都不返回明文。</summary>
    public string KeyCipher { get; private set; } = string.Empty;

    public string Region { get; private set; } = "canadacentral";
    public string? Endpoint { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>覆盖配置(存储值须已加密)。</summary>
    public void Update(string storedKey, string region, string? endpoint)
    {
        KeyCipher = storedKey;
        Region = region;
        Endpoint = endpoint;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>只替换存储值(静态加密迁移用),不改 UpdatedAt。</summary>
    public void ReplaceStoredKey(string storedKey) => KeyCipher = storedKey;
}
