using YourInterview.Services.Jobs.Application;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>2026-12:猎头帖("What You'll Need to Succeed:" / "What You'll Get in Return:")的要求与福利不再丢失。</summary>
public class RecruiterPostingSectionsTests
{
    [Fact]
    public void HaysStyleHeaders_ProjectRequirementsAndBenefits()
    {
        const string doc = """
            Senior Full Stack Software Engineer (React, Python & GenAI)
            What You Need to Do
            Individual Key Accountabilities
            • Designs, develops, tests, deploys, and maintains enterprise applications.
            What You'll Need to Succeed:
            • Strong experience with ReactJS, Redux, TypeScript and Python.
            • Experience with Microsoft Azure and CI/CD pipelines.
            What You'll Get in Return:
            Competitive compensation and professional development opportunities.
            What You Need to Do Now:
            Click apply now to forward your CV.
            """;
        var d = JdPasteParser.Parse(doc, PasteKind.Text);
        Assert.Contains("ReactJS", d.Requirements);
        Assert.Contains("Azure", d.Requirements);
        Assert.DoesNotContain("Competitive compensation", d.Requirements);
        Assert.Contains("Competitive compensation", d.Benefits);
        Assert.DoesNotContain("forward your CV", d.Benefits);
    }
}
