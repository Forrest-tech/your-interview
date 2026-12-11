using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using YourInterview.Services.AiGateway.Api;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.AiGateway.Tests;

// ============================================================================
//  module-review 2026-12 · S03:/api/ai/internal/credentials/{kind} 的宿主级授权。
//  · 无 token → 401;
//  · 普通用户(无 ai.credentials.resolve)→ 403;
//  · 服务账号(持有 ai.credentials.resolve)→ 200,且返回形状正确(无数据时 hasKey=false)。
//  网关 404 由 Gateway.Tests 证明。
// ============================================================================
[Collection("AiGatewayWafEnv")]
public sealed class InternalCredentialApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s03-aigateway-internal-test-signing-key-0123456789";
    private const string Issuer = "your-interview.identity";
    private const string Audience = "your-interview.api";
    private const string MasterKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    private WebApplicationFactory<AiController>? _factory;
    private HttpClient? _client;

    public Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("ConnectionStrings__AiGatewayDb", Cs);
        Environment.SetEnvironmentVariable("Messaging__Enabled", "false");
        Environment.SetEnvironmentVariable("Credentials__MasterKey", MasterKey);
        // EntryAssembly 扫描在测试宿主下扫不到 AiGateway Handler,与 SettingsWriteApiTests 同口径补注册。
        _factory = new WebApplicationFactory<AiController>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddMediatR(cfg =>
                    cfg.RegisterServicesFromAssembly(typeof(YourInterview.Services.AiGateway.Application.ResolveCredentialQuery).Assembly))));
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
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()) };
        claims.AddRange(permissions.Select(p => new Claim(CustomClaims.Permission, p)));
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private Task<HttpResponseMessage> GetCredentialAsync(string? token)
    {
        var req = new HttpRequestMessage(HttpMethod.Get,
            $"/api/ai/internal/credentials/llm?ownerUserId={Guid.NewGuid():D}");
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client!.SendAsync(req);
    }

    [Fact]
    public async Task NoToken_Is401()
    {
        using var resp = await GetCredentialAsync(null);
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task HumanUserWithoutResolvePermission_Is403()
    {
        // 普通用户默认权限集合(不含 ai.credentials.resolve)
        var userPerms = Roles.DefaultPermissions[Roles.User];
        userPerms.Should().NotContain(Permissions.AiCredentialsResolve);

        using var resp = await GetCredentialAsync(Token(userPerms));
        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ServiceAccountWithResolvePermission_Is200WithShape()
    {
        var servicePerms = Roles.DefaultPermissions[Roles.Service];
        servicePerms.Should().Contain(Permissions.AiCredentialsResolve);

        using var resp = await GetCredentialAsync(Token(servicePerms));

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("\"kind\":\"llm\"");
        body.Should().Contain("\"hasKey\":false");
    }
}
