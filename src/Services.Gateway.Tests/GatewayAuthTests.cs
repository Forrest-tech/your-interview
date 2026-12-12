using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace YourInterview.Services.Gateway.Tests;

/// <summary>
/// S01：网关鉴权、匿名白名单、限流分区、OCR 配额、兜底 404。
/// 下游服务未启动，所以"通过网关"的请求最终是上游不可达（502/503/504）。
/// 断言因此写成"必须落到上游"而非"不是 401"：401 之外的任何状态都可能是别的故障（如 404 路由错配）。
/// </summary>
public sealed class GatewayAuthTests
{
    private const string SigningKey = "s01-gateway-test-signing-key-0123456789abcdef";

    private sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
            => builder.UseSetting("Jwt:SigningKey", SigningKey);
    }

    // 下游未启动时网关转发失败的状态码集合：证明请求已放行并转发到上游。
    private static readonly HttpStatusCode[] UpstreamUnreachable =
        [HttpStatusCode.BadGateway, HttpStatusCode.ServiceUnavailable, HttpStatusCode.GatewayTimeout];

    private static string MintToken(string key, string sub = "user-1")
    {
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(
            issuer: "your-interview.identity",
            audience: "your-interview.api",
            claims: new[] { new Claim(JwtRegisteredClaimNames.Sub, sub) },
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private static HttpRequestMessage Get(string path, string? bearer = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, path);
        if (bearer is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return req;
    }

    [Fact]
    public async Task ProtectedRoute_WithoutToken_Returns401()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Get("/api/jobs/x"));

        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ProtectedRoute_WithBadSignature_Returns401()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Get("/api/jobs/x", MintToken("a-different-key-that-is-long-enough-123456")));

        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ProtectedRoute_WithValidToken_IsProxiedNot401()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Get("/api/jobs/x", MintToken(SigningKey)));

        res.StatusCode.Should().BeOneOf(UpstreamUnreachable);
    }

    [Fact]
    public async Task AnonymousAllowlistRoute_WithoutToken_IsProxiedNot401()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        var res = await client.SendAsync(req);

        res.StatusCode.Should().BeOneOf(UpstreamUnreachable);
    }

    [Fact]
    public async Task UnknownApiPath_Returns404WithGatewayRouteCode()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Get("/api/nonexistent"));
        var body = await res.Content.ReadAsStringAsync();

        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
        body.Should().Contain("gateway.routeNotFound");
    }

    [Theory] // S22:服务间路径不对外转发,与未知路由同一 404 口径(不论是否带令牌)
    [InlineData("/api/jobs/internal/status-history?ownerUserId=00000000-0000-0000-0000-000000000001")]
    [InlineData("/api/jobs/internal/anything")]
    public async Task InternalPath_IsNotForwarded_Returns404WithGatewayRouteCode(string path)
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Get(path));
        var body = await res.Content.ReadAsStringAsync();

        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
        body.Should().Contain("gateway.routeNotFound");
    }

    [Fact]
    public async Task Login_TwentyFirstAttemptFromOneIp_Returns429()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 21; i++)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            last = (await client.SendAsync(req)).StatusCode;
        }

        last.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Ocr_ThirtyFirstCallForOneUser_Returns429_OtherUserUnaffected()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();
        var alice = MintToken(SigningKey, "alice");
        var bob = MintToken(SigningKey, "bob");

        HttpStatusCode aliceLast = HttpStatusCode.OK;
        for (var i = 0; i < 31; i++)
            aliceLast = (await client.SendAsync(Get("/api/ocr/extract", alice))).StatusCode;

        var bobRes = await client.SendAsync(Get("/api/ocr/extract", bob));

        aliceLast.Should().Be(HttpStatusCode.TooManyRequests);
        bobRes.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
    }
}
