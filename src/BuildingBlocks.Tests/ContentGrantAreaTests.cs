using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Security;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.BuildingBlocks.Tests;

/// <summary>
/// S09 管理员内容查看 · 分区矩阵(module-review 2026-12 · 续):
/// 授权令牌携带的权限 = User 角色的 *.read(与 Identity 签发口径一致)。对每个可查看分区
/// (求职跟踪 / 实战机经 / 技术栈 / 练习(含录音回放) / 模拟 / 分析):
///  ① 分区的读权限在授权集合内,且 GET 通过中间件并交给核验器(即审计);
///  ② 同分区的写方法(POST/PUT/DELETE)一律 403 admin.grantReadOnly,且不进入核验器。
/// 中间件按方法而非路由判定只读,因此写探针选用各分区真实存在的写路由即可。
/// </summary>
public sealed class ContentGrantAreaTests
{
    private static readonly Guid Grant = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly Guid AssetId = Guid.NewGuid();

    /// <summary>与 Identity 签发口径一致:User 角色的 *.read 权限点。</summary>
    private static readonly string[] GrantReadPermissions =
        Roles.DefaultPermissions[Roles.User].Where(p => p.EndsWith(".read", StringComparison.Ordinal)).ToArray();

    /// <summary>分区 → (读权限, 读探针路径, 写方法, 写探针路径)。</summary>
    public static IEnumerable<object[]> Areas() =>
    [
        ["tracker", Permissions.JobsRead, $"/api/jobs/applications", "POST", "/api/jobs/applications"],
        ["playbook-entries", Permissions.InterviewsRead, "/api/interviews", "POST", "/api/interviews"],
        ["playbook-transcript", Permissions.InterviewsRead, $"/api/interviews/{Id}/assets/{AssetId}/transcript", "POST", $"/api/interviews/{Id}/assets/{AssetId}/transcript"],
        ["playbook-audio", Permissions.InterviewsRead, $"/api/interviews/{Id}/assets/{AssetId}/audio", "DELETE", $"/api/interviews/{Id}/assets/{AssetId}"],
        ["techstack", Permissions.KnowledgeRead, "/api/knowledge", "POST", "/api/knowledge"],
        ["practice-materials", Permissions.MockRead, "/api/assessment/materials", "POST", $"/api/assessment/materials/{Id}/recordings"],
        ["practice-audio", Permissions.MockRead, $"/api/assessment/recordings/{Id}/audio", "DELETE", $"/api/assessment/recordings/{Id}"],
        ["mock-sessions", Permissions.MockRead, "/api/assessment/sessions", "DELETE", $"/api/assessment/sessions/{Id}"],
        ["analytics", Permissions.AnalyticsRead, "/api/analytics/dashboard", "PUT", "/api/analytics/dashboard"],
    ];

    private sealed class RecordingVerifier : IContentGrantVerifier
    {
        public List<ContentGrantCheck> Calls { get; } = [];
        public Task<ContentGrantVerdict> VerifyAsync(ContentGrantCheck check, CancellationToken ct)
        {
            Calls.Add(check);
            return Task.FromResult(new ContentGrantVerdict(true));
        }
    }

    private static DefaultHttpContext Ctx(string method, string path)
    {
        var services = new ServiceCollection();
        services.AddOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>();
        var ctx = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        ctx.Response.Body = new MemoryStream();
        var claims = new List<Claim>
        {
            new("sub", Target.ToString()),
            new(ClaimTypes.NameIdentifier, Target.ToString()),
            new("act", Admin.ToString()),
            new(ContentGrantClaims.ViewGrant, Grant.ToString())
        };
        claims.AddRange(GrantReadPermissions.Select(p => new Claim(CustomClaims.Permission, p)));
        ctx.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        return ctx;
    }

    private static ContentGrantMiddleware Middleware(RequestDelegate next) =>
        new(next, Options.Create(new ContentGrantOptions { ServiceName = "area-test" }),
            NullLogger<ContentGrantMiddleware>.Instance);

    [Fact]
    public void GrantCarriesExactlyTheUserReadPermissions_AndNoWrite()
    {
        GrantReadPermissions.Should().BeEquivalentTo(
            [Permissions.JobsRead, Permissions.InterviewsRead, Permissions.KnowledgeRead,
             Permissions.MockRead, Permissions.AnalyticsRead]);
        GrantReadPermissions.Should().NotContain(p => !p.EndsWith(".read", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Areas))]
    public async Task Area_GetIsAllowed_AndAuditedThroughVerifier(string area, string readPerm, string getPath, string writeMethod, string writePath)
    {
        _ = area; _ = writeMethod; _ = writePath;
        GrantReadPermissions.Should().Contain(readPerm);

        var called = false;
        var verifier = new RecordingVerifier();
        var ctx = Ctx("GET", getPath);

        await Middleware(_ => { called = true; return Task.CompletedTask; }).InvokeAsync(ctx, verifier);

        called.Should().BeTrue();
        ctx.Response.StatusCode.Should().Be(200);
        verifier.Calls.Should().ContainSingle().Which.Path.Should().Be(getPath);
    }

    [Theory]
    [MemberData(nameof(Areas))]
    public async Task Area_WriteIsRefused_403_AndNeverReachesVerifier(string area, string readPerm, string getPath, string writeMethod, string writePath)
    {
        _ = area; _ = readPerm; _ = getPath;
        var called = false;
        var verifier = new RecordingVerifier();
        var ctx = Ctx(writeMethod, writePath);

        await Middleware(_ => { called = true; return Task.CompletedTask; }).InvokeAsync(ctx, verifier);

        called.Should().BeFalse();
        verifier.Calls.Should().BeEmpty();
        ctx.Response.StatusCode.Should().Be(403);
        ctx.Response.Body.Position = 0;
        var body = await System.Text.Json.JsonDocument.ParseAsync(ctx.Response.Body);
        body.RootElement.GetProperty("code").GetString().Should().Be("admin.grantReadOnly");
    }
}
