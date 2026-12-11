using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.AiGateway.Application;
using YourInterview.Services.AiGateway.Domain;
using YourInterview.Services.AiGateway.Infrastructure.Persistence;
using YourInterview.Services.AiGateway.Infrastructure.Speech;
using YourInterview.Services.AiGateway.Infrastructure.Storage;
using YourInterview.SharedContracts.Ai;
using Xunit;

namespace YourInterview.Services.AiGateway.Tests;

// ============================================================================
//  module-review 2026-12 · S03:凭据保险库(AiGateway + 真实测试库)。
//  ① 保存后原始列是 v1: 密文、读回只有掩码;
//  ② 解析链路(AiKeyProvider)拿到明文;
//  ③ 静态加密迁移把旧明文改写为密文,且幂等;
//  ④ 语音凭据 CRUD:保存前真测、被拒不入库、区域做白名单校验。
//  门控同其它 DB 测试:REQUIRE_TEST_DB=1 时测试库不可达即失败。
// ============================================================================
[Collection("AiGatewayPlaintextSeed")]
public sealed class CredentialVaultTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly CredentialCipher Cipher = new(Enumerable.Range(0, 32).Select(i => (byte)(i + 7)).ToArray());

    private bool _available;
    private readonly List<Guid> _users = [];

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available || _users.Count == 0) return;
        await using var db = NewDb();
        db.AiSettings.RemoveRange(await db.AiSettings.Where(x => _users.Contains(x.UserId)).ToListAsync());
        db.PrepSourceSettings.RemoveRange(await db.PrepSourceSettings.Where(x => _users.Contains(x.UserId)).ToListAsync());
        db.SpeechSettings.RemoveRange(await db.SpeechSettings.Where(x => _users.Contains(x.UserId)).ToListAsync());
        await db.SaveChangesAsync();
    }

    private static AiGatewayDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<AiGatewayDbContext>().UseNpgsql(Cs).Options;
        return new AiGatewayDbContext(opts);
    }

    private Guid NewUser() { var u = Guid.NewGuid(); _users.Add(u); return u; }

    private static ILlmClientFactory OkFactory()
    {
        var client = Substitute.For<ILlmClient>();
        client.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>())
            .Returns(new LlmResponse("OK", "stub"));
        var factory = Substitute.For<ILlmClientFactory>();
        factory.Create(Arg.Any<LlmConnection>()).Returns(client);
        return factory;
    }

    private static SaveAiSettingCommand LlmCmd(Guid user, string key) => new(
        user, LlmProviders.OpenAiCompatible, key, "http://127.0.0.1:9/v1", "deepseek-chat", null, null, "DeepSeek");

    // ---------------------------- ① 保存即加密 · 读回即掩码 ----------------------------

    [Fact]
    public async Task SaveLlmKey_StoresCiphertext_AndReadsBackMasked()
    {
        if (!_available) return;
        var user = NewUser();
        const string key = "sk-test-1234567890abcdef";

        await using (var db = NewDb())
        {
            var handler = new SaveAiSettingCommandHandler(db, OkFactory(), Cipher,
                NullLogger<SaveAiSettingCommandHandler>.Instance);
            var r = await handler.Handle(LlmCmd(user, key), default);
            r.IsSuccess.Should().BeTrue(r.Error?.Description);
        }

        await using (var raw = NewDb())
        {
            var row = await raw.AiSettings.AsNoTracking().SingleAsync(x => x.UserId == user);
            row.ApiKey.Should().StartWith("v1:");
            row.ApiKey.Should().NotContain("1234567890");
            Cipher.Decrypt(row.ApiKey).Should().Be(key);
        }

        await using (var read = NewDb())
        {
            var status = await new GetAiSettingQueryHandler(read, Cipher)
                .Handle(new GetAiSettingQuery(user), default);
            status.IsSuccess.Should().BeTrue();
            status.Value!.MaskedKey.Should().Be("sk-" + new string('•', 6) + "cdef");
            status.Value.MaskedKey.Should().NotContain("1234567890");
        }
    }

    [Fact]
    public async Task KeyProvider_DecryptsStoredKeyForCallers()
    {
        if (!_available) return;
        var user = NewUser();
        await using (var db = NewDb())
        {
            var handler = new SaveAiSettingCommandHandler(db, OkFactory(), Cipher,
                NullLogger<SaveAiSettingCommandHandler>.Instance);
            (await handler.Handle(LlmCmd(user, "sk-provider-check-0001"), default)).IsSuccess.Should().BeTrue();
        }

        var services = new ServiceCollection();
        services.AddDbContext<AiGatewayDbContext>(o => o.UseNpgsql(Cs));
        await using var sp = services.BuildServiceProvider();
        var provider = new AiKeyProvider(sp.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<ILlmClientFactory>(),
            new ConfigurationBuilder().Build(), Cipher,
            NullLogger<AiKeyProvider>.Instance);

        var conn = await provider.ResolveAsync(user, default);

        conn.Should().NotBeNull();
        conn!.ApiKey.Should().Be("sk-provider-check-0001");
    }

    // ---------------------------- ③ 静态加密迁移 ----------------------------

    [Fact]
    public async Task ReencryptionService_RewritesSeededPlaintext_AndIsIdempotent()
    {
        if (!_available) return;
        var user = NewUser();
        var llmPlain = "sk-legacy-llm-0000000001";
        var searchPlain = "tvly-legacy-search-0002";
        var speechPlain = "legacy-speech-key-0123456789";

        await using (var seed = NewDb())
        {
            seed.AiSettings.Add(new AiSetting(user, LlmProviders.OpenAiCompatible, llmPlain,
                "http://127.0.0.1:9/v1", "m", null, null, "legacy"));
            var prep = new PrepSourceSetting(user);
            prep.Update(true, true, true, false, "tavily", searchPlain);
            seed.PrepSourceSettings.Add(prep);
            seed.SpeechSettings.Add(new SpeechSetting(user, speechPlain, "canadacentral", null));
            await seed.SaveChangesAsync();
        }

        CredentialReencryptionReport first;
        await using (var db = NewDb())
        {
            first = await new CredentialReencryptionService(db, Cipher).RunAsync(default);
        }
        first.LlmKeysRewritten.Should().BeGreaterThanOrEqualTo(1);
        first.SearchKeysRewritten.Should().BeGreaterThanOrEqualTo(1);
        first.SpeechKeysRewritten.Should().BeGreaterThanOrEqualTo(1);

        await using (var check = NewDb())
        {
            var llm = await check.AiSettings.AsNoTracking().SingleAsync(x => x.UserId == user);
            var search = await check.PrepSourceSettings.AsNoTracking().SingleAsync(x => x.UserId == user);
            var speech = await check.SpeechSettings.AsNoTracking().SingleAsync(x => x.UserId == user);

            llm.ApiKey.Should().StartWith("v1:");
            search.SearchApiKey.Should().StartWith("v1:");
            speech.KeyCipher.Should().StartWith("v1:");

            Cipher.Decrypt(llm.ApiKey).Should().Be(llmPlain);
            Cipher.Decrypt(search.SearchApiKey!).Should().Be(searchPlain);
            Cipher.Decrypt(speech.KeyCipher).Should().Be(speechPlain);
        }

        // 第二次运行:没有任何明文行可改
        await using (var again = NewDb())
        {
            var second = await new CredentialReencryptionService(again, Cipher).RunAsync(default);
            second.Total.Should().Be(0);
        }
    }

    // ---------------------------- ④ 语音凭据 ----------------------------

    private sealed class FakeProbe(Func<string, string, Exception?> behavior) : IAzureSpeechCredentialProbe
    {
        public int Calls { get; private set; }

        public Task ProbeAsync(string key, string region, CancellationToken ct)
        {
            Calls++;
            var ex = behavior(key, region);
            if (ex is not null) throw ex;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task SpeechSettings_SaveReadDelete_RoundTripWithMaskedKey()
    {
        if (!_available) return;
        var user = NewUser();
        const string key = "azure-speech-key-0123456789";
        var probe = new FakeProbe((_, _) => null);

        await using (var db = NewDb())
        {
            var save = new SaveSpeechSettingCommandHandler(db, probe, Cipher,
                NullLogger<SaveSpeechSettingCommandHandler>.Instance);
            var r = await save.Handle(new SaveSpeechSettingCommand(user, key, "canadacentral", null), default);
            r.IsSuccess.Should().BeTrue(r.Error?.Description);
            r.Value!.HasKey.Should().BeTrue();
            r.Value.MaskedKey.Should().Be("azur" + new string('•', 8) + "6789");
        }
        probe.Calls.Should().Be(1, "保存前必须真测一次");

        await using (var raw = NewDb())
        {
            var row = await raw.SpeechSettings.AsNoTracking().SingleAsync(x => x.UserId == user);
            row.KeyCipher.Should().StartWith("v1:");
            row.KeyCipher.Should().NotContain("0123456789");
        }

        await using (var read = NewDb())
        {
            var status = await new GetSpeechSettingQueryHandler(read, Cipher).Handle(new GetSpeechSettingQuery(user), default);
            status.Value!.HasKey.Should().BeTrue();
            status.Value.Source.Should().Be("database");
            status.Value.MaskedKey.Should().NotContain("0123456789");
        }

        await using (var del = NewDb())
        {
            (await new DeleteSpeechSettingCommandHandler(del).Handle(new DeleteSpeechSettingCommand(user), default))
                .IsSuccess.Should().BeTrue();
        }
        await using (var after = NewDb())
        {
            var status = await new GetSpeechSettingQueryHandler(after, Cipher).Handle(new GetSpeechSettingQuery(user), default);
            status.Value!.HasKey.Should().BeFalse();
        }
    }

    [Fact]
    public async Task SpeechSettings_RejectedCredential_IsNotPersisted()
    {
        if (!_available) return;
        var user = NewUser();
        var probe = new FakeProbe((_, _) => new SpeechCredentialRejectedException("Azure 拒绝该密钥(HTTP 401)。"));

        await using var db = NewDb();
        var save = new SaveSpeechSettingCommandHandler(db, probe, Cipher,
            NullLogger<SaveSpeechSettingCommandHandler>.Instance);
        var r = await save.Handle(new SaveSpeechSettingCommand(user, "azure-speech-key-rejected-01", "canadacentral", null), default);

        r.IsSuccess.Should().BeFalse();
        r.Error!.Code.Should().Be("Speech.CredentialRejected");
        (await db.SpeechSettings.AsNoTracking().AnyAsync(x => x.UserId == user)).Should().BeFalse();
    }

    [Fact]
    public async Task SpeechSettings_RegionOutsideWhitelist_IsRejectedBeforeProbe()
    {
        if (!_available) return;
        var probe = new FakeProbe((_, _) => null);
        await using var db = NewDb();
        var save = new SaveSpeechSettingCommandHandler(db, probe, Cipher,
            NullLogger<SaveSpeechSettingCommandHandler>.Instance);

        var r = await save.Handle(new SaveSpeechSettingCommand(NewUser(), "azure-speech-key-0123456789",
            "evil.example.com/x?", null), default);

        r.IsSuccess.Should().BeFalse();
        r.Error!.Code.Should().Be("Speech.RegionInvalid");
        probe.Calls.Should().Be(0, "格式不合法的区域绝不能拼进主机名去探测");
    }

    [Fact]
    public void ProbeRegionPattern_OnlyAllowsLowercaseAlphanumeric()
    {
        AzureSpeechCredentialProbe.RegionPattern.IsMatch("canadacentral").Should().BeTrue();
        AzureSpeechCredentialProbe.RegionPattern.IsMatch("eastus2").Should().BeTrue();
        AzureSpeechCredentialProbe.RegionPattern.IsMatch("evil.com").Should().BeFalse();
        AzureSpeechCredentialProbe.RegionPattern.IsMatch("Canada Central").Should().BeFalse();
        AzureSpeechCredentialProbe.RegionPattern.IsMatch("").Should().BeFalse();
    }
}
