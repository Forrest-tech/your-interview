using System.Text.RegularExpressions;
using FluentAssertions;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Knowledge.Localization;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// S29:Knowledge 服务消息目录(Localization/Messages*.resx)的完整性与错误 code 稳定性。
/// </summary>
public sealed class KnowledgeMessagesTests
{
    private static readonly string[] Translations = [MessageCatalog.ChineseSimplified, MessageCatalog.French];

    [Fact]
    public void Resx_EveryKey_ExistsInEnZhAndFr()
    {
        var english = KnowledgeMessages.KeysOf(MessageCatalog.English);
        english.Should().NotBeEmpty("Messages.resx 是基准语言,必须有键(也证明嵌入资源能加载)");

        foreach (var language in Translations)
        {
            var keys = KnowledgeMessages.KeysOf(language);
            english.Except(keys).Should().BeEmpty($"{language} 缺少译文的键");
            keys.Except(english).Should().BeEmpty($"{language} 有 en 里没有的键");
        }
    }

    [Fact]
    public void Resx_Translations_KeepTheSamePlaceholders_AndAreNotEmpty()
    {
        var placeholder = new Regex(@"\{[A-Za-z0-9]+\}");
        foreach (var key in KnowledgeMessages.KeysOf(MessageCatalog.English))
        {
            var en = KnowledgeMessages.Lookup(key, MessageCatalog.English)!;
            var expected = placeholder.Matches(en).Select(m => m.Value).OrderBy(x => x).ToArray();
            foreach (var language in Translations)
            {
                var text = KnowledgeMessages.Lookup(key, language);
                text.Should().NotBeNullOrWhiteSpace($"{language}:{key}");
                placeholder.Matches(text!).Select(m => m.Value).OrderBy(x => x).Should()
                    .Equal(expected, $"{language}:{key} 的占位符必须与 en 一致");
            }
        }
    }

    [Fact]
    public void Errors_KeepHistoricalCodes_WhileDetailFollowsRequestLanguage()
    {
        RequestLanguage.Value = MessageCatalog.French;
        var item = KnowledgeErrors.ItemNotFound();
        item.Code.Should().Be("知识点.NotFound");
        item.Type.Should().Be(ErrorType.NotFound);
        item.Description.Should().Be("Fiche de connaissance introuvable.");
        KnowledgeErrors.CategoryNotFound().Code.Should().Be("分类.NotFound");

        RequestLanguage.Value = MessageCatalog.ChineseSimplified;
        KnowledgeErrors.Conflict("category.exists", "knowledge.category.exists").Description.Should().Be("分类已存在");

        RequestLanguage.Value = MessageCatalog.English;
        KnowledgeMessages.Get("knowledge.no.such.key").Should().Be("knowledge.no.such.key");
    }
}
