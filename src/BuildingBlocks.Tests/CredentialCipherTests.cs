using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using YourInterview.BuildingBlocks.Security;
using Xunit;

namespace YourInterview.BuildingBlocks.Tests;

// ============================================================================
//  module-review 2026-12 · S03:CredentialCipher 单测(纯函数,不连库)。
//  覆盖:往返、随机 nonce、篡改 tag/密文、错误主密钥、旧明文透传、
//  未知版本、主密钥缺失即启动失败、开发密钥只在 Development 且显式开启时生效。
// ============================================================================
public sealed class CredentialCipherTests
{
    private static byte[] Key(byte fill) => Enumerable.Repeat(fill, 32).ToArray();

    private static IConfiguration Config(params (string, string?)[] pairs)
    {
        var dict = pairs.ToDictionary(p => p.Item1, p => p.Item2);
        return new ConfigurationBuilder().AddInMemoryCollection(dict!).Build();
    }

    [Fact]
    public void RoundTrip_ReturnsOriginalPlaintext()
    {
        var cipher = new CredentialCipher(Key(1));
        const string plain = "sk-live-abcdef0123456789";

        var sealed_ = cipher.Encrypt(plain);

        cipher.Decrypt(sealed_).Should().Be(plain);
    }

    [Fact]
    public void Encrypt_UsesV1PrefixAndNeverContainsPlaintext()
    {
        var cipher = new CredentialCipher(Key(2));
        const string plain = "sk-visible-secret-value";

        var sealed_ = cipher.Encrypt(plain);

        sealed_.Should().StartWith("v1:");
        sealed_.Should().NotContain(plain);
        CredentialCipher.IsEncrypted(sealed_).Should().BeTrue();
    }

    [Fact]
    public void Encrypt_TwiceSamePlaintext_ProducesDifferentCiphertext()
    {
        var cipher = new CredentialCipher(Key(3));

        cipher.Encrypt("same").Should().NotBe(cipher.Encrypt("same"));
    }

    [Fact]
    public void Decrypt_TamperedTag_Throws()
    {
        var cipher = new CredentialCipher(Key(4));
        var sealed_ = cipher.Encrypt("payload");
        var payload = Convert.FromBase64String(sealed_["v1:".Length..]);
        payload[^1] ^= 0x01; // 翻转 tag 的最后一个比特
        var tampered = "v1:" + Convert.ToBase64String(payload);

        var act = () => cipher.Decrypt(tampered);

        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_TamperedCiphertext_Throws()
    {
        var cipher = new CredentialCipher(Key(5));
        var sealed_ = cipher.Encrypt("payload-long-enough");
        var payload = Convert.FromBase64String(sealed_["v1:".Length..]);
        payload[12] ^= 0x80; // 第一个密文字节(nonce 之后)
        var tampered = "v1:" + Convert.ToBase64String(payload);

        var act = () => cipher.Decrypt(tampered);

        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_WrongMasterKey_Throws()
    {
        var sealed_ = new CredentialCipher(Key(6)).Encrypt("secret");
        var other = new CredentialCipher(Key(7));

        var act = () => other.Decrypt(sealed_);

        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Decrypt_LegacyPlaintext_PassesThroughUnchanged()
    {
        var cipher = new CredentialCipher(Key(8));

        cipher.Decrypt("sk-legacy-plaintext").Should().Be("sk-legacy-plaintext");
        CredentialCipher.IsEncrypted("sk-legacy-plaintext").Should().BeFalse();
        CredentialCipher.IsEncrypted(null).Should().BeFalse();
    }

    [Fact]
    public void Decrypt_UnknownKeyVersion_Throws()
    {
        var cipher = new CredentialCipher(Key(9));
        var sealed_ = cipher.Encrypt("x");
        var future = "v9:" + sealed_["v1:".Length..];

        var act = () => cipher.Decrypt(future);

        act.Should().Throw<CryptographicException>().WithMessage("*v9*");
    }

    [Fact]
    public void Decrypt_TruncatedPayload_Throws()
    {
        var cipher = new CredentialCipher(Key(10));

        var act = () => cipher.Decrypt("v1:" + Convert.ToBase64String(new byte[5]));

        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Constructor_RejectsKeyOfWrongLength()
    {
        var act = () => new CredentialCipher(new byte[16]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Keyring_DecryptsOldVersionWhileCurrentVersionIsV1()
    {
        // keyring 形式预留轮换:当前写入版本 v1,另一把旧版本 v0 仍可解。
        var v0 = new CredentialCipher(new Dictionary<string, byte[]> { ["v1"] = Key(11) }, "v1");
        var sealed_ = v0.Encrypt("rotated");
        var ring = new CredentialCipher(new Dictionary<string, byte[]>
        {
            ["v1"] = Key(11),
            ["v2"] = Key(12),
        }, "v1");

        ring.Decrypt(sealed_).Should().Be("rotated");
    }

    [Fact]
    public void Create_MissingKeyOutsideDevelopment_ThrowsAtStartup()
    {
        var config = Config();

        var act = () => CredentialCipher.Create(config, isDevelopment: false);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Credentials:MasterKey*");
    }

    [Fact]
    public void Create_MissingKeyEvenInDevelopmentWithoutOptIn_Throws()
    {
        var config = Config();

        var act = () => CredentialCipher.Create(config, isDevelopment: true);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Create_DevKeyRequiresBothDevelopmentAndOptIn()
    {
        var optIn = Config(("Credentials:AllowDevKey", "true"));

        var notDev = () => CredentialCipher.Create(optIn, isDevelopment: false);
        var dev = CredentialCipher.Create(optIn, isDevelopment: true);

        notDev.Should().Throw<InvalidOperationException>();
        dev.Decrypt(dev.Encrypt("dev-secret")).Should().Be("dev-secret");
    }

    [Fact]
    public void Create_ConfiguredMasterKey_IsUsed()
    {
        var b64 = Convert.ToBase64String(Key(13));
        var config = Config(("Credentials:MasterKey", b64));

        var cipher = CredentialCipher.Create(config, isDevelopment: false);

        var sealed_ = cipher.Encrypt("v");
        new CredentialCipher(Key(13)).Decrypt(sealed_).Should().Be("v");
    }

    [Fact]
    public void Create_MasterKeyWrongLength_Throws()
    {
        var config = Config(("Credentials:MasterKey", Convert.ToBase64String(new byte[20])));

        var act = () => CredentialCipher.Create(config, isDevelopment: true);

        act.Should().Throw<InvalidOperationException>().WithMessage("*32*");
    }

    [Fact]
    public void Create_MasterKeyNotBase64_Throws()
    {
        var config = Config(("Credentials:MasterKey", "!!!not-base64!!!"));

        var act = () => CredentialCipher.Create(config, isDevelopment: false);

        act.Should().Throw<InvalidOperationException>().WithMessage("*base64*");
    }

    [Fact]
    public void DevKey_IsDerivedDeterministically()
    {
        CredentialCipher.DeriveDevKey().Should().Equal(CredentialCipher.DeriveDevKey());
        CredentialCipher.DeriveDevKey().Should().HaveCount(32);
        Encoding.UTF8.GetBytes(CredentialCipher.DevKeySeed).Should().NotBeEmpty();
    }
}
