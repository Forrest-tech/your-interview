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

/// <summary>
/// S24 §11 缺口:HTTP 层 400 —— 公司风格 / 完整模拟建会话必须绑定投递。
/// 走真实宿主管线(WebApplicationFactory + JWT),断言状态码 400 与 ProblemDetails 的 code
/// "mock.applicationRequired"。与 AssessmentLocalizationApiTests 同形:测试库经环境变量注入,
/// 只用 5434 测试库;库不可达时按 TestDbGate 跳过(REQUIRE_TEST_DB=1 时失败)。
/// 同 "AssessmentWafEnv" 集合串行,避免与其它 WAF 宿主争用进程级环境变量。
/// </summary>
[Collection("AssessmentWafEnv")]
public sealed class S24MockContextHttpTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s24-assessment-http-test-signing-key-0123456789abcdef";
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

        // WAF 宿主定位适配(同 AssessmentLocalizationApiTests):deps.json 补拷到 runner 目录;建宿主期间 CWD 切测试 bin。
        var testBin = Path.GetDirectoryName(typeof(S24MockContextHttpTests).Assembly.Location)!;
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

    [Theory]
    [InlineData("CompanyStyle", "Geotab")]
    [InlineData("FullLoop", null)]
    public async Task CreateSession_ContextModeWithoutApplicationId_Returns400WithCode(string mode, string? companyStyle)
    {
        if (!_available) return;

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/assessment/sessions")
        {
            Content = JsonContent.Create(new
            {
                title = "s24-http",
                mode,
                companyStyle,
                targetQuestionCount = 3,
                language = "en",
            })
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        var resp = await _client!.SendAsync(req);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>();

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("code").GetString().Should().Be("mock.applicationRequired");
    }
}
