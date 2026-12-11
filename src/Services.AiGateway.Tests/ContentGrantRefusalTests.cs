using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MediatR;
using Microsoft.IdentityModel.Tokens;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.AiGateway.Api;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.AiGateway.Tests;

/// <summary>
/// S09:AiGateway 永不接受管理员内容查看授权(密钥不可经授权查看)。
/// 授权令牌对 GET /api/ai/settings 必须得到 403 admin.grantNotAllowed,而不是进入业务。
/// </summary>
[Collection("AiGatewayWafEnv")]
public sealed class ContentGrantRefusalTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s09-aigateway-test-signing-key-0123456789abcdef";
    private const string Issuer = "your-interview.identity";
    private const string Audience = "your-interview.api";

    private WebApplicationFactory<AiController>? _factory;
    private HttpClient? _client;

    public Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("ConnectionStrings__AiGatewayDb", Cs);
        Environment.SetEnvironmentVariable("Messaging__Enabled", "false");
        Environment.SetEnvironmentVariable("Credentials__MasterKey", "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=");
        _factory = new WebApplicationFactory<AiController>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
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

    private static string GrantToken()
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()),
            new("act", Guid.NewGuid().ToString()),
            new(ContentGrantClaims.ViewGrant, Guid.NewGuid().ToString()),
            new(CustomClaims.Permission, Permissions.SettingsWrite),
            new(CustomClaims.Permission, Permissions.MockRead)
        };
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddMinutes(30), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    [Fact]
    public async Task GrantToken_OnAiSettings_Returns403_NotAllowed()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/ai/settings");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", GrantToken());

        var resp = await _client!.SendAsync(req);

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("code").GetString().Should().Be("admin.grantNotAllowed");
    }
}
