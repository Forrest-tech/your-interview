using System.Security.Claims;
using System.Text.Json;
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
/// S09 授权中间件:只读(GET/HEAD)、撤销/过期拒绝、核验不可用 fail-closed、AiGateway 整体拒绝、
/// 普通用户令牌不受影响,且每次放行的查看都会交给核验器(即审计事件)。
/// </summary>
public sealed class ContentGrantMiddlewareTests
{
    private static readonly Guid Grant = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Target = Guid.NewGuid();

    private sealed class RecordingVerifier(Func<ContentGrantCheck, ContentGrantVerdict>? decide = null) : IContentGrantVerifier
    {
        public List<ContentGrantCheck> Calls { get; } = [];
        public Task<ContentGrantVerdict> VerifyAsync(ContentGrantCheck check, CancellationToken ct)
        {
            Calls.Add(check);
            return Task.FromResult(decide?.Invoke(check) ?? new ContentGrantVerdict(true));
        }
    }

    private sealed class ThrowingVerifier : IContentGrantVerifier
    {
        public Task<ContentGrantVerdict> VerifyAsync(ContentGrantCheck check, CancellationToken ct) =>
            throw new HttpRequestException("identity unreachable");
    }

    private static DefaultHttpContext Ctx(string method, string path, bool grant = true)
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
            new(CustomClaims.Permission, Permissions.JobsRead)
        };
        if (grant)
        {
            claims.Add(new Claim("act", Admin.ToString()));
            claims.Add(new Claim(ContentGrantClaims.ViewGrant, Grant.ToString()));
        }
        ctx.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        return ctx;
    }

    private static ContentGrantMiddleware Middleware(RequestDelegate next, bool refuseAll = false) =>
        new(next, Options.Create(new ContentGrantOptions { RefuseAll = refuseAll, ServiceName = "jobs-api" }),
            NullLogger<ContentGrantMiddleware>.Instance);

    private static (RequestDelegate next, Func<bool> called) Next()
    {
        var called = false;
        return (_ => { called = true; return Task.CompletedTask; }, () => called);
    }

    private static async Task<JsonElement> Body(HttpContext ctx)
    {
        ctx.Response.Body.Position = 0;
        return (await JsonDocument.ParseAsync(ctx.Response.Body)).RootElement.Clone();
    }

    [Fact]
    public async Task GetWithActiveGrant_PassesThrough_AndIsHandedToVerifier()
    {
        var (next, called) = Next();
        var verifier = new RecordingVerifier();
        var ctx = Ctx("GET", "/api/jobs/applications");

        await Middleware(next).InvokeAsync(ctx, verifier);

        called().Should().BeTrue();
        verifier.Calls.Should().ContainSingle();
        verifier.Calls[0].Should().Be(new ContentGrantCheck(Grant, Admin, Target, "jobs-api", "/api/jobs/applications"));
    }

    [Fact]
    public async Task Head_IsAllowedLikeGet()
    {
        var (next, called) = Next();
        await Middleware(next).InvokeAsync(Ctx("HEAD", "/api/jobs/applications"), new RecordingVerifier());
        called().Should().BeTrue();
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task WriteMethods_Return403_ReadOnly_AndNeverReachVerifier(string method)
    {
        var (next, called) = Next();
        var verifier = new RecordingVerifier();
        var ctx = Ctx(method, "/api/jobs/applications");

        await Middleware(next).InvokeAsync(ctx, verifier);

        called().Should().BeFalse();
        verifier.Calls.Should().BeEmpty();
        ctx.Response.StatusCode.Should().Be(403);
        (await Body(ctx)).GetProperty("code").GetString().Should().Be("admin.grantReadOnly");
    }

    [Fact]
    public async Task RevokedOrExpiredGrant_Returns401()
    {
        var (next, called) = Next();
        var ctx = Ctx("GET", "/api/jobs/applications");

        await Middleware(next).InvokeAsync(ctx, new RecordingVerifier(_ => new ContentGrantVerdict(false)));

        called().Should().BeFalse();
        ctx.Response.StatusCode.Should().Be(401);
        (await Body(ctx)).GetProperty("code").GetString().Should().Be("admin.grantRevoked");
    }

    [Fact]
    public async Task VerifierUnavailable_FailsClosed_With503()
    {
        var (next, called) = Next();
        var ctx = Ctx("GET", "/api/jobs/applications");

        await Middleware(next).InvokeAsync(ctx, new ThrowingVerifier());

        called().Should().BeFalse();
        ctx.Response.StatusCode.Should().Be(503);
        (await Body(ctx)).GetProperty("code").GetString().Should().Be("admin.grantUnavailable");
    }

    [Fact]
    public async Task RefuseAllService_Returns403_ForAnyGrantMethod()
    {
        var (next, called) = Next();
        var verifier = new RecordingVerifier();
        var ctx = Ctx("GET", "/api/ai/settings");

        await Middleware(next, refuseAll: true).InvokeAsync(ctx, verifier);

        called().Should().BeFalse();
        verifier.Calls.Should().BeEmpty();
        ctx.Response.StatusCode.Should().Be(403);
        (await Body(ctx)).GetProperty("code").GetString().Should().Be("admin.grantNotAllowed");
    }

    [Fact]
    public async Task IdentityNameIdentifierClaimOnly_IsAccepted()
    {
        // JwtSecurityTokenHandler 入站映射会把 sub 改写为 NameIdentifier:只有后者时仍须识别目标用户
        var (next, called) = Next();
        var ctx = Ctx("GET", "/api/jobs/applications");
        ctx.User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, Target.ToString()),
            new Claim("act", Admin.ToString()),
            new Claim(ContentGrantClaims.ViewGrant, Grant.ToString())], "Bearer"));

        await Middleware(next).InvokeAsync(ctx, new RecordingVerifier());

        called().Should().BeTrue();
    }

    [Fact]
    public async Task OrdinaryUserToken_IsUntouched()
    {
        var (next, called) = Next();
        var verifier = new RecordingVerifier();
        var ctx = Ctx("POST", "/api/jobs/applications", grant: false);

        await Middleware(next).InvokeAsync(ctx, verifier);

        called().Should().BeTrue();
        verifier.Calls.Should().BeEmpty();
    }
}
