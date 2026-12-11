using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;
using YourInterview.Services.AiGateway.Api;
using YourInterview.Services.AiGateway.Application;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.AiGateway.Tests;

/// <summary>
/// S29(计划 §8 每服务一条):真实宿主管线下 Accept-Language: fr 时,
/// FluentValidation 自定义文案与处理器 Error.Validation 的 ProblemDetails.detail 为法语,code 不变。
/// 说明:AiGateway 没有任何返回 404 的业务路径(凭据/设置读取无数据时回空状态 200,删除幂等),
/// 故 not-found 一项以第二类校验失败(处理器级 Speech.KeyEmpty)代替,见 S29-aigateway-inventory.md。
/// </summary>
[Collection("AiGatewayWafEnv")]
public sealed class AiGatewayLocalizationApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s29-aigateway-test-signing-key-0123456789abcdef";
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
            {
                services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(SaveAiSettingCommand).Assembly));
                services.AddValidatorsFromAssembly(typeof(SaveAiSettingCommand).Assembly);
            }));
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

    private static string Token()
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()) };
        claims.AddRange(new[] { Permissions.MockRead, Permissions.MockAnswer, Permissions.SettingsWrite }
            .Select(p => new Claim(CustomClaims.Permission, p)));
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds));
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, object body, string acceptLanguage)
    {
        var req = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        req.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
        var resp = await _client!.SendAsync(req);
        return (resp.StatusCode, await resp.Content.ReadFromJsonAsync<JsonElement>());
    }

    [Fact]
    public async Task FluentValidation_French_CustomMessageIsFrench()
    {
        var (status, body) = await SendAsync(HttpMethod.Put, "/api/ai/settings",
            new { protocol = "openai", apiKey = "sk-s29", model = "" }, "fr");

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errors").GetProperty("Model")[0].GetString()
            .Should().Be("Le nom du modèle ne peut pas être vide.");
    }

    [Fact]
    public async Task HandlerValidation_French_DetailIsFrench_CodeUnchanged()
    {
        var (status, body) = await SendAsync(HttpMethod.Post, "/api/ai/speech/test-credential",
            new { key = "", region = "canadacentral" }, "fr-CA,fr;q=0.8");

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("detail").GetString().Should().Be("La clé ne peut pas être vide.");
        body.GetProperty("code").GetString().Should().Be("Speech.KeyEmpty");
    }

    [Fact]
    public async Task HandlerValidation_ChineseAndEnglish_FollowHeader()
    {
        var (_, zh) = await SendAsync(HttpMethod.Post, "/api/ai/speech/test-credential",
            new { key = "", region = "x" }, "zh-CN");
        zh.GetProperty("detail").GetString().Should().Be("密钥不能为空。");
        var (_, en) = await SendAsync(HttpMethod.Post, "/api/ai/speech/test-credential",
            new { key = "", region = "x" }, "en");
        en.GetProperty("detail").GetString().Should().Be("The key cannot be empty.");
    }
}
