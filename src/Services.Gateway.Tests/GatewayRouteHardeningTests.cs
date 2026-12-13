using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace YourInterview.Services.Gateway.Tests;

/// <summary>
/// 匿名白名单路由的动词收窄与限流分桶。
/// 下游未启动：被网关放行的请求最终是 502，断言只看"是否被路由命中"（非 404 / 非 429）。
/// </summary>
public sealed class GatewayRouteHardeningTests
{
    private const string SigningKey = "s01-gateway-test-signing-key-0123456789abcdef";

    private sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
            => builder.UseSetting("Jwt:SigningKey", SigningKey);
    }

    [Theory]
    [InlineData("GET", "/api/webhooks/logto/user-created")]
    [InlineData("PUT", "/api/webhooks/logto/user-created")]
    public async Task Webhooks_NonPost_IsNotRouted_Returns404(string method, string path)
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Webhooks_Post_IsRouted_NotAnonymousBlocked()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/logto/user-created")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };

        var res = await client.SendAsync(req);

        res.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        res.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
    }

    // 动词不在白名单内时,请求不再走匿名路由;落到同前缀的需认证兜底路由 → 匿名访问得 401(不是 502 透传)。
    [Fact]
    public async Task LocalLogos_Delete_NotAnonymous_RequiresAuth()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete,
            "/api/jobs/companies/local-logos/clearbit/example.com"));

        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GoogleAuth_Post_NotAnonymous_RequiresAuth()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/google/callback")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };

        var res = await client.SendAsync(req);

        res.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GoogleAuth_Get_IsRouted_WithoutToken()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/auth/google/status"));

        res.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        res.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Refresh_HasOwnBucket_NotExhaustedByLoginAttempts()
    {
        using var factory = new GatewayFactory();
        using var client = factory.CreateClient();

        // 先把登录桶(默认 20/分钟)打满
        HttpStatusCode loginLast = HttpStatusCode.OK;
        for (var i = 0; i < 21; i++)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            loginLast = (await client.SendAsync(req)).StatusCode;
        }
        loginLast.Should().Be(HttpStatusCode.TooManyRequests);

        // 刷新不应被登录桶挤出 429
        var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        var res = await client.SendAsync(refresh);

        res.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
    }
}
