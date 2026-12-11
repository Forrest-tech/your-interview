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

// ============================================================================
//  module-review 2026-12 · S03:/api/ai/internal/** 对网关不可达。
//  内部凭据端点返回明文密钥,只允许服务间直连 AiGateway 内部地址。
//  网关对该前缀一律返回自身的 404 ProblemDetails,即便带了有效 token 也不转发。
// ============================================================================
public sealed class GatewayInternalRouteTests
{
    private const string SigningKey = "s03-gateway-internal-test-signing-key-0123456789";

    private sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
            => builder.UseSetting("Jwt:SigningKey", SigningKey);
    }

    private static string MintToken()
    {
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(
            issuer: "your-interview.identity",
            audience: "your-interview.api",
            claims: new[] { new Claim(JwtRegisteredClaimNames.Sub, "svc-or-user") },
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    [Theory]
    [InlineData("/api/ai/internal/credentials/llm?ownerUserId=00000000-0000-0000-0000-000000000001")]
    [InlineData("/api/ai/internal/credentials/speech")]
    [InlineData("/api/ai/internal/anything/else")]
    public async Task InternalPrefix_Is404_WithoutToken(string path)
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        using var res = await client.GetAsync(path);

        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await res.Content.ReadAsStringAsync();
        body.Should().Contain("gateway.routeNotFound");
    }

    [Fact]
    public async Task InternalPrefix_Is404_EvenWithValidToken_AndIsNotForwarded()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get,
            "/api/ai/internal/credentials/llm?ownerUserId=00000000-0000-0000-0000-000000000001");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintToken());

        using var res = await client.SendAsync(req);

        // 若被错误转发到 aigateway(下游未启动),会得到 502/503 而非 404。
        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
