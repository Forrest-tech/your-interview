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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;
using YourInterview.Services.Analytics.Api;
using YourInterview.Services.Analytics.Application;
using YourInterview.Services.Analytics.Infrastructure.Persistence;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Analytics.Tests;

[CollectionDefinition("AnalyticsWafEnv", DisableParallelization = true)]
public sealed class AnalyticsWafEnvCollection;

/// <summary>
/// S29(计划 §8 每服务一条):真实宿主管线下 Accept-Language: fr 时,校验失败(FluentValidation
/// 自定义文案)与上游不可达(500,Error.Unexpected 描述)的 ProblemDetails 文案为法语。
/// 说明:Analytics 没有任何返回 404 的业务路径(读模型查询无数据时回空集 200),
/// 故以"上游真源不可达"这一服务自产错误代替 not-found 一项(见 S29-analytics-inventory.md)。
/// </summary>
[Collection("AnalyticsWafEnv")]
public sealed class AnalyticsLocalizationApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s29-analytics-test-signing-key-0123456789abcdef";
    private const string Issuer = "your-interview.identity";
    private const string Audience = "your-interview.api";

    private WebApplicationFactory<AnalyticsController>? _factory;
    private HttpClient? _client;
    private bool _available;

    /// <summary>真源不可达(返回 null)—— 处理器据此回 Error.Unexpected。</summary>
    private sealed class UnreachableTruthSource : IKnowledgeTruthSource
    {
        public Task<IReadOnlyList<KnowledgeItemTruth>?> GetItemsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KnowledgeItemTruth>?>(null);
    }

    public async Task InitializeAsync()
    {
        await using (var db = new AnalyticsDbContext(
            new DbContextOptionsBuilder<AnalyticsDbContext>().UseNpgsql(Cs).Options))
        {
            try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
            catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        }
        if (!_available) return;

        var testBin = Path.GetDirectoryName(typeof(AnalyticsLocalizationApiTests).Assembly.Location)!;
        var appName = typeof(AnalyticsController).Assembly.GetName().Name;
        var depsTarget = Path.Combine(AppContext.BaseDirectory, $"{appName}.deps.json");
        if (!File.Exists(depsTarget)) File.Copy(Path.Combine(testBin, $"{appName}.deps.json"), depsTarget);

        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Messaging__Enabled", "false");
        Environment.SetEnvironmentVariable("ConnectionStrings__AnalyticsDb", Cs);

        _factory = new WebApplicationFactory<AnalyticsController>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                // EntryAssembly 扫描在测试宿主下扫不到本服务的 Handler / Validator,补注册本程序集。
                services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(GetRadarQuery).Assembly));
                services.AddValidatorsFromAssembly(typeof(GetRadarQuery).Assembly);
                services.AddScoped<IKnowledgeTruthSource, UnreachableTruthSource>();
            }));

        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(testBin);
            _client = _factory.CreateClient();
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
        }
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        Environment.SetEnvironmentVariable("Jwt__SigningKey", null);
        Environment.SetEnvironmentVariable("Messaging__Enabled", null);
        Environment.SetEnvironmentVariable("ConnectionStrings__AnalyticsDb", null);
        return Task.CompletedTask;
    }

    private static string Token()
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()),
            new(CustomClaims.Permission, Permissions.AnalyticsRead),
        };
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string path, string acceptLanguage)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        req.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
        var resp = await _client!.SendAsync(req);
        return (resp.StatusCode, await resp.Content.ReadFromJsonAsync<JsonElement>());
    }

    private static IEnumerable<string> AllErrorMessages(JsonElement body) =>
        body.GetProperty("errors").EnumerateObject().SelectMany(p => p.Value.EnumerateArray().Select(v => v.GetString()!));

    [Fact]
    public async Task Validation_French_CustomMessagesAreFrench()
    {
        if (!_available) return;
        var (status, radar) = await GetAsync("/api/analytics/radar?source=bogus", "fr");
        status.Should().Be(HttpStatusCode.BadRequest);
        radar.GetProperty("errors").GetProperty("Source")[0].GetString().Should().Be("Source de compétence inconnue.");

        var (status2, funnel) = await GetAsync("/api/analytics/funnel?from=2026-02-01&to=2026-01-01", "fr-FR");
        status2.Should().Be(HttpStatusCode.BadRequest);
        AllErrorMessages(funnel).Should().Contain("« from » ne peut pas être postérieur à « to ».");
    }

    [Fact]
    public async Task UpstreamUnavailable_French_DetailIsFrench_CodeUnchanged()
    {
        if (!_available) return;
        var (status, body) = await GetAsync("/api/analytics/reconcile", "fr");

        status.Should().Be(HttpStatusCode.InternalServerError);
        body.GetProperty("detail").GetString().Should().StartWith("La source Knowledge est inaccessible");
        body.GetProperty("code").GetString().Should().Be("Server.Unexpected");
    }

    [Fact]
    public async Task Validation_Chinese_FollowsHeader()
    {
        if (!_available) return;
        var (_, radar) = await GetAsync("/api/analytics/radar?source=bogus", "zh-CN,zh;q=0.9,en;q=0.5");
        radar.GetProperty("errors").GetProperty("Source")[0].GetString().Should().Be("未知能力来源");
    }
}
