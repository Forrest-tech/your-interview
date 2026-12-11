using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace YourInterview.BuildingBlocks.Security;

/// <summary>
/// 用户凭据(LLM / 搜索 / 语音密钥)的静态加密。module-review 2026-12 · S03。
///
/// 格式:<c>v1:</c> + base64(nonce ‖ ciphertext ‖ tag)
///   · 算法:AES-256-GCM(BCL <see cref="AesGcm"/>,无新增 NuGet 包)
///   · nonce 12 字节随机,tag 16 字节
///   · 版本前缀决定用哪把主密钥解;将来轮换主密钥只需在 keyring 里加 v2。
///
/// 读取约定:
///   · 不带 <c>v1:</c> 前缀的值视为**旧明文**,原样返回(兼容迁移前的行);
///     真正的数据迁移由 <c>CredentialReencryptionService</c> 在开关打开时一次性完成。
///   · 篡改 tag / 错误主密钥 → 抛 <see cref="CryptographicException"/>,绝不返回垃圾明文。
///
/// 主密钥来源:配置 <c>Credentials:MasterKey</c>(base64,解码后必须 32 字节)。
/// 缺失时启动即失败;仅当 <c>Credentials:AllowDevKey=true</c> 且运行在 Development
/// 时才派生一把固定的开发密钥并打印警告(见 <see cref="Create"/>)。
/// </summary>
public sealed class CredentialCipher
{
    public const string CurrentVersion = "v1";
    public const string Prefix = CurrentVersion + ":";

    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>仅供开发/测试的派生种子。绝不能用于生产数据。</summary>
    public const string DevKeySeed = "your-interview/credentials/dev-only/v1";

    private readonly string _currentVersion;
    private readonly IReadOnlyDictionary<string, byte[]> _keyring;

    /// <summary>用给定 keyring 构造。keyring:版本号 → 32 字节主密钥。</summary>
    public CredentialCipher(IReadOnlyDictionary<string, byte[]> keyring, string currentVersion)
    {
        ArgumentNullException.ThrowIfNull(keyring);
        if (keyring.Count == 0) throw new ArgumentException("keyring 不能为空", nameof(keyring));
        if (!keyring.ContainsKey(currentVersion))
            throw new ArgumentException($"keyring 缺少当前版本 {currentVersion}", nameof(currentVersion));
        foreach (var (version, key) in keyring)
        {
            if (key.Length != KeySize)
                throw new ArgumentException($"密钥版本 {version} 必须是 {KeySize} 字节", nameof(keyring));
        }
        _keyring = keyring;
        _currentVersion = currentVersion;
    }

    /// <summary>单把主密钥的便捷构造(当前版本 v1)。</summary>
    public CredentialCipher(byte[] masterKey)
        : this(new Dictionary<string, byte[]> { [CurrentVersion] = masterKey }, CurrentVersion) { }

    /// <summary>判断一个存储值是否已是密文(形如 <c>v1:</c>、<c>v2:</c> 的版本前缀)。</summary>
    public static bool IsEncrypted(string? stored) =>
        stored is not null && System.Text.RegularExpressions.Regex.IsMatch(stored, @"^v\d+:");

    /// <summary>加密明文。每次调用使用新的随机 nonce,相同明文得到不同密文。</summary>
    public string Encrypt(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var key = _keyring[_currentVersion];
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var data = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[data.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, data, cipher, tag);

        var payload = new byte[NonceSize + cipher.Length + TagSize];
        nonce.CopyTo(payload, 0);
        cipher.CopyTo(payload, NonceSize);
        tag.CopyTo(payload, NonceSize + cipher.Length);
        return Prefix + Convert.ToBase64String(payload);
    }

    /// <summary>
    /// 解密存储值。无前缀 = 旧明文,原样返回。
    /// 带前缀但版本未知、格式损坏、tag 校验失败 → 抛 <see cref="CryptographicException"/>。
    /// </summary>
    public string Decrypt(string stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (!IsEncrypted(stored)) return stored;

        var colon = stored.IndexOf(':');
        var version = stored[..colon];
        var body = stored[(colon + 1)..];
        if (!_keyring.TryGetValue(version, out var key))
            throw new CryptographicException($"未知的凭据密钥版本 {version}");

        byte[] payload;
        try { payload = Convert.FromBase64String(body); }
        catch (FormatException ex) { throw new CryptographicException("凭据密文格式损坏", ex); }
        if (payload.Length < NonceSize + TagSize)
            throw new CryptographicException("凭据密文长度不足");

        var nonce = payload[..NonceSize];
        var cipher = payload[NonceSize..^TagSize];
        var tag = payload[^TagSize..];
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>
    /// 按配置创建。缺主密钥时抛 <see cref="InvalidOperationException"/>(启动即失败)。
    /// </summary>
    public static CredentialCipher Create(IConfiguration config, bool isDevelopment, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        var configured = config["Credentials:MasterKey"];
        if (!string.IsNullOrWhiteSpace(configured))
            return new CredentialCipher(DecodeMasterKey(configured));

        var allowDev = string.Equals(config["Credentials:AllowDevKey"], "true", StringComparison.OrdinalIgnoreCase);
        if (allowDev && isDevelopment)
        {
            logger?.LogWarning("Credentials:MasterKey 未配置,Development 下使用派生的开发密钥。禁止用于真实数据。");
            return new CredentialCipher(DeriveDevKey());
        }

        throw new InvalidOperationException(
            "未配置 Credentials:MasterKey(base64,32 字节)。生成:openssl rand -base64 32。" +
            "仅 Development 可设 Credentials:AllowDevKey=true 使用派生开发密钥。");
    }

    /// <summary>解码 base64 主密钥,长度必须为 32 字节。</summary>
    public static byte[] DecodeMasterKey(string base64)
    {
        byte[] key;
        try { key = Convert.FromBase64String(base64.Trim()); }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("Credentials:MasterKey 不是合法的 base64。", ex);
        }
        if (key.Length != KeySize)
            throw new InvalidOperationException($"Credentials:MasterKey 解码后必须是 {KeySize} 字节,实际 {key.Length}。");
        return key;
    }

    /// <summary>开发密钥:由固定种子 SHA-256 派生。仅 Development 且显式开启时使用。</summary>
    public static byte[] DeriveDevKey() =>
        SHA256.HashData(Encoding.UTF8.GetBytes(DevKeySeed));
}
