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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using YourInterview.Services.Interviews.Api;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.Services.Interviews.Infrastructure.Services;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S02（计划 §8）：面试条目 DELETE 的 HTTP 宿主级授权。
/// 普通用户角色持有 interviews.write（不持有 interviews.delete），删自己的条目应 204；
/// 只有 interviews.read → 403；无 token → 401；删他人条目 → 404 且行未被删除（归属由处理器按 UserId 过滤）。
/// 宿主搭建与 StartTranscriptionApiTests 一致（同一 Collection，串行执行）。无沙盒 DB 时整类跳过。
/// </summary>
[Collection("InterviewsWafEnv")]
public sealed class DeleteAuthorizationApiTests : IAsyncLifetime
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

    private WebApplicationFactory<InterviewsController>? _factory;
    private HttpClient? _client;
    private InterviewsDbContext _db = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        // 与 RemindersApiTests 同口径:WAF 必须读测试库,绝不回落到 appsettings 的 127.0.0.1:5432(真实库)
        Environment.SetEnvironmentVariable("ConnectionStrings__InterviewsDb", Cs);
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(Cs).Options;
        _db = new InterviewsDbContext(opts, new TestCurrentUser());
        try { _available = await _db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (_available) await TestDbMigrator.MigrateOnceAsync(_db);
        if (!_available) return;

        // WAF 两处按宿主进程定位文件,xunit console 宿主下都偏离测试 bin:
        //  ① deps.json 按 AppContext.BaseDirectory(= runner 目录)找 —— 补拷过去;
        //  ② 内容根清单 MvcTestingAppManifest.json 按进程 CWD 相对查找,找不到即回落
        //     「向上找 .sln」而抛错 —— 建宿主期间临时把 CWD 切到测试 bin,建完恢复。
        // (VSTest/dotnet test 下 BaseDirectory/CWD 口径不同但两处文件都在测试 bin,同样成立。)
        var testBin = Path.GetDirectoryName(typeof(DeleteAuthorizationApiTests).Assembly.Location)!;
        var appName = typeof(InterviewsController).Assembly.GetName().Name;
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

        _factory = new WebApplicationFactory<InterviewsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    // EntryAssembly 扫描在测试宿主下扫不到 Interviews Handler,补注册本程序集。
                    services.AddMediatR(cfg =>
                        cfg.RegisterServicesFromAssembly(typeof(BeginTranscriptionCommand).Assembly));
                    // 摘除全部后台巡检/派发:它们连的是共享测试库、跨用户全表扫描,会抢走或改写其它测试类的行
                    // (复盘任务被认领、提醒被对账),造成别处偶发失败。派发本身非本票断言面。
                    var hosted = services.Where(d =>
                        d.ServiceType == typeof(IHostedService) &&
                        (d.ImplementationType == typeof(AnalysisJobDispatcher) ||
                         d.ImplementationType == typeof(AudioIntegritySweepService) ||
                         d.ImplementationType == typeof(QuestionReviewJobDispatcher) ||
                         d.ImplementationType == typeof(ReminderDueDispatcher))).ToList();
                    foreach (var d in hosted) services.Remove(d);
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
        Environment.SetEnvironmentVariable("ConnectionStrings__InterviewsDb", null);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", null);
        Environment.SetEnvironmentVariable("Messaging__Enabled", null);
        Environment.SetEnvironmentVariable("Mailbox__DataProtectionKeysDir", null);
        await _db.DisposeAsync();
    }

    private async Task<InterviewEntry> SeedEntryAsync(Guid userId)
    {
        var e = new InterviewEntry(Guid.NewGuid(), "S02-" + Guid.NewGuid().ToString("N")[..8], "Senior .NET Developer",
            userId: userId);
        _db.Entries.Add(e);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return e;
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
        var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/interviews/{id}");
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client!.SendAsync(req);
    }

    private static readonly string[] UserDefault =
        [Permissions.InterviewsRead, Permissions.InterviewsWrite, Permissions.InterviewsAnalyze];

    [Fact]
    public async Task Delete_OwnEntry_DefaultUserPermissions_Returns204_AndRemovesRow()
    {
        if (!_available) return;
        var entry = await SeedEntryAsync(Guid.Empty);

        var resp = await DeleteAsync(entry.Id, Token(Guid.Empty, UserDefault));

        resp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _db.ChangeTracker.Clear();
        (await _db.Entries.AnyAsync(x => x.Id == entry.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_ReadOnlyToken_Returns403_AndRowIntact()
    {
        if (!_available) return;
        var entry = await SeedEntryAsync(Guid.Empty);

        var resp = await DeleteAsync(entry.Id, Token(Guid.Empty, Permissions.InterviewsRead));

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _db.ChangeTracker.Clear();
        (await _db.Entries.AnyAsync(x => x.Id == entry.Id)).Should().BeTrue();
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
        (await _db.Entries.IgnoreQueryFilters().AnyAsync(x => x.Id == entry.Id)).Should().BeTrue();
    }
}
