using System.Text.RegularExpressions;

namespace YourInterview.Services.Jobs.Application;

/// <summary>
/// S24:面试上下文的纯规则(无 IO,便于单测)。
/// 链接候选顺序:投递来源页 → 公司官网 → JD 正文里的 URL;规范化后去重,最多 5 条。
/// </summary>
public static class InterviewContextRules
{
    public const int MaxLinks = 5;
    public const int MaxLinkTextChars = 8000;

    private static readonly Regex UrlInText = new(
        @"https?://[^\s<>""'\])]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>从 JD 正文提取 URL(去掉句末标点)。</summary>
    public static IReadOnlyList<string> ExtractUrls(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        return UrlInText.Matches(text)
            .Select(m => m.Value.TrimEnd('.', ',', ';', ':', '!', '?'))
            .ToList();
    }

    /// <summary>候选链接:来源页、官网、JD URL,规范化 + 去重 + 上限 5。</summary>
    public static IReadOnlyList<string> CollectCandidates(string? jdSourceUrl, string? companyWebsite, string? jdText)
    {
        var raw = new List<string?> { jdSourceUrl, companyWebsite };
        raw.AddRange(ExtractUrls(jdText));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var r in raw)
        {
            var normalized = NormalizeHttpUrl(r);
            if (normalized is null || !seen.Add(normalized)) continue;
            result.Add(normalized);
            if (result.Count >= MaxLinks) break;
        }
        return result;
    }

    /// <summary>只接受 http/https;无协议的裸域名补 https://;去掉 fragment。非法返回 null。</summary>
    public static string? NormalizeHttpUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal)) trimmed = "https://" + trimmed;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrEmpty(uri.Host)) return null;
        return uri.GetLeftPart(UriPartial.Query);
    }

    public static string Truncate(string? text, int max = MaxLinkTextChars)
        => string.IsNullOrEmpty(text) ? string.Empty : text.Length > max ? text[..max] : text;
}
