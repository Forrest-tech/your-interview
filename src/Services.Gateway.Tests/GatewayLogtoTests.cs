using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace YourInterview.Services.Gateway.Tests;

/// <summary>
/// 网关双轨（票241）：配了 Logto:Issuer 时，网关必须与下游一样按 iss 路由，
/// 旧 Identity token 仍放行，Logto 发行方的 token 走 Logto scheme（发现地址不可达时 401，而不是 500）。
/// 缺签名密钥必须在启动时失败。
/// </summary>
public sealed class GatewayLogtoTests
{
    private const string SigningKey = "s01-gateway-test-signing-key-0123456789abcdef";
    private const string LogtoIssuer = "https://logto.example.test/oidc";

    private sealed class LogtoGatewayFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Jwt:SigningKey", SigningKey);
            builder.UseSetting("Logto:Issuer", LogtoIssuer);
            builder.UseSetting("Logto:Audience", "your-interview.api");
        }
    }

    private static string Mint(string issuer, string key = SigningKey)
    {
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(
            issuer: issuer,
            audience: "your-interview.api",
            claims: new[] { new Claim(JwtRegisteredClaimNames.Sub, "user-1") },
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private static HttpRequestMessage Get(string path, string bearer)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return req;
    }

    [Fact]
    public async Task WithLogtoConfigured_LegacyToken_StillPassesGateway()
    {
        using var factory = new LogtoGatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Get("/api/jobs/x", Mint("your-interview.identity")));

        res.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task WithLogtoConfigured_LogtoIssuedToken_ReachesLogtoScheme_AndFailsClosed()
    {
        // 发现地址不可达 → Logto scheme 无法取到密钥 → 必须是 401（关闭失败），不能是 500 或放行。
        using var factory = new LogtoGatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Get("/api/auth/logto/me", Mint(LogtoIssuer)));

        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task WithLogtoConfigured_LogtoHealthRoute_IsAuthenticatedNotNotFound()
    {
        using var factory = new LogtoGatewayFactory();
        using var client = factory.CreateClient();

        var anon = await client.GetAsync("/api/logto/health");
        anon.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var authed = await client.SendAsync(Get("/api/logto/health", Mint("your-interview.identity")));
        authed.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public void MissingSigningKey_FailsAtStartup_NotOnFirstRequest()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("Jwt:SigningKey", ""));

        Action start = () => factory.CreateClient();

        start.Should().Throw<Exception>();
    }
}
