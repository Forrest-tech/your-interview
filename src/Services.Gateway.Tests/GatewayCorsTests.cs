using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace YourInterview.Services.Gateway.Tests;

/// <summary>
/// S26:网关 CORS 策略。只有网关处理浏览器 Origin;白名单只来自 Cors:AllowedOrigins;
/// 生产白名单为空必须启动失败;永不接受通配(与 AllowCredentials 组合)。
/// 预检请求(OPTIONS)在网关 CORS 中间件处短路,不会打到下游,因此无需下游服务。
/// </summary>
public sealed class GatewayCorsTests
{
    private const string SigningKey = "s26-gateway-cors-test-signing-key-0123456789abcdef";
    private const string PublicOrigin = "https://app.example.test";

    private sealed class DevFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
            => builder.UseSetting("Jwt:SigningKey", SigningKey);
    }

    private sealed class ProdFactory(params (string Key, string Value)[] settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Jwt:SigningKey", SigningKey);
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
        }
    }

    private static HttpRequestMessage Preflight(string origin)
    {
        var req = new HttpRequestMessage(HttpMethod.Options, "/api/jobs/x");
        req.Headers.TryAddWithoutValidation("Origin", origin);
        req.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
        return req;
    }

    [Fact]
    public async Task Preflight_FromLocalDevOrigin_InDevelopment_ReturnsCorsHeaders()
    {
        using var factory = new DevFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Preflight("http://localhost:4200"));

        res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        res.Headers.GetValues("Access-Control-Allow-Origin").Should().Contain("http://localhost:4200");
        res.Headers.GetValues("Access-Control-Allow-Credentials").Should().Contain("true");
    }

    [Fact]
    public async Task Preflight_FromUnknownOrigin_GetsNoCorsHeaders()
    {
        using var factory = new DevFactory();
        using var client = factory.CreateClient();

        var res = await client.SendAsync(Preflight("https://evil.example.test"));

        res.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        res.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
    }

    [Fact]
    public async Task Production_UsesOriginsFromConfiguration_AndRejectsLocalhost()
    {
        using var factory = new ProdFactory(("Cors:AllowedOrigins:0", PublicOrigin));
        using var client = factory.CreateClient();

        var allowed = await client.SendAsync(Preflight(PublicOrigin));
        allowed.Headers.GetValues("Access-Control-Allow-Origin").Should().Contain(PublicOrigin);

        var localhost = await client.SendAsync(Preflight("http://localhost:4200"));
        localhost.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public void Production_WithEmptyOrigins_FailsAtStartup()
    {
        using var factory = new ProdFactory();

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>().Which.ToString().Should().Contain("Cors:AllowedOrigins is empty");
    }

    [Fact]
    public void Configured_WildcardOrigin_FailsAtStartup()
    {
        using var factory = new ProdFactory(("Cors:AllowedOrigins:0", "*"));

        var act = () => factory.CreateClient();

        act.Should().Throw<Exception>().Which.ToString().Should().Contain("must not contain wildcards");
    }
}
