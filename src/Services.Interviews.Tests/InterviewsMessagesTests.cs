using System.Text.RegularExpressions;
using FluentAssertions;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Localization;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S29:Interviews 服务消息目录(Localization/Messages*.resx)的完整性与错误 code 稳定性。
/// </summary>
public sealed class InterviewsMessagesTests
{
    private static readonly string[] Translations = [MessageCatalog.ChineseSimplified, MessageCatalog.French];

    [Fact]
    public void Resx_EveryKey_ExistsInEnZhAndFr()
    {
        var english = InterviewsMessages.KeysOf(MessageCatalog.English);
        english.Should().NotBeEmpty("Messages.resx 是基准语言,必须有键(也证明嵌入资源能加载)");

        foreach (var language in Translations)
        {
            var keys = InterviewsMessages.KeysOf(language);
            english.Except(keys).Should().BeEmpty($"{language} 缺少译文的键");
            keys.Except(english).Should().BeEmpty($"{language} 有 en 里没有的键");
        }
    }

    [Fact]
    public void Resx_Translations_KeepTheSamePlaceholders_AndAreNotEmpty()
    {
        var placeholder = new Regex(@"\{[A-Za-z0-9]+\}");
        foreach (var key in InterviewsMessages.KeysOf(MessageCatalog.English))
        {
            var en = InterviewsMessages.Lookup(key, MessageCatalog.English)!;
            var expected = placeholder.Matches(en).Select(m => m.Value).OrderBy(x => x).ToArray();
            foreach (var language in Translations)
            {
                var text = InterviewsMessages.Lookup(key, language);
                text.Should().NotBeNullOrWhiteSpace($"{language}:{key}");
                placeholder.Matches(text!).Select(m => m.Value).OrderBy(x => x).Should()
                    .Equal(expected, $"{language}:{key} 的占位符必须与 en 一致");
            }
        }
    }

    [Fact]
    public void Get_FollowsRequestLanguage_AndFallsBackToEnglishThenKey()
    {
        RequestLanguage.Value = MessageCatalog.French;
        InterviewsMessages.Get("interviews.entry.notFound").Should().Be("Entrée d’entretien introuvable.");
        InterviewsMessages.Get("interviews.rounds.rangeTooLong", 92).Should().Be("La période ne peut pas dépasser 92 jours.");
        InterviewsMessages.Get("interviews.no.such.key").Should().Be("interviews.no.such.key");

        RequestLanguage.Value = MessageCatalog.ChineseSimplified;
        InterviewsMessages.Get("interviews.entry.notFound").Should().Be("面试条目不存在");
    }

    [Fact]
    public void Errors_KeepHistoricalCodes_WhileDetailIsLocalized()
    {
        RequestLanguage.Value = MessageCatalog.French;

        var entry = InterviewsErrors.EntryNotFound();
        entry.Code.Should().Be("面试条目.NotFound");
        entry.Type.Should().Be(ErrorType.NotFound);
        entry.Description.Should().Be("Entrée d’entretien introuvable.");

        InterviewsErrors.AssetNotFound().Code.Should().Be("材料.NotFound");
        InterviewsErrors.RoundNotFound().Code.Should().Be("轮次.NotFound");
        InterviewsErrors.NotFound("AssetAudio", "interviews.audio.fileMissing").Code.Should().Be("AssetAudio.NotFound");
        InterviewsErrors.Unauthorized("interviews.mailbox.connectionExpired").Code.Should().Be("Auth.Unauthorized");
    }

    [Fact]
    public void DomainException_LocalizesMessage_ButNotFoundCodeUsesLegacyText()
    {
        RequestLanguage.Value = MessageCatalog.French;
        var e = new InterviewEntry(Guid.NewGuid(), "Acme", "Dev");

        var act = () => e.RemoveRound(Guid.NewGuid());
        var ex = act.Should().Throw<InvalidOperationException>().Which;
        ex.Message.Should().Be("Tour introuvable.");

        var error = InterviewsErrors.NotFoundFrom(ex);
        error.Code.Should().Be("轮次不存在.NotFound", "历史 code 由中文异常文本派生,迁移后必须不变");
        error.Description.Should().Be("Tour introuvable.");
    }
}
