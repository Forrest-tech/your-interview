using System.Reflection;

namespace YourInterview.BuildingBlocks.Behaviors;

/// <summary>
/// 日志脱敏:把请求对象转成可记录的字典,名字含敏感词的属性值替换为 ***。
/// 只处理顶层属性;嵌套对象的敏感字段不在本方法范围内(调用方应避免把嵌套密钥放进请求)。
/// </summary>
public static class RequestRedactor
{
    private static readonly string[] SensitiveWords =
    [
        "password", "token", "secret", "key", "credential", "authorization", "cookie", "code",
    ];

    public static IReadOnlyDictionary<string, object?> Redact(object request)
    {
        var result = new Dictionary<string, object?>();
        foreach (var p in request.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
            result[p.Name] = IsSensitive(p.Name) ? "***" : p.GetValue(request);
        }
        return result;
    }

    internal static bool IsSensitive(string name)
        => SensitiveWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
}
