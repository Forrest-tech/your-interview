using YourInterview.Services.Jobs.Application;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>2026-12:匿名公开页标题 "Company hiring Role in City | LinkedIn" 取到公司。</summary>
public class LinkedInPublicTitleTests
{
    [Fact]
    public void PublicTitle_CompanyHiringRole_ExtractsCompanyAndRole()
    {
        const string html = "<title>Hays hiring Senior Full Stack Software Engineer in Toronto, ON | LinkedIn</title>\n<div class=\"description__text\">Build things with Python and React for our client.</div>";
        var d = JdPasteParser.Parse(html, PasteKind.Html);
        Assert.Equal("Hays", d.Company);
    }

    [Fact]
    public void HiringNow_DoesNotBecomeCompany()
    {
        const string html = "<title>Senior .Net Developer hiring now | LinkedIn</title>\n<div class=\"description__text\">Build things.</div>";
        var d = JdPasteParser.Parse(html, PasteKind.Html);
        Assert.NotEqual("Senior .Net Developer", d.Company);
    }
}
