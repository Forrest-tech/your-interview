using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http.HttpResults;
using Xunit;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Web;

namespace YourInterview.BuildingBlocks.Tests;

/// <summary>
/// S29 本地化基座:resx 完整性、缺键回退 en、Accept-Language 解析、ProblemDetails 按请求语言输出 detail、
/// FluentValidation 内置文案随请求语言切换。
/// </summary>
public class MessageLocalizationTests
{
    /// <summary>临时把请求语言切到指定值,Dispose 时还原。</summary>
    private sealed class LanguageScope : IDisposable
    {
        private readonly string _previous = RequestLanguage.Value;

        public LanguageScope(string language) => RequestLanguage.Value = language;

        public void Dispose() => RequestLanguage.Value = _previous;
    }

    [Fact]
    public void Resx_EveryEnglishKey_HasTranslationInZhAndFr()
    {
        var englishKeys = MessageCatalog.KeysOf(MessageCatalog.English);
        englishKeys.Should().NotBeEmpty("Messages.resx 是基准语言,必须有键");

        foreach (var language in new[] { MessageCatalog.ChineseSimplified, MessageCatalog.French })
        {
            var missing = englishKeys.Except(MessageCatalog.KeysOf(language)).ToArray();
            missing.Should().BeEmpty($"{language} 缺少译文的键");
        }
    }

    [Theory]
    [InlineData(MessageKeys.AuthUnauthorized, "zh-CN", "未认证")]
    [InlineData(MessageKeys.AuthUnauthorized, "fr", "Non authentifié")]
    [InlineData(MessageKeys.AuthUnauthorized, "en", "Not authenticated")]
    [InlineData(MessageKeys.CommonUpstreamTimeout, "fr", "Le service en amont n’a pas répondu à temps. Veuillez réessayer plus tard.")]
    public void Resolve_ReturnsTextForRequestedLanguage(string key, string language, string expected)
    {
        MessageCatalog.Resolve(key, language).Should().Be(expected);
    }

    [Fact]
    public void Resolve_UnknownLanguage_FallsBackToEnglish()
    {
        MessageCatalog.Resolve(MessageKeys.AuthForbidden, "de").Should().Be("Insufficient permissions");
    }

    [Fact]
    public void Resolve_MissingKey_ReturnsKeyItself()
    {
        MessageCatalog.Resolve("no.such.key", "fr").Should().Be("no.such.key");
    }

    [Theory]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("de-DE,de;q=0.9", "en")]
    [InlineData("fr-CA,fr;q=0.9,en;q=0.8", "fr")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh-TW,zh;q=0.9", "zh-CN")]
    [InlineData("en;q=0.5,fr;q=0.9", "fr")]
    [InlineData("*", "en")]
    public void RequestLanguage_Resolve_MapsAcceptLanguageToSupportedLanguage(string? header, string expected)
    {
        RequestLanguage.Resolve(header).Should().Be(expected);
    }

    [Fact]
    public void ToProblemDetails_SameError_DetailFollowsRequestLanguage()
    {
        var error = Error.Unauthorized();

        string DetailIn(string language)
        {
            using var _ = new LanguageScope(language);
            var result = Result.Failure(error).ToProblemDetails();
            return ((ProblemHttpResult)result).ProblemDetails.Detail!;
        }

        DetailIn("en").Should().Be("Not authenticated");
        DetailIn("zh-CN").Should().Be("未认证");
        DetailIn("fr").Should().Be("Non authentifié");
    }

    [Fact]
    public void ToProblemDetails_KeepsCode_StableAcrossLanguages()
    {
        using var _ = new LanguageScope("fr");
        var pd = ((ProblemHttpResult)Result.Failure(Error.Forbidden()).ToProblemDetails()).ProblemDetails;

        pd.Extensions["code"].Should().Be("Auth.Forbidden");
        pd.Detail.Should().Be("Autorisations insuffisantes");
    }

    [Fact]
    public void ToProblemDetails_LegacyChineseDescription_PassesThroughUnchanged()
    {
        using var _ = new LanguageScope("fr");
        var pd = ((ProblemHttpResult)Result.Failure(Error.Validation("X.Y", "旧的中文描述")).ToProblemDetails()).ProblemDetails;

        pd.Detail.Should().Be("旧的中文描述");
    }

    [Fact]
    public void FluentValidation_BuiltInMessage_FollowsRequestLanguage()
    {
        LocalizationSetup.AddYourInterviewLocalization(new ServiceCollection());
        var validator = new InlineValidator<Sample>();
        validator.RuleFor(x => x.Name).NotEmpty();
        var sample = new Sample { Name = "" };

        string MessageIn(string language)
        {
            using var _ = new LanguageScope(language);
            return validator.Validate(sample).Errors.Single().ErrorMessage;
        }

        MessageIn("en").Should().Be("'Name' must not be empty.");
        MessageIn("fr").Should().Be("'Name' ne doit pas être vide.");
        MessageIn("zh-CN").Should().Be("'Name' 不能为空。");
    }

    [Fact]
    public void FluentValidation_MaximumLength_FollowsRequestLanguage()
    {
        LocalizationSetup.AddYourInterviewLocalization(new ServiceCollection());
        var validator = new InlineValidator<Sample>();
        validator.RuleFor(x => x.Name).MaximumLength(3);
        var sample = new Sample { Name = "abcdef" };

        using (var _ = new LanguageScope("fr"))
        {
            validator.Validate(sample).Errors.Single().ErrorMessage
                .Should().StartWith("La longueur de 'Name' doit être de 3 caractères maximum.");
        }
    }

    private sealed class Sample
    {
        public string Name { get; set; } = "";
    }
}
