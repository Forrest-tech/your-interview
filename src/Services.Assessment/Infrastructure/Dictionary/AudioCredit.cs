using System.Text.RegularExpressions;

namespace YourInterview.Services.Assessment.Infrastructure.Dictionary;

/// <summary>
/// S25：Wikimedia 真人录音的署名规整（纯函数，便于单测）。
/// CC BY-SA 等许可要求逐条署名；这里只负责把上游字符串变成可展示的单行文本与页面链接。
/// </summary>
public static class AudioCredit
{
    public const int ArtistMaxLength = 200;

    /// <summary>
    /// 作者串规整为单行：换行与连续空白折叠为单个空格，去首尾空白，截断至 200 字符。
    /// 例如 "Speaker: X\nRecorder: Y" → "Speaker: X Recorder: Y"。空白输入返回 null。
    /// </summary>
    public static string? NormalizeArtist(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var single = Regex.Replace(raw, @"\s+", " ").Trim();
        if (single.Length == 0) return null;
        return single.Length > ArtistMaxLength ? single[..ArtistMaxLength].TrimEnd() : single;
    }

    /// <summary>许可证名称去首尾空白；空白返回 null（TTS 与牛津音频不走这里）。</summary>
    public static string? NormalizeLicense(string? raw)
        => string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    /// <summary>
    /// Commons 文件页 URL。文件名做 Uri.EscapeDataString，保证空格、括号、撇号等安全落在路径里。
    /// </summary>
    public static string? PageUrl(string? file)
        => string.IsNullOrWhiteSpace(file)
            ? null
            : "https://commons.wikimedia.org/wiki/File:" + Uri.EscapeDataString(file);
}
