using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Jobs.Api;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.Services.Jobs.Localization;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>S29 Jobs 消息本地化:resx 三语完整性与占位符一致(纯单测)。</summary>
public sealed class S29ResxCompletenessTests
{
    private static readonly Regex Placeholder = new(@"\{[A-Za-z0-9]+\}", RegexOptions.Compiled);

    [Fact]
    public void Every_key_exists_in_en_zh_and_fr()
    {
        var en = JobsMessages.KeysOf(MessageCatalog.English);
        en.Should().NotBeEmpty();
        foreach (var language in new[] { MessageCatalog.ChineseSimplified, MessageCatalog.French })
        {
            var other = JobsMessages.KeysOf(language);
            other.Except(en).Should().BeEmpty($"{language} 不得有 en 之外的键");
            en.Except(other).Should().BeEmpty($"{language} 缺键");
        }
    }

    [Fact]
    public void Every_value_is_non_empty_and_keeps_the_same_placeholders()
    {
        foreach (var key in JobsMessages.KeysOf(MessageCatalog.English))
        {
            var enText = JobsMessages.Lookup(key, MessageCatalog.English)!;
            var expected = Placeholder.Matches(enText).Select(m => m.Value).OrderBy(x => x).ToArray();
            foreach (var language in MessageCatalog.SupportedLanguages)
            {
                var text = JobsMessages.Lookup(key, language);
                text.Should().NotBeNullOrWhiteSpace($"{language}:{key}");
                Placeholder.Matches(text!).Select(m => m.Value).OrderBy(x => x).ToArray()
                    .Should().Equal(expected, $"{language}:{key} 的占位符须与 en 一致");
            }
        }
    }

    [Fact]
    public void Keys_use_the_service_prefix()
    {
        JobsMessages.KeysOf(MessageCatalog.English).Should().OnlyContain(k => k.StartsWith("jobs."));
    }

    [Fact]
    public void Not_found_keeps_its_legacy_code_and_follows_the_language()
    {
        RequestLanguage.Value = MessageCatalog.French;
        try
        {
            var error = JobsMessages.ApplicationNotFound();
            error.Code.Should().Be("投递记录.NotFound", "错误码保持历史值不变");
            error.Description.Should().Be("Candidature introuvable.");
        }
        finally { RequestLanguage.Value = MessageCatalog.English; }
        JobsMessages.Resolve("jobs.notFound.company", "de").Should().Be("Company not found.");
    }
}

/// <summary>
/// S29 宿主级:Accept-Language: fr 下,校验失败(FluentValidation 与 Result 校验错误两条路)
/// 与 404 的文案为法语,code 不变。DB 不可达时跳过(REQUIRE_TEST_DB=1 时失败)。
/// </summary>
[Collection("JobsWafEnv")]
public sealed class S29LocalizedApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s29-jobs-host-test-signing-key-0123456789abcdef";
    private const string Issuer = "your-interview.identity";
    private const string Audience = "your-interview.api";

    private static readonly Guid User = Guid.NewGuid();

    private WebApplicationFactory<JobsController>? _factory;
    private HttpClient? _client;
    private bool _available;

    public async Task InitializeAsync()
    {
        await using var db = new JobsDbContext(
            new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options, new TestCurrentUser(User));
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (!_available) return;

        // WAF 宿主定位适配同 DeleteAuthorizationApiTests(票115/票68)。
        var testBin = Path.GetDirectoryName(typeof(S29LocalizedApiTests).Assembly.Location)!;
        var appName = typeof(JobsController).Assembly.GetName().Name;
        var depsTarget = Path.Combine(AppContext.BaseDirectory, $"{appName}.deps.json");
        if (!File.Exists(depsTarget)) File.Copy(Path.Combine(testBin, $"{appName}.deps.json"), depsTarget);

        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Messaging__Enabled", "false");
        Environment.SetEnvironmentVariable("ConnectionStrings__Jobs", Cs);

        _factory = new WebApplicationFactory<JobsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    // 测试宿主的入口程序集不是 Jobs:补注册 MediatR 处理器与 FluentValidation 校验器
                    services.AddMediatR(cfg =>
                        cfg.RegisterServicesFromAssembly(typeof(CreateCompanyCommand).Assembly));
                    services.AddValidatorsFromAssembly(typeof(CreateCompanyCommand).Assembly);
                });
            });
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
        Environment.SetEnvironmentVariable("ConnectionStrings__Jobs", null);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Validation_failure_is_french_for_accept_language_fr()
    {
        if (!_available) return;

        // FluentValidation 路径:公司名为空 → 400,title 与字段消息为法语(不落库)
        var empty = await Send(HttpMethod.Post, "/api/jobs/companies", "fr",
            new { name = "", companyType = "Unknown" });
        empty.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await Json(empty);
        body.GetProperty("title").GetString().Should().Be("Une ou plusieurs erreurs de validation se sont produites.");
        body.GetProperty("errors").GetProperty("Name").EnumerateArray().Select(e => e.GetString())
            .Should().Equal("Le nom de l'entreprise est obligatoire.");

        // Result 校验错误路径:粘贴内容为空 → 400,detail 法语,code 不变
        var parse = await Send(HttpMethod.Post, "/api/jobs/parse-jd", "fr", new { raw = "   ", useAi = false });
        parse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await Json(parse);
        problem.GetProperty("code").GetString().Should().Be("Parse.Empty");
        problem.GetProperty("detail").GetString().Should().Be("Le contenu collé est vide.");
    }

    [Fact]
    public async Task Not_found_is_french_for_accept_language_fr()
    {
        if (!_available) return;

        var response = await Send(HttpMethod.Get, $"/api/jobs/applications/{Guid.NewGuid()}", "fr", body: null);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var problem = await Json(response);
        problem.GetProperty("code").GetString().Should().Be("投递记录.NotFound");
        problem.GetProperty("detail").GetString().Should().Be("Candidature introuvable.");
    }

    [Fact]
    public async Task Same_not_found_follows_the_request_language()
    {
        if (!_available) return;

        async Task<string?> DetailFor(string? language)
        {
            var r = await Send(HttpMethod.Get, $"/api/jobs/applications/{Guid.NewGuid()}", language, body: null);
            r.StatusCode.Should().Be(HttpStatusCode.NotFound);
            return (await Json(r)).GetProperty("detail").GetString();
        }

        (await DetailFor("zh-CN,zh;q=0.9")).Should().Be("投递记录不存在");
        (await DetailFor(null)).Should().Be("Application not found.");
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string? language, object? body)
    {
        using var request = new HttpRequestMessage(method, url);
        if (language is not null) request.Headers.TryAddWithoutValidation("Accept-Language", language);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client!.SendAsync(request);
    }

    private static string Token()
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, User.ToString()) };
        claims.AddRange(Roles.DefaultPermissions[Roles.User].Select(p => new Claim(CustomClaims.Permission, p)));
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
}
