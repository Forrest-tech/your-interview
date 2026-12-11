using FluentAssertions;
using YourInterview.Services.Assessment.Infrastructure.Dictionary;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S25 署名规整：作者串单行化、截断 200 字符、Commons 页面 URL 转义、许可证修整。纯函数，无 I/O。
/// </summary>
public class AudioCreditTests
{
    [Fact]
    public void NormalizeArtist_CollapsesLineBreaksToSingleLine()
        => AudioCredit.NormalizeArtist("Speaker: X\nRecorder: Y").Should().Be("Speaker: X Recorder: Y");

    [Fact]
    public void NormalizeArtist_HandlesCrLfAndRepeatedWhitespace()
        => AudioCredit.NormalizeArtist("  A\r\n\r\n  B\t\tC  ").Should().Be("A B C");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public void NormalizeArtist_BlankReturnsNull(string? raw)
        => AudioCredit.NormalizeArtist(raw).Should().BeNull();

    [Fact]
    public void NormalizeArtist_TruncatesTo200Characters()
    {
        var raw = new string('a', 500);
        var result = AudioCredit.NormalizeArtist(raw);
        result.Should().NotBeNull();
        result!.Length.Should().Be(AudioCredit.ArtistMaxLength);
    }

    [Fact]
    public void NormalizeArtist_TruncationDoesNotLeaveTrailingSpace()
    {
        var raw = new string('a', 199) + " bbbb";
        var result = AudioCredit.NormalizeArtist(raw);
        result.Should().NotEndWith(" ");
        result!.Length.Should().BeLessThanOrEqualTo(AudioCredit.ArtistMaxLength);
    }

    [Fact]
    public void PageUrl_EscapesFileNameForCommonsPath()
    {
        var url = AudioCredit.PageUrl("En-us-(hello) world's.ogg");
        url.Should().Be("https://commons.wikimedia.org/wiki/File:En-us-%28hello%29%20world%27s.ogg");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void PageUrl_BlankFileReturnsNull(string? file)
        => AudioCredit.PageUrl(file).Should().BeNull();

    [Fact]
    public void NormalizeLicense_TrimsAndKeepsPublicDomainLabel()
    {
        AudioCredit.NormalizeLicense("  CC BY-SA 4.0 ").Should().Be("CC BY-SA 4.0");
        AudioCredit.NormalizeLicense("Public domain").Should().Be("Public domain");
        AudioCredit.NormalizeLicense("   ").Should().BeNull();
    }
}
