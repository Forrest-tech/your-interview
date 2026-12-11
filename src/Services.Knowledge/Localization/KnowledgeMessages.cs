using System.Globalization;
using System.Resources;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Results;

namespace YourInterview.Services.Knowledge.Localization;

/// <summary>
/// S29:Knowledge 服务自己的消息目录(Localization/Messages*.resx,en 为中性资源)。
/// 与 BuildingBlocks 的 <see cref="MessageCatalog"/> 同口径:按 <see cref="RequestLanguage"/>
/// (en / zh-CN / fr)直接读嵌入的 .resources 流,不依赖 CultureInfo(容器是 InvariantGlobalization)。
/// 回退:请求语言 → en → 键本身,缺键永不抛异常。
/// 为什么在创建错误时就解析成文本而不是挂 MessageKey:BuildingBlocks 的
/// ToProblemDetails 只认 BuildingBlocks 目录里的键,服务键挂上去会原样吐出键名。
/// 错误在请求的异步流里创建(RequestLanguage 是 AsyncLocal),因此此处解析的语言即请求语言。
/// </summary>
public static class KnowledgeMessages
{
    private const string Prefix = "YourInterview.Services.Knowledge.Localization.Messages";

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Tables = LoadTables();

    /// <summary>按当前请求语言取文案;args 按 {0}、{1}… 格式化。</summary>
    public static string Get(string key, params object?[] args) => Resolve(key, RequestLanguage.Value, args);

    public static string Resolve(string key, string language, params object?[] args)
    {
        var text = Lookup(key, language) ?? Lookup(key, MessageCatalog.English) ?? key;
        return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
    }

    public static string? Lookup(string key, string language) =>
        Tables.TryGetValue(language, out var table) && table.TryGetValue(key, out var value) ? value : null;

    /// <summary>某语言的全部键(resx 完整性测试用)。</summary>
    public static IReadOnlySet<string> KeysOf(string language) =>
        Tables.TryGetValue(language, out var table)
            ? new HashSet<string>(table.Keys, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LoadTables()
    {
        var assembly = typeof(KnowledgeMessages).Assembly;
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

/// <summary>
/// S29:本服务的本地化错误工厂。<c>code</c> 一律沿用历史值(前端与测试按 code 判断),
/// 只有 description(ProblemDetails.detail)随请求语言变化。
/// </summary>
public static class KnowledgeErrors
{
    /// <summary>
    /// 历史上 <c>Error.NotFound("知识点")</c> 产生 code <c>知识点.NotFound</c>;
    /// legacyWhat 保留原中文名以保持 code 不变。
    /// </summary>
    public static Error NotFound(string legacyWhat, string key, params object?[] args) =>
        new($"{legacyWhat}.NotFound", KnowledgeMessages.Get(key, args), ErrorType.NotFound);

    public static Error ItemNotFound() => NotFound("知识点", "knowledge.item.notFound");
    public static Error CategoryNotFound() => NotFound("分类", "knowledge.category.notFound");
    /// <summary>S19:卡片指定的 categoryId 不存在或不属于当前用户(400,不泄露存在性)。</summary>
    public static Error CategoryInvalid() =>
        new("Category.Invalid", KnowledgeMessages.Get("knowledge.card.categoryInvalid"), ErrorType.Validation);

    public static Error Validation(string code, string key, params object?[] args) =>
        new(code, KnowledgeMessages.Get(key, args), ErrorType.Validation);

    public static Error Conflict(string code, string key, params object?[] args) =>
        new(code, KnowledgeMessages.Get(key, args), ErrorType.Conflict);

    public static Error Failure(string code, string key, params object?[] args) =>
        new(code, KnowledgeMessages.Get(key, args), ErrorType.Failure);

    public static Error Unexpected(string key, params object?[] args) =>
        new("Server.Unexpected", KnowledgeMessages.Get(key, args), ErrorType.Unexpected);

    public static Error Unauthorized(string key, params object?[] args) =>
        new("Auth.Unauthorized", KnowledgeMessages.Get(key, args), ErrorType.Unauthorized);
}
