using YourInterview.Services.Interviews.Application;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

public class PrepPlanLanguageTests
{
    [Theory]
    [InlineData("Senior Full Stack Software Engineer building React and Python apps on Azure", true)]
    [InlineData("高级后端工程师,负责微服务架构设计与性能优化,熟悉 Kubernetes 和 PostgreSQL", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("Dev", false)]
    public void IsEnglish_FollowsJdLanguage(string? jd, bool expected)
        => Assert.Equal(expected, PrepPlanLanguage.IsEnglish(jd));
}
