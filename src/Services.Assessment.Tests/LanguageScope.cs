using YourInterview.BuildingBlocks.Localization;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>S29:临时把请求语言切到指定值(en / zh-CN / fr),Dispose 时还原。
/// 用于锁定中文定稿文案的既有测试 —— 无请求上下文时默认语言是 en。</summary>
internal sealed class LanguageScope : IDisposable
{
    private readonly string _previous = RequestLanguage.Value;

    public LanguageScope(string language) => RequestLanguage.Value = language;

    public void Dispose() => RequestLanguage.Value = _previous;
}
