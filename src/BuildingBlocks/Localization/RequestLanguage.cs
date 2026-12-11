namespace YourInterview.BuildingBlocks.Localization;

/// <summary>
/// 当前请求的消息语言(en / zh-CN / fr)。由 <see cref="LocalizationSetup"/> 的中间件从
/// Accept-Language 解析并写入 AsyncLocal,因此 ToProblemDetails、异常处理器、FluentValidation
/// 等不带 HttpContext 的代码也能读到。无请求上下文时为 en。
/// </summary>
public static class RequestLanguage
{
    private static readonly AsyncLocal<string?> Current = new();

    public static string Value
    {
        get => Current.Value ?? MessageCatalog.English;
        set => Current.Value = value;
    }

    /// <summary>
    /// 解析 Accept-Language:按 q 值降序取第一个受支持的语言;zh / zh-* 归 zh-CN;
    /// 无法识别或为空则 en。纯函数,便于单测。
    /// </summary>
    public static string Resolve(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage)) return MessageCatalog.English;

        var candidates = acceptLanguage
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select((entry, index) => ParseEntry(entry, index))
            .Where(c => c.Tag is not null)
            .OrderByDescending(c => c.Quality)
            .ThenBy(c => c.Index);

        foreach (var c in candidates)
        {
            var mapped = Map(c.Tag!);
            if (mapped is not null) return mapped;
        }
        return MessageCatalog.English;
    }

    private static (string? Tag, double Quality, int Index) ParseEntry(string entry, int index)
    {
        var parts = entry.Split(';', 2, StringSplitOptions.TrimEntries);
        var tag = parts[0].Trim().ToLowerInvariant();
        var quality = 1.0;
        if (parts.Length == 2 && parts[1].StartsWith("q=", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(parts[1][2..], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var q))
        {
            quality = q;
        }
        return (tag.Length == 0 || tag == "*" ? null : tag, quality, index);
    }

    private static string? Map(string tag)
    {
        if (tag == "zh" || tag.StartsWith("zh-", StringComparison.Ordinal)) return MessageCatalog.ChineseSimplified;
        if (tag == "fr" || tag.StartsWith("fr-", StringComparison.Ordinal)) return MessageCatalog.French;
        if (tag == "en" || tag.StartsWith("en-", StringComparison.Ordinal)) return MessageCatalog.English;
        return null;
    }
}
