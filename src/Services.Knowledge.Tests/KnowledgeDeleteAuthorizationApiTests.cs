using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using YourInterview.Services.Knowledge.Api;
using YourInterview.Services.Knowledge.Application;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// S02（计划 §8）：知识点 DELETE 的 HTTP 宿主级授权。
/// 普通用户角色持有 interviews.write（不持有 interviews.delete），删自己的条目应 204；
/// 只有 interviews.read → 403；无 token → 401；删他人条目 → 404 且行未被删除（归属由处理器按 UserId 过滤）。
/// 宿主搭建与 StartTranscriptionApiTests 一致（同一 Collection，串行执行）。无沙盒 DB 时整类跳过。
/// </summary>
[Collection("KnowledgeWafEnv")]
public sealed class KnowledgeDeleteAuthorizationApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    // 票 168:必须与 RemindersApiTests 的 SigningKey 取同一值。两类同属
    // Interviews.Tests 程序集、同进程,各自 Initialize/Dispose 都写/清进程级
    // Jwt__SigningKey;WAF 在 CreateClient 建厂时急切快照环境变量,xUnit 跨类并行
    // 下一方可能快照到另一方的值(或被清空),导致其全部请求 401(空体)/500,
    // 在 Reminders 侧表现为 ForRound EnumerateArray 抛错。改任一处的值必须同步改另一处。
    private const string SigningKey = "cal2-host-test-signing-key-0123456789abcdef";
    private const string Issuer = "your-interview.identity";
    private const string Audience = "your-interview.api";

    private WebApplicationFactory<KnowledgeController>? _factory;
    private HttpClient? _client;
    private KnowledgeDbContext _db = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        // 与 RemindersApiTests 同口径:WAF 必须读测试库,绝不回落到 appsettings 的 127.0.0.1:5432(真实库)
        Environment.SetEnvironmentVariable("ConnectionStrings__KnowledgeDb", Cs);
        var opts = new DbContextOptionsBuilder<KnowledgeDbContext>().UseNpgsql(Cs).Options;
        _db = new KnowledgeDbContext(opts, new TestCurrentUser(Guid.Empty));
        try { _available = await _db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (!_available) return;

        // WAF 两处按宿主进程定位文件,xunit console 宿主下都偏离测试 bin:
        //  ① deps.json 按 AppContext.BaseDirectory(= runner 目录)找 —— 补拷过去;
        //  ② 内容根清单 MvcTestingAppManifest.json 按进程 CWD 相对查找,找不到即回落
        //     「向上找 .sln」而抛错 —— 建宿主期间临时把 CWD 切到测试 bin,建完恢复。
        // (VSTest/dotnet test 下 BaseDirectory/CWD 口径不同但两处文件都在测试 bin,同样成立。)
        var testBin = Path.GetDirectoryName(typeof(KnowledgeDeleteAuthorizationApiTests).Assembly.Location)!;
        var appName = typeof(KnowledgeController).Assembly.GetName().Name;
        var depsTarget = Path.Combine(AppContext.BaseDirectory, $"{appName}.deps.json");
        if (!File.Exists(depsTarget)) File.Copy(Path.Combine(testBin, $"{appName}.deps.json"), depsTarget);

        // 配置覆盖走环境变量而非 ConfigureAppConfiguration 内存源:WAF 延迟宿主下内存源
        // 只对懒求值(JWT 校验)生效,Program 对 Messaging:Enabled 的急切读取会读穿到
        // appsettings 的 true(实测真总线被注册);环境变量由 CreateBuilder 急切加载,两头都稳。
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Messaging__Enabled", "false");
        Environment.SetEnvironmentVariable("Mailbox__DataProtectionKeysDir",
            Path.Combine(Path.GetTempPath(), "your-interview-tests", "starttranscription-mailbox-keys"));
        // 票 242：密钥目录走本类临时目录，不依赖 Program 默认路径。
        // 跨类并行下进程级环境变量可能被另一类覆盖/清空（见 SigningKey 注释），
        // 但回落目标是主机可写默认目录，竞态也不会重现 /app 建目录失败。

        _factory = new WebApplicationFactory<KnowledgeController>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    // EntryAssembly 扫描在测试宿主下扫不到 Interviews Handler,补注册本程序集。
                    services.AddMediatR(cfg =>
                        cfg.RegisterServicesFromAssembly(typeof(DeleteKnowledgeCommand).Assembly));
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

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        Environment.SetEnvironmentVariable("ConnectionStrings__KnowledgeDb", null);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", null);
        Environment.SetEnvironmentVariable("Messaging__Enabled", null);
        Environment.SetEnvironmentVariable("Mailbox__DataProtectionKeysDir", null);
        await _db.DisposeAsync();
    }

    private async Task<KnowledgeItem> SeedEntryAsync(Guid userId)
    {
        var e = new KnowledgeItem("S02-" + Guid.NewGuid().ToString("N")[..8], "C#", "什么是 record？", userId: userId);
        await AddItemAsync(e);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return e;
    }


    /// <summary>S19:卡片必须挂分类才能落库;测试直接造卡时经 KnowledgeCategoryOps 解析分类。</summary>
    private async Task AddItemAsync(KnowledgeItem item)
    {
        var cat = await KnowledgeCategoryOps.ResolveAsync(_db, item.UserId, item.Topic, default);
        KnowledgeCategoryOps.Assign(item, cat);
        _db.Items.Add(item);
    }

    private static string Token(Guid sub, params string[] permissions)
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, sub.ToString()) };
        claims.AddRange(permissions.Select(p => new Claim(CustomClaims.Permission, p)));
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private Task<HttpResponseMessage> DeleteAsync(Guid id, string? token)
    {
        var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/knowledge/{id}");
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client!.SendAsync(req);
    }

    private static readonly string[] UserDefault =
        [Permissions.KnowledgeRead, Permissions.KnowledgeWrite];

    [Fact]
    public async Task Delete_OwnEntry_DefaultUserPermissions_Returns204_AndRemovesRow()
    {
        if (!_available) return;
        var entry = await SeedEntryAsync(Guid.Empty);

        var resp = await DeleteAsync(entry.Id, Token(Guid.Empty, UserDefault));

        resp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _db.ChangeTracker.Clear();
        (await _db.Items.AnyAsync(x => x.Id == entry.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_ReadOnlyToken_Returns403_AndRowIntact()
    {
        if (!_available) return;
        var entry = await SeedEntryAsync(Guid.Empty);

        var resp = await DeleteAsync(entry.Id, Token(Guid.Empty, Permissions.KnowledgeRead));

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _db.ChangeTracker.Clear();
        (await _db.Items.AnyAsync(x => x.Id == entry.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_WithoutToken_Returns401()
    {
        if (!_available) return;
        var entry = await SeedEntryAsync(Guid.Empty);

        var resp = await DeleteAsync(entry.Id, null);

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Delete_OtherUsersEntry_Returns404_AndRowIntact()
    {
        if (!_available) return;
        var other = Guid.NewGuid();
        var entry = await SeedEntryAsync(other);

        var resp = await DeleteAsync(entry.Id, Token(Guid.Empty, UserDefault));

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _db.ChangeTracker.Clear();
        (await _db.Items.IgnoreQueryFilters().AnyAsync(x => x.Id == entry.Id)).Should().BeTrue();
    }

    // ---------------- S29:Accept-Language 本地化 detail ----------------

    private Task<HttpResponseMessage> GetWithLanguageAsync(string url, string acceptLanguage)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(Guid.Empty, UserDefault));
        req.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
        return _client!.SendAsync(req);
    }

    private static async Task<JsonElement> ProblemBodyAsync(HttpResponseMessage resp)
    {
        resp.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
    }

    [Fact]
    public async Task AcceptLanguageFr_NotFound_DetailIsFrench_CodeUnchanged()
    {
        if (!_available) return;

        var resp = await GetWithLanguageAsync($"/api/knowledge/{Guid.NewGuid()}", "fr-CA,fr;q=0.9");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await ProblemBodyAsync(resp);
        body.GetProperty("detail").GetString().Should().Be("Fiche de connaissance introuvable.");
        body.GetProperty("code").GetString().Should().Be("知识点.NotFound");
    }

    [Fact]
    public async Task AcceptLanguageFr_ValidationFailure_DetailIsFrench_CodeUnchanged()
    {
        if (!_available) return;

        var resp = await GetWithLanguageAsync("/api/knowledge/suggestions?status=bogus", "fr");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await ProblemBodyAsync(resp);
        body.GetProperty("detail").GetString().Should()
            .Be("status doit valoir pending, accepted, dismissed ou all.");
        body.GetProperty("code").GetString().Should().Be("Suggestion.BadStatus");
    }

    [Fact]
    public async Task NoAcceptLanguage_NotFound_DetailIsEnglish()
    {
        if (!_available) return;
        var req = new HttpRequestMessage(HttpMethod.Get, $"/api/knowledge/{Guid.NewGuid()}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(Guid.Empty, UserDefault));

        var resp = await _client!.SendAsync(req);

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ProblemBodyAsync(resp)).GetProperty("detail").GetString().Should().Be("Knowledge item not found.");
    }
}
