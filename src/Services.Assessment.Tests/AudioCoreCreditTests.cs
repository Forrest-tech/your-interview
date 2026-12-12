using System.Text.Json;
using Xunit;
using YourInterview.Services.Assessment.Infrastructure.Dictionary;
using static YourInterview.Services.Assessment.Tests.DictionaryTestHarness;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S25 回归：核心包（manifest）命中的真人录音必须带上署名。
/// 旧实现用核心 key（如 c000001）去 audio-index 的 Mp3FileName 里反查，永远查不到，核心命中的录音无署名。
/// 现在署名直接取自核心包 manifest 的 file/license/artist。
/// </summary>
public class AudioCoreCreditTests
{
    [Fact]
    public void CoreHit_CarriesManifestCredit_OnMainSurface()
    {
        var root = Path.Combine(Path.GetTempPath(), "core-credit-" + Guid.NewGuid().ToString("N"));
        var coreDir = Path.Combine(root, "audio-core");
        Directory.CreateDirectory(coreDir);
        File.WriteAllText(Path.Combine(coreDir, "audio-core-manifest.json"), JsonSerializer.Serialize(new
        {
            files = new[]
            {
                new
                {
                    key = "c000001", word = "zorblax", accent = "us", file = "En-us-zorblax.ogg",
                    storedAs = "c000001.mp3", license = "CC BY-SA 3.0", artist = "Dvortygirl",
                },
            },
        }));

        var options = new DictionaryOptions { AudioCoreDir = coreDir, AudioCacheDir = Path.Combine(root, "cache") };
        var open = BuildOpenStore(EcdictTsv(EcRow("zorblax", "", "synthetic thing", "合成物", "")), WordNetJsonl());
        var oxford = new OxfordPackStore(null);
        var audio = new AudioResolver(new Lazy<OpenLayerStore>(() => open), oxford, options,
            new StubHttpClientFactory(StubHttpHandler.Failure()), TimeProvider.System);
        var svc = new DictionaryService(new Lazy<OpenLayerStore>(() => open), oxford, audio, options,
            TimeProvider.System);

        var opt = svc.ResolveAudio("zorblax", "zorblax", "us");

        Assert.Equal("commons", opt.Kind);
        Assert.Equal("c000001", opt.Key);
        Assert.Equal("CC BY-SA 3.0", opt.License);
        Assert.Equal("Dvortygirl", opt.Artist);
        Assert.Equal("En-us-zorblax.ogg", opt.SourceFile);
        Assert.Equal("https://commons.wikimedia.org/wiki/File:En-us-zorblax.ogg", opt.SourcePageUrl);
    }

    [Fact]
    public void CoreKeyWithoutManifestCredit_GivesKeyOnly_NoInventedCredit()
    {
        var root = Path.Combine(Path.GetTempPath(), "core-nocredit-" + Guid.NewGuid().ToString("N"));
        var coreDir = Path.Combine(root, "audio-core");
        Directory.CreateDirectory(coreDir);
        File.WriteAllText(Path.Combine(coreDir, "audio-core-manifest.json"), JsonSerializer.Serialize(new
        {
            files = new[] { new { key = "c000002", word = "zorblax", accent = "us", storedAs = "c000002.mp3" } },
        }));

        var options = new DictionaryOptions { AudioCoreDir = coreDir, AudioCacheDir = Path.Combine(root, "cache") };
        var open = BuildOpenStore(EcdictTsv(EcRow("zorblax", "", "synthetic thing", "合成物", "")), WordNetJsonl());
        var oxford = new OxfordPackStore(null);
        var audio = new AudioResolver(new Lazy<OpenLayerStore>(() => open), oxford, options,
            new StubHttpClientFactory(StubHttpHandler.Failure()), TimeProvider.System);
        var svc = new DictionaryService(new Lazy<OpenLayerStore>(() => open), oxford, audio, options,
            TimeProvider.System);

        var opt = svc.ResolveAudio("zorblax", "zorblax", "us");

        Assert.Equal("c000002", opt.Key);
        Assert.Null(opt.License);
        Assert.Null(opt.Artist);
        Assert.Null(opt.SourcePageUrl);
    }
}
