using System.Globalization;
using System.Resources;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Results;

namespace YourInterview.Services.Assessment.Localization;

/// <summary>
/// S29:Assessment 服务专属消息目录(本目录下 Messages*.resx,键前缀 assessment.)。
/// BuildingBlocks 的 <see cref="MessageCatalog"/> 只读它自己程序集的资源,所以服务键在这里解析:
/// 错误在创建时(请求内,<see cref="RequestLanguage"/> 已由中间件设定)就按请求语言渲染进 Description,
/// 不设 MessageKey —— ToProblemDetails 原样输出,不会去共享目录里找不存在的服务键。
/// 回退顺序:请求语言 → en → 共享目录(同一键)→ 键本身。缺键永不抛异常。
/// 资源以固定 LogicalName 嵌入且 WithCulture=false(见 csproj),ICU 构建也不会拆出卫星程序集。
/// 注意:LLM 提示词、日志、词典内容不走这里(见 evidence/S29-assessment-inventory.md)。
/// </summary>
public static class AssessmentMessages
{
    private const string Prefix = "YourInterview.Services.Assessment.Localization.Messages";

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Tables = LoadTables();

    /// <summary>按当前请求语言解析。</summary>
    public static string Get(string key, params object?[] args) => Resolve(key, RequestLanguage.Value, args);

    /// <summary>按指定语言解析(en / zh-CN / fr)。</summary>
    public static string Resolve(string key, string language, params object?[] args)
    {
        var text = Lookup(key, language) ?? Lookup(key, MessageCatalog.English);
        if (text is null) return MessageCatalog.Resolve(key, language, args);
        return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
    }

    /// <summary>按请求语言渲染的错误。code 不变,detail(Description)随 Accept-Language。</summary>
    public static Error Failure(string code, ErrorType type, string key, params object?[] args) =>
        new(code, Get(key, args), type);

    /// <summary>校验类错误(400)。</summary>
    public static Error Validation(string code, string key, params object?[] args) =>
        Failure(code, ErrorType.Validation, key, args);

    /// <summary>
    /// 资源不存在(404)。<paramref name="legacyWhat"/> 是历史上传给 <c>Error.NotFound(what)</c> 的实参
    /// (如 "模拟练习"、"category"),code 仍是 <c>{legacyWhat}.NotFound</c>,保持稳定。
    /// </summary>
    public static Error NotFound(string legacyWhat, string key) =>
        Failure($"{legacyWhat}.NotFound", ErrorType.NotFound, key);

    public static string? Lookup(string key, string language) =>
        Tables.TryGetValue(language, out var table) && table.TryGetValue(key, out var value) ? value : null;

    /// <summary>某语言的全部键(完整性测试用)。</summary>
    public static IReadOnlySet<string> KeysOf(string language) =>
        Tables.TryGetValue(language, out var table)
            ? new HashSet<string>(table.Keys, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LoadTables()
    {
        var assembly = typeof(AssessmentMessages).Assembly;
        var manifest = new Dictionary<string, string>
        {
            [MessageCatalog.English] = $"{Prefix}.resources",
            [MessageCatalog.ChineseSimplified] = $"{Prefix}.zh-CN.resources",
            [MessageCatalog.French] = $"{Prefix}.fr.resources",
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
