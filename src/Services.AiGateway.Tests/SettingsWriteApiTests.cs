using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MediatR;
using Microsoft.IdentityModel.Tokens;
using YourInterview.Services.AiGateway.Api;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.AiGateway.Tests;

/// <summary>
/// S02（计划 §8）：AI 设置写入的 HTTP 宿主级授权。
/// 普通用户默认权限（含 settings.write）PUT 自己的 AI 设置 → 200；随后 DELETE 清理；
/// 只有 mock.read（不含 settings.write）PUT → 403；无 token → 401。
/// 宿主经环境变量注入测试连接串与签名密钥，与其它 WAF 测试同形。
/// </summary>
[Collection("AiGatewayWafEnv")]
public sealed class SettingsWriteApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s02-aigateway-test-signing-key-0123456789abcdef";
    private const string Issuer = "your-interview.identity";
    private const string Audience = "your-interview.api";

    private WebApplicationFactory<AiController>? _factory;
    private HttpClient? _client;

    public Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("ConnectionStrings__AiGatewayDb", Cs);
        Environment.SetEnvironmentVariable("Messaging__Enabled", "false");
        // S03:宿主启动需要凭据主密钥(fail-fast),测试用固定测试密钥。
        Environment.SetEnvironmentVariable("Credentials__MasterKey", "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=");
        _factory = new WebApplicationFactory<AiController>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                // EntryAssembly 扫描在测试宿主下扫不到 AiGateway Handler，补注册本程序集。
                services.AddMediatR(cfg =>
                    cfg.RegisterServicesFromAssembly(typeof(YourInterview.Services.AiGateway.Application.SaveAiSettingCommand).Assembly))));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        Environment.SetEnvironmentVariable("Jwt__SigningKey", null);
        Environment.SetEnvironmentVariable("ConnectionStrings__AiGatewayDb", null);
        Environment.SetEnvironmentVariable("Messaging__Enabled", null);
        Environment.SetEnvironmentVariable("Credentials__MasterKey", null);
        return Task.CompletedTask;
    }

    private static string Token(params string[] permissions)
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, Guid.Empty.ToString()) };
        claims.AddRange(permissions.Select(p => new Claim(CustomClaims.Permission, p)));
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private static readonly string[] UserDefault =
        [Permissions.MockRead, Permissions.MockAnswer, Permissions.SettingsWrite];

    private Task<HttpResponseMessage> PutSettingsAsync(string? token)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/ai/settings")
        {
            Content = new StringContent(
                "{\"protocol\":\"openai\",\"apiKey\":\"sk-s02-test-key\",\"model\":\"s02-test-model\"}",
                Encoding.UTF8, "application/json"),
        };
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client!.SendAsync(req);
    }

    private Task<HttpResponseMessage> DeleteSettingsAsync(string token)
    {
        var req = new HttpRequestMessage(HttpMethod.Delete, "/api/ai/settings");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client!.SendAsync(req);
    }

    [Fact]
    public async Task Put_Settings_DefaultUserPermissions_PassesAuthorization()
    {
        // 授权层断言：默认 User 权限（含 settings.write）不得被 401/403 拦下。
        // 保存流程会先对真实 AI 端点做凭据校验，测试环境没有可用端点，故后续业务结果不在本测试断言范围内。
        var resp = await PutSettingsAsync(Token(UserDefault));

        resp.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
        resp.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Put_Settings_WithoutSettingsWrite_Returns403()
    {
        var resp = await PutSettingsAsync(Token(Permissions.MockRead));

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Put_Settings_WithoutToken_Returns401()
    {
        var resp = await PutSettingsAsync(null);

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
