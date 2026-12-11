using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;

namespace YourInterview.BuildingBlocks.Email;

/// <summary>渲染结果:主题 + HTML 正文 + 纯文本正文。</summary>
public sealed record RenderedEmail(string Subject, string Html, string Text);

public interface IEmailTemplateRenderer
{
    RenderedEmail Render(string template, string culture, IReadOnlyDictionary<string, string> values);
}

/// <summary>
/// 邮件模板渲染器。模板是嵌入资源 Templates/{template}-{culture}.html 与 .txt
/// (文件名用连字符而非点号:点号后的 "en"/"fr"/"zh" 会被 MSBuild 当成资源文化后缀,
/// 三种语言会被合并成同一个清单名,嵌入资源缺失):
///   · 占位符写作 {{Name}};缺少取值直接抛错(宁可发送失败进重试,也不发出带空洞的邮件);
///   · HTML 部分的取值做 HTML 编码(防注入);纯文本与主题原样替换;
///   · 文化回落:zh/en/fr 之外一律按 en;某模板缺少该语言版本时回落 en。
/// 纯文本模板的第一行形如 "Subject: ..." 作为邮件主题,其后的正文为纯文本部分。
/// </summary>
public sealed partial class EmailTemplateRenderer : IEmailTemplateRenderer
{
    private static readonly Assembly Asm = typeof(EmailTemplateRenderer).Assembly;
    private static readonly ConcurrentDictionary<string, string> Cache = new();

    public RenderedEmail Render(string template, string culture, IReadOnlyDictionary<string, string> values)
    {
        var lang = ResolveCulture(template, culture);
        var html = Load(template, lang, "html");
        var text = Load(template, lang, "txt");

        var textLines = text.Replace("\r\n", "\n").Split('\n');
        var subjectLine = textLines[0];
        if (!subjectLine.StartsWith("Subject:", StringComparison.Ordinal))
            throw new InvalidOperationException($"模板 {template}.{lang}.txt 第一行必须是 Subject: 开头");
        var subject = Substitute(subjectLine["Subject:".Length..].Trim(), values, encode: false);
        var body = string.Join('\n', textLines.Skip(1)).TrimStart('\n');

        return new RenderedEmail(
            subject,
            Substitute(html, values, encode: true),
            Substitute(body, values, encode: false));
    }

    /// <summary>把请求的文化映射到实际存在模板的语言(zh/en/fr,否则 en)。</summary>
    public static string ResolveCulture(string template, string? culture)
    {
        var requested = (culture ?? string.Empty).Trim().ToLowerInvariant();
        var lang = requested.Length >= 2 ? requested[..2] : "en";
        if (lang is not ("zh" or "en" or "fr")) lang = "en";
        return HasTemplate(template, lang) ? lang : "en";
    }

    private static bool HasTemplate(string template, string lang)
        => Asm.GetManifestResourceNames().Contains(ResourceName(template, lang, "html"));

    private static string ResourceName(string template, string lang, string ext)
        => $"Templates/{template}-{lang}.{ext}";

    private static string Load(string template, string lang, string ext)
    {
        var key = ResourceName(template, lang, ext);
        return Cache.GetOrAdd(key, _ =>
        {
            using var stream = Asm.GetManifestResourceStream(key)
                ?? throw new InvalidOperationException($"邮件模板资源不存在: {key}");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        });
    }

    private static string Substitute(string source, IReadOnlyDictionary<string, string> values, bool encode)
        => Placeholder().Replace(source, m =>
        {
            var name = m.Groups[1].Value;
            if (!values.TryGetValue(name, out var v))
                throw new InvalidOperationException($"邮件模板缺少取值: {name}");
            return encode ? WebUtility.HtmlEncode(v) : v;
        });

    [GeneratedRegex(@"\{\{\s*([A-Za-z0-9_]+)\s*\}\}")]
    private static partial Regex Placeholder();
}
