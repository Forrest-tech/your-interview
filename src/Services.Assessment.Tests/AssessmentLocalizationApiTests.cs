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
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;
using YourInterview.Services.Assessment.Api;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Infrastructure.Dictionary;
using YourInterview.Services.Assessment.Infrastructure.Persistence;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Assessment.Tests;

[CollectionDefinition("AssessmentWafEnv", DisableParallelization = true)]
public sealed class AssessmentWafEnvCollection;

/// <summary>
/// S29(计划 §8 每服务一条):真实宿主管线下 Accept-Language: fr 时,
/// 校验失败(处理器 Error.Validation、FluentValidation 自定义文案、控制器字段校验)
/// 与资源不存在(404)的 ProblemDetails 文案为法语;code 保持历史值。
/// 宿主经环境变量注入测试库连接串(只用 5434 测试库)与签名密钥,与其它服务的 WAF 测试同形。
/// </summary>
[Collection("AssessmentWafEnv")]
public sealed class AssessmentLocalizationApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s29-assessment-test-signing-key-0123456789abcdef";
    private const string Issuer = "your-interview.identity";
    private const string Audience = "your-interview.api";

    private WebApplicationFactory<AssessmentController>? _factory;
    private HttpClient? _client;
    private bool _available;

    public async Task InitializeAsync()
    {
        await using (var db = new AssessmentDbContext(
            new DbContextOptionsBuilder<AssessmentDbContext>().UseNpgsql(Cs).Options))
        {
            try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
            catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        }
        if (!_available) return;

        // WAF 宿主定位适配(同 Jobs DeleteAuthorizationApiTests):deps.json 补拷到 runner 目录;建宿主期间 CWD 切测试 bin。
        var testBin = Path.GetDirectoryName(typeof(AssessmentLocalizationApiTests).Assembly.Location)!;
        var appName = typeof(AssessmentController).Assembly.GetName().Name;
        var depsTarget = Path.Combine(AppContext.BaseDirectory, $"{appName}.deps.json");
        if (!File.Exists(depsTarget)) File.Copy(Path.Combine(testBin, $"{appName}.deps.json"), depsTarget);

        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Messaging__Enabled", "false");
        Environment.SetEnvironmentVariable("ConnectionStrings__AssessmentDb", Cs);

        _factory = new WebApplicationFactory<AssessmentController>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                // EntryAssembly 扫描在测试宿主下扫不到本服务的 Handler / Validator,补注册本程序集。
                services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(CreateSessionCommand).Assembly));
                services.AddValidatorsFromAssembly(typeof(CreateSessionCommand).Assembly);
                // 词典预热与本测试无关,去掉以免拖慢宿主启动。
                var warmup = services.Where(d => d.ServiceType == typeof(IHostedService)
                    && d.ImplementationType == typeof(DictionaryWarmupHostedService)).ToList();
                foreach (var d in warmup) services.Remove(d);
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
        Environment.SetEnvironmentVariable("ConnectionStrings__AssessmentDb", null);
        return Task.CompletedTask;
    }

    private static string Token()
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()) };
        claims.AddRange(new[] { Permissions.MockRead, Permissions.MockAnswer, Permissions.MockManage }
            .Select(p => new Claim(CustomClaims.Permission, p)));
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, object? body, string acceptLanguage)
    {
        var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = JsonContent.Create(body);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        req.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
        var resp = await _client!.SendAsync(req);
        var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
        return (resp.StatusCode, json);
    }

    [Fact]
    public async Task NotFound_French_DetailIsFrench_CodeUnchanged()
    {
        if (!_available) return;
        var (status, body) = await SendAsync(HttpMethod.Get, $"/api/assessment/sessions/{Guid.NewGuid()}", null, "fr");

        status.Should().Be(HttpStatusCode.NotFound);
        body.GetProperty("detail").GetString().Should().Be("Session de simulation introuvable.");
        body.GetProperty("code").GetString().Should().Be("模拟练习.NotFound");
    }

    [Fact]
    public async Task HandlerValidation_French_DetailIsFrench_CodeUnchanged()
    {
        if (!_available) return;
        var (status, body) = await SendAsync(HttpMethod.Post, "/api/assessment/categories", new { name = "  " }, "fr-CA,fr;q=0.9");

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("detail").GetString().Should().Be("Le nom de la catégorie ne peut pas être vide.");
        body.GetProperty("code").GetString().Should().Be("category.name");
    }

    [Fact]
    public async Task FluentValidation_French_CustomMessageIsFrench()
    {
        if (!_available) return;
        var (status, body) = await SendAsync(HttpMethod.Post, "/api/assessment/sessions",
            new { title = "s29", mode = "TopicDrill", targetQuestionCount = 3 }, "fr");

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errors").GetProperty("Topic")[0].GetString()
            .Should().Be("Un entraînement thématique nécessite un sujet (Topic).");
    }

    [Fact]
    public async Task ControllerFieldValidation_ChineseAndEnglish_FollowHeader()
    {
        if (!_available) return;
        var (_, zh) = await SendAsync(HttpMethod.Post, "/api/assessment/sessions",
            new { title = "s29", mode = "Nope" }, "zh-CN");
        zh.GetProperty("errors").GetProperty("Mode")[0].GetString().Should().StartWith("不支持的练习模式 'Nope'");

        var (_, en) = await SendAsync(HttpMethod.Post, "/api/assessment/sessions",
            new { title = "s29", mode = "Nope" }, "en-US");
        en.GetProperty("errors").GetProperty("Mode")[0].GetString().Should().StartWith("Unsupported practice mode 'Nope'");
    }
}
