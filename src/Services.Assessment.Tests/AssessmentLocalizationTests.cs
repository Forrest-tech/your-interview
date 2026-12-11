using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Localization;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S29:Assessment 服务消息目录 —— resx 完整性(三语键集一致、无空值、占位符一致)、
/// 按请求语言渲染错误(code 不变)、FluentValidation 自定义文案与领域异常文案随语言切换。
/// </summary>
public sealed class AssessmentLocalizationTests
{
    private static readonly string[] Languages =
        [MessageCatalog.English, MessageCatalog.ChineseSimplified, MessageCatalog.French];

    [Fact]
    public void Resx_AllLanguagesHaveTheSameKeys()
    {
        var en = AssessmentMessages.KeysOf(MessageCatalog.English);
        en.Should().NotBeEmpty("Messages.resx 是基准语言,必须有键");
        en.Should().OnlyContain(k => k.StartsWith("assessment."), "服务键统一以 assessment. 为前缀");

        foreach (var language in new[] { MessageCatalog.ChineseSimplified, MessageCatalog.French })
        {
            var other = AssessmentMessages.KeysOf(language);
            en.Except(other).Should().BeEmpty($"{language} 缺少译文的键");
            other.Except(en).Should().BeEmpty($"{language} 有 en 中不存在的多余键");
        }
    }

    [Fact]
    public void Resx_NoEmptyValues_AndPlaceholdersMatchAcrossLanguages()
    {
        var placeholder = new Regex(@"\{(\d+|MaxLength)(:[^}]*)?\}");
        foreach (var key in AssessmentMessages.KeysOf(MessageCatalog.English))
        {
            var sets = Languages.Select(l =>
            {
                var text = AssessmentMessages.Lookup(key, l);
                text.Should().NotBeNullOrWhiteSpace($"{key} 在 {l} 下不能为空");
                return placeholder.Matches(text!).Select(m => m.Groups[1].Value).OrderBy(x => x).ToArray();
            }).ToArray();
            sets[1].Should().Equal(sets[0], $"{key} 的 zh-CN 占位符应与 en 一致");
            sets[2].Should().Equal(sets[0], $"{key} 的 fr 占位符应与 en 一致");
        }
    }

    [Theory]
    [InlineData("en", "Mock session not found.")]
    [InlineData("zh-CN", "模拟练习不存在")]
    [InlineData("fr", "Session de simulation introuvable.")]
    public void NotFound_KeepsLegacyCode_DetailFollowsLanguage(string language, string expected)
    {
        using var _ = new LanguageScope(language);
        var error = AssessmentMessages.NotFound("模拟练习", "assessment.notFound.session");
        error.Code.Should().Be("模拟练习.NotFound", "code 沿用 Error.NotFound(\"模拟练习\") 的历史值");
        error.Type.Should().Be(ErrorType.NotFound);
        error.Description.Should().Be(expected);
        error.MessageKey.Should().BeNull("服务键不挂 MessageKey,ToProblemDetails 直接输出已渲染的 Description");
    }

    [Fact]
    public void Arguments_AreFormatted()
    {
        using var _ = new LanguageScope("fr");
        AssessmentMessages.Validation("category.duplicate", "assessment.category.duplicate", "Travail")
            .Description.Should().Be("La catégorie « Travail » existe déjà.");
    }

    [Fact]
    public void UnknownLanguage_FallsBackToEnglish_MissingKey_ReturnsKey()
    {
        AssessmentMessages.Resolve("assessment.notFound.recording", "de").Should().Be("Recording not found.");
        AssessmentMessages.Resolve("assessment.no.such.key", "fr").Should().Be("assessment.no.such.key");
    }

    [Fact]
    public void FluentValidation_CustomMessage_FollowsLanguage()
    {
        var cmd = new SaveMaterialTreeCommand(Guid.NewGuid(),
            [new MaterialNodeIn(null, new string('n', 301), false, null, 0, true, null)]);

        using (new LanguageScope("fr"))
            new SaveMaterialTreeCommandValidator().Validate(cmd).Errors.Single().ErrorMessage
                .Should().Be("Le nom du support ne peut pas dépasser 300 caractères.");
        using (new LanguageScope("en"))
            new SaveMaterialTreeCommandValidator().Validate(cmd).Errors.Single().ErrorMessage
                .Should().Be("Material names cannot exceed 300 characters.");
    }

    [Fact]
    public void DomainRuleMessage_SurfacedViaHandler_FollowsLanguage()
    {
        // AddQuestions 处理器把 InvalidOperationException.Message 透传为 Error.Validation 的描述
        var s = new MockSession(Guid.NewGuid(), "t", SessionMode.FullLoop, null, null, targetQuestionCount: 1);
        s.AddQuestion("q1", QuestionType.Technical, null, 1);

        using var _ = new LanguageScope("fr");
        var act = () => s.AddQuestion("q2", QuestionType.Technical, null, 1);
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Cette session compte déjà ses 1 questions.");
    }

    [Fact]
    public void FixedProblemWording_FollowsLanguage()
    {
        using var _ = new LanguageScope("fr");
        SpeechAiFailure.For(SpeechAiFailure.Kind.Synthesis).Title.Should().Be("Échec de la synthèse vocale");
        MockAiFailure.ScoringFailedProblem.Title.Should().Be("Échec de l’évaluation par l’IA");
    }
}
