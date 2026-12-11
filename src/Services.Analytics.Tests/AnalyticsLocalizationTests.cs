using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.Services.Analytics.Application;
using YourInterview.Services.Analytics.Localization;

namespace YourInterview.Services.Analytics.Tests;

/// <summary>S29:Analytics 服务消息目录 —— resx 完整性、占位符一致、FluentValidation 自定义文案随请求语言切换。</summary>
public sealed class AnalyticsLocalizationTests
{
    [Fact]
    public void Resx_AllLanguagesHaveTheSameKeys_NoEmptyValues()
    {
        var en = AnalyticsMessages.KeysOf(MessageCatalog.English);
        en.Should().NotBeEmpty();
        en.Should().OnlyContain(k => k.StartsWith("analytics."));
        var placeholder = new Regex(@"\{(\d+)(:[^}]*)?\}");
        foreach (var language in new[] { MessageCatalog.ChineseSimplified, MessageCatalog.French })
        {
            var other = AnalyticsMessages.KeysOf(language);
            en.Except(other).Should().BeEmpty($"{language} 缺少译文的键");
            other.Except(en).Should().BeEmpty($"{language} 有多余键");
            foreach (var key in en)
            {
                var text = AnalyticsMessages.Lookup(key, language);
                text.Should().NotBeNullOrWhiteSpace();
                placeholder.Matches(text!).Select(m => m.Value).Should()
                    .BeEquivalentTo(placeholder.Matches(AnalyticsMessages.Lookup(key, MessageCatalog.English)!).Select(m => m.Value));
            }
        }
    }

    [Theory]
    [InlineData("en", "Unknown ability source.")]
    [InlineData("zh-CN", "未知能力来源")]
    [InlineData("fr", "Source de compétence inconnue.")]
    public void RadarValidator_UnknownSource_FollowsLanguage(string language, string expected)
    {
        using var _ = new LanguageScope(language);
        new GetRadarQueryValidator().Validate(new GetRadarQuery(Guid.NewGuid(), "bogus"))
            .Errors.Single().ErrorMessage.Should().Be(expected);
    }

    [Fact]
    public void PipelineNote_FollowsLanguage()
    {
        using (new LanguageScope("zh-CN")) MasteryReconciliation.PipelineNote.Should().Contain("逐日增量");
        using (new LanguageScope("fr")) MasteryReconciliation.PipelineNote.Should().Contain("incréments quotidiens");
    }
}
