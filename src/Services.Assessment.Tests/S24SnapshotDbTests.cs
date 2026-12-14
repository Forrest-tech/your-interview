using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Infrastructure.Persistence;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S24 §11 缺口:DB 级快照 —— ContextSnapshotJson 落库与回读,以及 Mock:ContextBudgetChars 生效。
/// 走真实 Handler(CreateSessionCommandHandler → 真实 Gatherer 经 HTTP 桩取数 → 落库)与
/// GetSessionContextQuery(新 DbContext 回读),不 mock 持久层。下游以 HTTP 桩替代,不触网。
/// 无测试库时按 TestDbGate 跳过(同 Ticket111DeleteTests 先例)。每例独立随机 UserId 隔离。
/// </summary>
public sealed class S24SnapshotDbTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private bool _available;
    private readonly List<Guid> _users = [];

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available || _users.Count == 0) return;
        await using var db = NewDb();
        var sessions = await db.Sessions.IgnoreQueryFilters().Where(s => _users.Contains(s.UserId)).ToListAsync();
        db.Sessions.RemoveRange(sessions);
        await db.SaveChangesAsync();
    }

    private static AssessmentDbContext NewDb()
        => new(new DbContextOptionsBuilder<AssessmentDbContext>().UseNpgsql(Cs).Options);

    private Guid NewUser() { var u = Guid.NewGuid(); _users.Add(u); return u; }

    /// <summary>JD 远超预算的投递上下文;简历与公司信息正常;历史题为空。</summary>
    private static S24MockContextTests.StubHandler LongJdRoutes() => new(req =>
    {
        var p = req.RequestUri!.AbsolutePath;
        if (p.EndsWith("/interview-context", StringComparison.Ordinal))
            return (HttpStatusCode.OK, JsonSerializer.Serialize(new
            {
                company = new { name = "Geotab", profile = (string?)null },
                role = "Backend Engineer",
                jdText = new string('j', 8_000),
                jdSourceUrl = (string?)null,
                resumeText = "Five years of .NET",
                resumeKind = "text",
                links = Array.Empty<object>(),
            }));
        if (p.EndsWith("/questions", StringComparison.Ordinal))
            return (HttpStatusCode.OK, "{\"applicationId\":\"00000000-0000-0000-0000-000000000000\",\"questions\":[]}");
        return (HttpStatusCode.NotFound, "{}");
    });

    [Fact]
    public async Task CompanyStyleSession_PersistsSnapshot_WithConfiguredBudget_AndReadsBack()
    {
        if (!_available) return;
        var user = NewUser();
        var appId = Guid.NewGuid();
        var stub = LongJdRoutes();
        var gatherer = S24MockContextTests.Gatherer(stub, settings: new Dictionary<string, string?>
        {
            ["Mock:ContextBudgetChars"] = "5000"
        });

        Guid id;
        await using (var db = NewDb())
        {
            var created = await new CreateSessionCommandHandler(db, gatherer).Handle(
                new CreateSessionCommand(user, "s24-db", SessionMode.CompanyStyle, null, "Geotab", 3, "en", appId),
                default);
            created.IsSuccess.Should().BeTrue();
            id = created.Value;
        }

        // 落库的是 JSON 文本,且与本次建会话的预算一致(Mock:ContextBudgetChars = 5000)。
        await using (var raw = NewDb())
        {
            var stored = await raw.Sessions.AsNoTracking().SingleAsync(s => s.Id == id);
            stored.ContextSnapshotJson.Should().NotBeNullOrWhiteSpace();
            using var doc = JsonDocument.Parse(stored.ContextSnapshotJson!);
            doc.RootElement.GetProperty("budget").GetInt32().Should().Be(5000);
            doc.RootElement.GetProperty("usedChars").GetInt32().Should().BeLessOrEqualTo(5000);
            doc.RootElement.GetProperty("truncated").EnumerateArray().Select(e => e.GetString())
                .Should().Contain("jd");
            doc.RootElement.GetProperty("company").GetString().Should().Be("Geotab");
        }

        // 回读:GetSessionContext 经新上下文返回同一快照与投递归属。
        await using (var read = NewDb())
        {
            var r = await new GetSessionContextQueryHandler(read).Handle(new GetSessionContextQuery(id, user), default);
            r.IsSuccess.Should().BeTrue();
            r.Value.ApplicationId.Should().Be(appId);
            r.Value.Mode.Should().Be("CompanyStyle");
            r.Value.Snapshot!.Value.GetProperty("budget").GetInt32().Should().Be(5000);
        }

        // 他人会话:同一 id 对其它用户不可见(404 语义)。
        await using (var other = NewDb())
        {
            var r = await new GetSessionContextQueryHandler(other)
                .Handle(new GetSessionContextQuery(id, NewUser()), default);
            r.IsFailure.Should().BeTrue();
        }
    }

    [Fact]
    public async Task CompanyStyleSession_WithoutBudgetConfig_UsesDefaultBudget()
    {
        if (!_available) return;
        var user = NewUser();
        var gatherer = S24MockContextTests.Gatherer(LongJdRoutes());

        Guid id;
        await using (var db = NewDb())
        {
            var created = await new CreateSessionCommandHandler(db, gatherer).Handle(
                new CreateSessionCommand(user, "s24-db-default", SessionMode.CompanyStyle, null, "Geotab", 3, "en", Guid.NewGuid()),
                default);
            created.IsSuccess.Should().BeTrue();
            id = created.Value;
        }

        await using var read = NewDb();
        var r = await new GetSessionContextQueryHandler(read).Handle(new GetSessionContextQuery(id, user), default);
        r.Value.Snapshot!.Value.GetProperty("budget").GetInt32().Should().Be(MockPromptBuilder.DefaultBudget);
    }

    [Fact]
    public async Task TopicDrillSession_WithoutApplication_StoresNoSnapshot()
    {
        if (!_available) return;
        var user = NewUser();

        Guid id;
        await using (var db = NewDb())
        {
            var created = await new CreateSessionCommandHandler(db).Handle(
                new CreateSessionCommand(user, "s24-topic", SessionMode.TopicDrill, "EF Core", null, 3, "en", null),
                default);
            created.IsSuccess.Should().BeTrue();
            id = created.Value;
        }

        await using var raw = NewDb();
        (await raw.Sessions.AsNoTracking().SingleAsync(s => s.Id == id)).ContextSnapshotJson.Should().BeNull();

        await using var read = NewDb();
        var r = await new GetSessionContextQueryHandler(read).Handle(new GetSessionContextQuery(id, user), default);
        r.IsSuccess.Should().BeTrue();
        r.Value.ApplicationId.Should().BeNull();
        r.Value.Snapshot.Should().BeNull();
    }
}
