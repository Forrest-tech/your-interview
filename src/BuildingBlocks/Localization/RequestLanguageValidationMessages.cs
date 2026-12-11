using System.Globalization;
using FluentValidation.Resources;

namespace YourInterview.BuildingBlocks.Localization;

/// <summary>
/// FluentValidation 的语言管理器:若当前请求语言在 Messages*.resx 里有 fv.&lt;ErrorCode&gt; 模板,
/// 返回该语言模板;否则回落 FluentValidation 自带英文模板。
/// 模板中的 {PropertyName} 等占位符仍由 FluentValidation 自己替换。
/// </summary>
public sealed class RequestLanguageValidationMessages : LanguageManager
{
    public override string GetString(string key, CultureInfo? culture = null)
    {
        var localized = MessageCatalog.Lookup("fv." + key, RequestLanguage.Value);
        return localized ?? base.GetString(key, culture);
    }
}
