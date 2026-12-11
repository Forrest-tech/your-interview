using System.Globalization;
using System.Reflection;
using System.Resources;

namespace YourInterview.BuildingBlocks.Localization;

/// <summary>
/// 消息目录:从嵌入的 Messages*.resx 编译产物(.resources)解析文案。
/// 语言用字符串标签(en / zh-CN / fr)而非 CultureInfo:容器运行在 InvariantGlobalization 下,
/// 那里 new CultureInfo("fr") 会抛异常。直接读 .resources 流即可绕开这一点。
/// 回退:请求语言 → en(Messages.resx,即中性资源)→ 键本身。缺键永不抛异常。
/// </summary>
public static class MessageCatalog
{
    public const string English = "en";
    public const string ChineseSimplified = "zh-CN";
    public const string French = "fr";

    public static IReadOnlyList<string> SupportedLanguages { get; } = [English, ChineseSimplified, French];

    private const string Prefix = "YourInterview.BuildingBlocks.Localization.Messages";

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Tables = LoadTables();

    /// <summary>按键解析文案。args 为空时原样返回;否则按 {0}、{1}… 占位符格式化。</summary>
    public static string Resolve(string key, string language, params object?[] args)
    {
        var text = Lookup(key, language) ?? Lookup(key, English) ?? key;
        return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
    }

    /// <summary>按当前请求语言(<see cref="RequestLanguage"/>)解析,供无 DI 的代码(如 AI 客户端)生成面向用户的文案。</summary>
    public static string ForCurrentRequest(string key, params object?[] args) => Resolve(key, RequestLanguage.Value, args);

    /// <summary>取某语言的原始模板(不做占位符格式化),供 FluentValidation 等自带格式化的调用方使用。</summary>
    public static string? Lookup(string key, string language)
    {
        if (Tables.TryGetValue(language, out var table) && table.TryGetValue(key, out var value)) return value;
        return null;
    }

    /// <summary>所有语言的键集合(测试用于完整性校验)。</summary>
    public static IReadOnlySet<string> KeysOf(string language) =>
        Tables.TryGetValue(language, out var table)
            ? new HashSet<string>(table.Keys, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LoadTables()
    {
        var assembly = typeof(MessageCatalog).Assembly;
        var manifest = new Dictionary<string, string>
        {
            [English] = $"{Prefix}.resources",
            [ChineseSimplified] = $"{Prefix}.zh-CN.resources",
            [French] = $"{Prefix}.fr.resources",
        };

        var tables = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (language, resourceName) in manifest)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"缺少嵌入的消息资源 {resourceName}");
            using var reader = new ResourceReader(stream);
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (System.Collections.DictionaryEntry entry in reader)
            {
                if (entry.Key is string k && entry.Value is string v) table[k] = v;
            }
            tables[language] = table;
        }
        return tables;
    }
}
