using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using YourInterview.Services.Analytics.Application;
using Xunit;

namespace YourInterview.Services.Analytics.Tests;

/// <summary>
/// S21 契约钉子:雷达响应不下发任何中文显示名。
/// 维度显示名由前端经 i18n(dim.* / analytics.source.*)本地化,后端只给稳定英文 key。
/// 与 Assessment DimensionContractTests(PR #80,移除 NameZh)同口径。
/// </summary>
public sealed class RadarContractTests
{
    private static readonly Regex StableKey = new("^[a-z][A-Za-z]*$", RegexOptions.CultureInvariant);

    [Theory]
    [InlineData(typeof(RadarPointDto))]
    [InlineData(typeof(RadarSourceDto))]
    [InlineData(typeof(RadarDto))]
    public void RadarContract_HasNoChineseOrLocalisedNameField(Type dto)
    {
        var props = dto.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToList();

        props.Should().NotContain(n => n.Contains("Zh", StringComparison.Ordinal));
        props.Should().NotContain(n => n.Contains("Name", StringComparison.Ordinal));
    }

    [Fact]
    public void RadarContract_DimensionKeysAreStableEnglishIdentifiers()
    {
        AbilitySources.Dimensions.Should().BeEquivalentTo(
            ["pronunciation", "fluency", "sentenceIntegrity", "structure", "technicalDepth", "relevance"],
            o => o.WithStrictOrdering());

        foreach (var key in AbilitySources.Dimensions)
            StableKey.IsMatch(key).Should().BeTrue($"维度 key '{key}' 必须是英文稳定标识");
    }

    [Fact]
    public void RadarContract_EmptyRadarStillCarriesEveryStableKey()
    {
        var radar = AbilityRadarBuilder.Build([]);

        foreach (var source in radar.Sources)
        {
            source.Points.Select(p => p.Dimension)
                .Should().BeEquivalentTo(AbilitySources.Dimensions);
            source.Points.Should().OnlyContain(p => !p.HasData);
        }
    }
}
