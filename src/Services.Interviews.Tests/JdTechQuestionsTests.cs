using System.Linq;
using YourInterview.Services.Interviews.Application;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

public class JdTechQuestionsTests
{
    private const string Jd = "Strong experience with ReactJS, Redux, TypeScript and Python. Azure Functions, AKS, CI/CD. RAG, embeddings and Copilot Studio agents. Strong analytical skills.";

    [Fact]
    public void RealPostingTech_ProducesQuestionsFromTheJd()
    {
        var items = JdTechQuestions.From(Jd, 20);
        var techs = items.Select(i => i.Tech).ToList();
        Assert.Contains("React", techs);
        Assert.Contains("Python", techs);
        Assert.Contains("Azure", techs);
        Assert.Contains("RAG", techs);
        Assert.Contains("Copilot Studio", techs);
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.Points)));
    }

    [Fact]
    public void JdWithoutKnownTech_ReturnsEmpty_NoInvention()
    {
        Assert.Empty(JdTechQuestions.From("We value teamwork, curiosity and kindness."));
        Assert.Empty(JdTechQuestions.From(null));
    }

    [Fact]
    public void Max_IsRespected_AndSpecificTechOutranksGenericWords()
    {
        var items = JdTechQuestions.From("Agile team. Algorithms. REST APIs. Kubernetes and Redis experience.", 2);
        Assert.Equal(2, items.Count);
        Assert.DoesNotContain(items, i => i.Tech == "Agile");
    }

    [Fact]
    public void JavaDoesNotMatchJavaScript()
    {
        Assert.DoesNotContain(JdTechQuestions.From("We use JavaScript only.", 20), i => i.Tech == "Java");
    }
}
