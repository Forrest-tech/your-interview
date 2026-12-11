using FluentAssertions;
using YourInterview.BuildingBlocks.Email;
using Xunit;

namespace YourInterview.BuildingBlocks.Tests;

/// <summary>
/// S15 轮次提醒邮件模板(round-reminder,zh/en/fr):渲染所需的全部占位符齐全,
/// 主题含公司与阶段,正文含本地开场时间与深链;缺取值即抛错(不发出带空洞的邮件)。
/// </summary>
public sealed class RoundReminderTemplateTests
{
    private static readonly IReadOnlyDictionary<string, string> Values = new Dictionary<string, string>
    {
        ["DisplayName"] = "Ada <Lovelace>",
        ["Company"] = "Acme & Co",
        ["Role"] = "Backend Engineer",
        ["Stage"] = "Technical",
        ["StartsAt"] = "2026-12-11 10:00 (Asia/Shanghai)",
        ["LeadTime"] = "in 1 day",
        ["ReviewUrl"] = "https://app.test.local/playbook/11111111-2222-3333-4444-555555555555"
    };

    [Theory]
    [InlineData("en")]
    [InlineData("zh")]
    [InlineData("fr")]
    public void Renders_every_language_with_local_start_time_and_deep_link(string culture)
    {
        var r = new EmailTemplateRenderer().Render("round-reminder", culture, Values);

        r.Subject.Should().Contain("Acme & Co");
        r.Subject.Should().Contain("Technical");
        r.Text.Should().Contain("2026-12-11 10:00 (Asia/Shanghai)");
        r.Text.Should().Contain("https://app.test.local/playbook/11111111-2222-3333-4444-555555555555");
        r.Html.Should().Contain("https://app.test.local/playbook/11111111-2222-3333-4444-555555555555");
        r.Html.Should().Contain("Ada &lt;Lovelace&gt;");
    }

    [Theory]
    [InlineData("en", "Interview reminder")]
    [InlineData("zh", "面试提醒")]
    [InlineData("fr", "Rappel d")]
    public void Each_language_uses_its_own_subject(string culture, string expectedPrefix)
    {
        new EmailTemplateRenderer().Render("round-reminder", culture, Values).Subject
            .Should().StartWith(expectedPrefix);
    }

    [Fact]
    public void Missing_value_throws_instead_of_sending_a_hole()
    {
        var partial = new Dictionary<string, string>(Values);
        partial.Remove("LeadTime");

        var act = () => new EmailTemplateRenderer().Render("round-reminder", "en", partial);

        act.Should().Throw<InvalidOperationException>().WithMessage("*LeadTime*");
    }
}
