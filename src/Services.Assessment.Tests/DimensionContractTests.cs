using FluentAssertions;
using YourInterview.Services.Assessment.Application;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S21:六维说明契约不再携带硬编码中文名(NameZh)。轴名由前端按 key 经 i18n 的 dim.* 字典本地化。
/// </summary>
public class DimensionContractTests
{
    [Fact]
    public void DimensionInfoDto_HasNoHardcodedChineseNameField()
        => typeof(DimensionInfoDto).GetProperties()
            .Select(p => p.Name)
            .Should().NotContain("NameZh");

    [Fact]
    public async Task GetDimensions_ReturnsStableEnglishKeysAndNames()
    {
        var result = await new GetDimensionsQueryHandler()
            .Handle(new GetDimensionsQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(6);
        result.Value.Select(d => d.Key).Should().BeEquivalentTo(
            "pronunciation", "fluency", "sentenceIntegrity", "structure", "technicalDepth", "relevance");
        result.Value.Should().OnlyContain(d => !string.IsNullOrWhiteSpace(d.NameEn));
    }
}
