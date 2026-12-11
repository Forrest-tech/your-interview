using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.Services.AiGateway.Application;
using YourInterview.Services.AiGateway.Localization;

namespace YourInterview.Services.AiGateway.Tests;

/// <summary>S29:AiGateway 服务消息目录 —— resx 完整性、占位符一致、校验文案与错误描述随请求语言切换。</summary>
public sealed class AiGatewayLocalizationTests
{
    [Fact]
    public void Resx_AllLanguagesHaveTheSameKeys_NoEmptyValues_PlaceholdersMatch()
    {
        var en = AiGatewayMessages.KeysOf(MessageCatalog.English);
        en.Should().NotBeEmpty();
        en.Should().OnlyContain(k => k.StartsWith("aiGateway."));
        var placeholder = new Regex(@"\{(\d+|MaxLength)(:[^}]*)?\}");
        foreach (var language in new[] { MessageCatalog.ChineseSimplified, MessageCatalog.French })
        {
            var other = AiGatewayMessages.KeysOf(language);
            en.Except(other).Should().BeEmpty($"{language} 缺少译文的键");
            other.Except(en).Should().BeEmpty($"{language} 有多余键");
            foreach (var key in en)
            {
                var text = AiGatewayMessages.Lookup(key, language);
                text.Should().NotBeNullOrWhiteSpace();
                placeholder.Matches(text!).Select(m => m.Value).OrderBy(x => x).Should()
                    .Equal(placeholder.Matches(AiGatewayMessages.Lookup(key, MessageCatalog.English)!).Select(m => m.Value).OrderBy(x => x));
            }
        }
    }

    [Theory]
    [InlineData("en", "Model name cannot be empty.")]
    [InlineData("zh-CN", "模型名不能为空。")]
    [InlineData("fr", "Le nom du modèle ne peut pas être vide.")]
    public void SaveAiSettingValidator_FollowsLanguage(string language, string expected)
    {
        using var _ = new LanguageScope(language);
        var cmd = new SaveAiSettingCommand(Guid.NewGuid(), "openai-compatible", "k", null, "", null, null, null);
        new SaveAiSettingCommandValidator().Validate(cmd).Errors
            .Single(e => e.PropertyName == nameof(SaveAiSettingCommand.Model)).ErrorMessage.Should().Be(expected);
    }

    [Fact]
    public void MaxLengthPlaceholder_IsFilledByFluentValidation()
    {
        using var _ = new LanguageScope("fr");
        var cmd = new SaveAiSettingCommand(Guid.NewGuid(), "openai-compatible", "k", null, new string('m', 201), null, null, null);
        new SaveAiSettingCommandValidator().Validate(cmd).Errors.Single().ErrorMessage
            .Should().Be("Le nom du modèle ne peut pas dépasser 200 caractères.");
    }

    [Fact]
    public void CredentialRules_FollowLanguage_CodeUnchanged()
    {
        using (new LanguageScope("fr"))
        {
            var e = AiGatewayMessages.Validation("Speech.KeyEmpty", "aiGateway.speech.keyRequired");
            e.Code.Should().Be("Speech.KeyEmpty");
            e.Description.Should().Be("La clé ne peut pas être vide.");
        }
        using (new LanguageScope("zh-CN"))
            AiGatewayMessages.Get("aiGateway.speech.keyRequired").Should().Be("密钥不能为空。");
    }
}
