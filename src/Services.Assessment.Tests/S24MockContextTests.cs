using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.ServiceClients;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>S24:模拟出题上下文 —— 必填投递、按预算裁剪、按模式取数(下游以桩替代)。</summary>
public sealed class S24MockContextTests
{
    // ---------------- 必填投递(无 IO:校验在 DB 访问之前返回) ----------------

    private static AssessmentDbContext UnconnectedDb() => new(
        new DbContextOptionsBuilder<AssessmentDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none").Options);

    [Theory]
    [InlineData(SessionMode.CompanyStyle)]
    [InlineData(SessionMode.FullLoop)]
    public async Task CompanyStyleAndFullLoop_WithoutApplication_Return400Code(SessionMode mode)
    {
        var handler = new CreateSessionCommandHandler(UnconnectedDb());
        var r = await handler.Handle(new CreateSessionCommand(Guid.NewGuid(), "t", mode,
            "EF Core", "Geotab", 5, "en", ApplicationId: null), default);

        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("mock.applicationRequired");
        r.Error.Type.Should().Be(ErrorType.Validation);
    }

    // ---------------- 预算与裁剪顺序(纯函数) ----------------

    private static MockSession Session(SessionMode mode = SessionMode.FullLoop, string? style = null)
        => new(Guid.NewGuid(), "S24 session", mode, null, style, 5, "en", Guid.NewGuid());

    private static MockContext Ctx(int budget = MockPromptBuilder.DefaultBudget) => new() { Budget = budget };

    [Fact]
    public void Fit_CutsLinkTextsBeforeCompanyProfile()
    {
        var ctx = Ctx();
        ctx.JdText = new string('j', 10_000);
        ctx.ResumeText = new string('r', 10_000);
        ctx.CompanyProfile = new string('p', 3_000);
        ctx.Links = [new("https://a.test/1", "A", new string('a', 3_000), "ok"),
                     new("https://a.test/2", "B", new string('b', 3_000), "ok")];

        var fitted = MockPromptBuilder.Fit(ctx);

        // 链接正文先被裁(变短或被丢弃),公司简介与 JD/简历保持原样。
        fitted.Links.All(l => (l.Text?.Length ?? 0) < 3_000).Should().BeTrue();
        fitted.CompanyProfile.Should().HaveLength(3_000);
        fitted.ResumeText.Should().HaveLength(10_000);
        fitted.JdText.Should().HaveLength(10_000);
        MockPromptBuilder.ContextSection(fitted).Length.Should().BeLessOrEqualTo(ctx.Budget);
    }

    [Fact]
    public void Fit_ThenCutsCompanyProfile_WhenLinksAloneAreNotEnough()
    {
        var ctx = Ctx();
        ctx.JdText = new string('j', 10_000);
        ctx.ResumeText = new string('r', 10_000);
        ctx.CompanyProfile = new string('p', 5_000);

        var fitted = MockPromptBuilder.Fit(ctx);

        fitted.CompanyProfile!.Length.Should().BeLessThan(5_000);
        fitted.ResumeText.Should().HaveLength(10_000);
        fitted.JdText.Should().HaveLength(10_000);
    }

    [Fact]
    public void Fit_TrimsResumeTailBeforeJobDescription()
    {
        var ctx = Ctx();
        ctx.JdText = new string('j', 10_000);
        ctx.ResumeText = new string('r', 15_000);

        var fitted = MockPromptBuilder.Fit(ctx);

        fitted.JdText.Should().HaveLength(10_000);
        fitted.ResumeText!.Length.Should().BeLessThan(15_000);
        fitted.ResumeText.Should().StartWith("rrrr"); // 保留头部,截掉尾部
    }

    [Fact]
    public void Fit_RespectsBudgetForAnyLargeInput_AndDoesNotMutateInput()
    {
        var ctx = Ctx(budget: 5_000);
        ctx.JdText = new string('j', 40_000);
        ctx.ResumeText = new string('r', 40_000);
        ctx.CompanyProfile = new string('p', 40_000);
        ctx.Links = [new("https://a.test", null, new string('a', 40_000), "ok")];
        ctx.PastQuestions = Enumerable.Range(0, 30).Select(i => $"question {i} " + new string('q', 150)).ToList();

        var fitted = MockPromptBuilder.Fit(ctx);

        MockPromptBuilder.ContextSection(fitted).Length.Should().BeLessOrEqualTo(5_000);
        ctx.JdText.Should().HaveLength(40_000);
        ctx.PastQuestions.Should().HaveCount(30);
    }

    [Fact]
    public void Fit_BelowBudget_IsUnchanged()
    {
        var ctx = Ctx();
        ctx.JdText = "short JD";
        ctx.ResumeText = "short resume";
        var fitted = MockPromptBuilder.Fit(ctx);
        fitted.JdText.Should().Be("short JD");
        fitted.ResumeText.Should().Be("short resume");
    }

    [Fact]
    public void Shrink_DropsPiecesShorterThanMinimum()
    {
        MockPromptBuilder.Shrink(new string('x', 600))!.Length.Should().Be(300);
        MockPromptBuilder.Shrink(new string('x', 399)).Should().BeNull();
        MockPromptBuilder.Shrink(new string('x', 400))!.Length.Should().Be(200);
        MockPromptBuilder.Shrink(null).Should().BeNull();
    }

    [Fact]
    public void Render_WithoutContext_EqualsBasePromptText()
    {
        var s = Session(SessionMode.TopicDrill);
        var withEmpty = MockPromptBuilder.Render(s, 3, new MockContext());
        withEmpty.Should().Be(MockAiParsing.BuildGenerationPrompt(s, 3));
        withEmpty.Should().NotContain("candidate's own material");
    }

    [Fact]
    public void Render_WithContext_IncludesSectionsInOrder()
    {
        var ctx = Ctx();
        ctx.CompanyName = "Geotab";
        ctx.JdText = "Build telemetry services";
        ctx.ResumeText = "Built ASP.NET APIs";
        ctx.PastQuestions = ["[Technical] Explain EF Core tracking"];
        var text = MockPromptBuilder.Render(Session(SessionMode.CompanyStyle, "Geotab"), 2, ctx);

        text.Should().Contain("Company: Geotab");
        text.Should().Contain("Job description:\nBuild telemetry services");
        text.Should().Contain("Candidate resume:\nBuilt ASP.NET APIs");
        text.Should().Contain("do not repeat");
        text.Should().Contain("- [Technical] Explain EF Core tracking");
        text.IndexOf("Job description", StringComparison.Ordinal)
            .Should().BeLessThan(text.IndexOf("Past interview questions", StringComparison.Ordinal));
    }

    [Fact]
    public void Snapshot_RecordsSourcesAndTruncation()
    {
        var ctx = Ctx(budget: 5_000);
        ctx.JdText = new string('j', 8_000);
        ctx.Sources = [new("jd", "used"), new("resume", "unavailable")];
        var s = Session();
        var built = MockPromptBuilder.Build(s, 2, ctx);

        using var doc = JsonDocument.Parse(MockPromptBuilder.SnapshotJson(s, built));
        var root = doc.RootElement;
        root.GetProperty("budget").GetInt32().Should().Be(5_000);
        root.GetProperty("truncated").EnumerateArray().Select(e => e.GetString()).Should().Contain("jd");
        root.GetProperty("sources").EnumerateArray().Should().HaveCount(2);
        root.GetProperty("usedChars").GetInt32().Should().BeLessOrEqualTo(5_000);
    }

    // ---------------- 按模式取数(下游以 HTTP 桩替代,不触网) ----------------

    internal sealed class StubHandler(Func<HttpRequestMessage, (HttpStatusCode, string)> route) : HttpMessageHandler
    {
        public readonly List<string> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add(request.RequestUri!.PathAndQuery);
            var (code, body) = route(request);
            return Task.FromResult(new HttpResponseMessage(code)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    internal static MockContextGatherer Gatherer(StubHandler stub, string? bearer = "Bearer test-token",
        IDictionary<string, string?>? settings = null)
    {
        var factory = new StubFactory(stub);
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext()
        };
        if (bearer is not null) accessor.HttpContext!.Request.Headers.Authorization = bearer;
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();
        return new MockContextGatherer(
            new JobsClient(factory, accessor, config, NullLogger<JobsClient>.Instance),
            new InterviewsClient(factory, accessor, config, NullLogger<InterviewsClient>.Instance),
            new AnalyticsClient(factory, accessor, config, NullLogger<AnalyticsClient>.Instance),
            new KnowledgeClient(factory, accessor, config, NullLogger<KnowledgeClient>.Instance),
            config);
    }

    internal sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private const string JobsJson = """
        {"company":{"name":"Geotab","profile":"Telematics company"},"role":"Backend Engineer",
         "jdText":"Build telemetry APIs","jdSourceUrl":"https://jobs.example.test/1",
         "resumeText":"Five years of .NET","resumeKind":"text",
         "links":[{"url":"https://jobs.example.test/1","title":"Posting","text":"Posting body","status":"ok","fetchedAt":"2026-12-01T00:00:00Z"},
                  {"url":"https://x.test","title":null,"text":null,"status":"blocked","fetchedAt":"2026-12-01T00:00:00Z"}]}
        """;

    private const string QuestionsJson = """
        {"applicationId":"00000000-0000-0000-0000-000000000000","questions":[
          {"text":"Explain EF Core tracking","stage":"Technical","scope":"company","companyName":"Geotab","role":"Backend","date":"2026-11-01"}]}
        """;

    private const string RadarJson = """
        {"sources":[
          {"source":"interview","points":[
            {"dimension":"structure","current":80,"hasData":true},
            {"dimension":"technicalDepth","current":42,"hasData":true},
            {"dimension":"relevance","current":55,"hasData":true},
            {"dimension":"communication","current":null,"hasData":false}]},
          {"source":"mock","points":[]}]}
        """;

    private const string DueJson = """
        [{"date":"2026-12-11","items":[{"title":"Kestrel retries"},{"title":"EF Core split queries"}]}]
        """;

    private static StubHandler DefaultRoutes() => new(req =>
    {
        var p = req.RequestUri!.AbsolutePath;
        if (p.EndsWith("/interview-context", StringComparison.Ordinal)) return (HttpStatusCode.OK, JobsJson);
        if (p.EndsWith("/questions", StringComparison.Ordinal)) return (HttpStatusCode.OK, QuestionsJson);
        if (p.EndsWith("/radar", StringComparison.Ordinal)) return (HttpStatusCode.OK, RadarJson);
        if (p.EndsWith("/due", StringComparison.Ordinal)) return (HttpStatusCode.OK, DueJson);
        return (HttpStatusCode.NotFound, "{}");
    });

    [Fact]
    public async Task CompanyStyle_UsesJdResumeAndPastQuestions_NotProfileOrLinks()
    {
        var stub = DefaultRoutes();
        var ctx = await Gatherer(stub).GatherAsync(Session(SessionMode.CompanyStyle, "Geotab"), default);

        ctx.JdText.Should().Be("Build telemetry APIs");
        ctx.ResumeText.Should().Be("Five years of .NET");
        ctx.PastQuestions.Should().ContainSingle().Which.Should().Contain("Explain EF Core tracking");
        ctx.CompanyProfile.Should().BeNull();
        ctx.Links.Should().BeEmpty();
        stub.Calls.Should().Contain(c => c.Contains("interview-context?links=false"));
        stub.Calls.Should().Contain(c => c.Contains("/api/interviews/by-application/"));
    }

    [Fact]
    public async Task FullLoop_IncludesCompanyProfileAndFetchedLinks()
    {
        var stub = DefaultRoutes();
        var ctx = await Gatherer(stub).GatherAsync(Session(SessionMode.FullLoop), default);

        ctx.CompanyProfile.Should().Be("Telematics company");
        ctx.Links.Should().HaveCount(2);
        ctx.Links.Single(l => l.Status == "ok").Text.Should().Be("Posting body");
        ctx.PastQuestions.Should().BeEmpty();
        stub.Calls.Should().Contain(c => c.Contains("interview-context?links=true"));
    }

    [Fact]
    public async Task WeaknessFocus_TakesTwoWeakestInterviewDimensionsAndDueCards()
    {
        var ctx = await Gatherer(DefaultRoutes()).GatherAsync(Session(SessionMode.WeaknessFocus), default);

        ctx.WeakDimensions.Should().Equal("technicalDepth (42)", "relevance (55)");
        ctx.DueKnowledge.Should().Equal("Kestrel retries", "EF Core split queries");
    }

    [Fact]
    public async Task TopicDrill_MakesNoDownstreamCalls()
    {
        var stub = DefaultRoutes();
        var ctx = await Gatherer(stub).GatherAsync(Session(SessionMode.TopicDrill), default);
        ctx.IsEmpty.Should().BeTrue();
        stub.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task DownstreamFailure_MarksSourceUnavailable_AndDoesNotThrow()
    {
        var stub = new StubHandler(_ => (HttpStatusCode.InternalServerError, "{}"));
        var ctx = await Gatherer(stub).GatherAsync(Session(SessionMode.CompanyStyle), default);

        ctx.Sources.Should().Contain(x => x.Name == "jd" && x.Status == "unavailable");
        ctx.JdText.Should().BeNull();
    }

    [Fact]
    public async Task NoBearerToken_SkipsDownstreamCalls()
    {
        var stub = DefaultRoutes();
        var ctx = await Gatherer(stub, bearer: null).GatherAsync(Session(SessionMode.FullLoop), default);
        stub.Calls.Should().BeEmpty();
        ctx.Sources.Should().Contain(x => x.Name == "jd" && x.Status == "unavailable");
    }
}
