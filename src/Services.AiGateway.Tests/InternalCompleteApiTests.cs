using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using YourInterview.Services.AiGateway.Api;
using YourInterview.Services.AiGateway.Infrastructure.Storage;
using YourInterview.SharedContracts.Ai;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.AiGateway.Tests;

// ============================================================================
//  module-review 2026-12 · S20:POST /api/ai/internal/complete 的服务间授权与密钥不外泄。
//  · 无 token → 401;签名不对的 token → 401;
//  · 普通用户(无 ai.credentials.resolve)→ 403;
//  · 服务账号正确 token → 进入处理器(不是 401/403),返回文本,但响应与日志里绝不出现用户密钥明文。
//  密钥与 LLM 客户端用测试替身(IAiKeyProvider),避免真实外呼;密钥明文只在替身内部持有。
// ============================================================================
[Collection("AiGatewayWafEnv")]
public sealed class InternalCompleteApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "s20-aigateway-internal-complete-test-key-0123456789";
    private const string Issuer = "your-interview.identity";
    private const string Audience = "your-interview.api";
    private const string MasterKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    /// <summary>用户密钥明文(替身内部持有,绝不应出现在响应或日志里)。</summary>
    private const string UserKeySecret = "sk-s20-user-secret-DO-NOT-LEAK-7f3a9c";
    private static readonly Guid KeyedUser = Guid.Parse("20202020-2020-2020-2020-202020202020");
    private static readonly Guid UnkeyedUser = Guid.Parse("21212121-2121-2121-2121-212121212121");

    private WebApplicationFactory<AiController>? _factory;
    private HttpClient? _client;
    private readonly ConcurrentQueue<string> _logLines = new();

    /// <summary>替身:只为 KeyedUser 提供客户端;密钥明文在建客户端时"使用"但不回传。</summary>
    private sealed class FakeKeyProvider : IAiKeyProvider
    {
        public Task<LlmConnection?> ResolveAsync(Guid userId, CancellationToken ct) => Task.FromResult<LlmConnection?>(null);

        public Task<ILlmClient?> CreateClientAsync(Guid userId, CancellationToken ct)
            => Task.FromResult<ILlmClient?>(userId == KeyedUser ? new FakeLlm(UserKeySecret) : null);
    }

    private sealed class FakeLlm(string apiKey) : ILlmClient
    {
        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            // 模拟真实客户端:用密钥鉴权,但只把生成文本返回
            _ = apiKey.Length;
            return Task.FromResult(new LlmResponse("生成文本 OK", "fake-model", 3, 4, TimeSpan.FromMilliseconds(5)));
        }
    }

    /// <summary>捕获所有日志行(含异常消息),用于断言密钥不入日志。</summary>
    private sealed class CaptureProvider(ConcurrentQueue<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(sink);
        public void Dispose() { }

        private sealed class CaptureLogger(ConcurrentQueue<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                sink.Enqueue(formatter(state, exception) + (exception is null ? "" : " " + exception));
            }
        }
    }

    public Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("ConnectionStrings__AiGatewayDb", Cs);
        Environment.SetEnvironmentVariable("Messaging__Enabled", "false");
        Environment.SetEnvironmentVariable("Credentials__MasterKey", MasterKey);
        var logs = _logLines;
        _factory = new WebApplicationFactory<AiController>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(l => l.AddProvider(new CaptureProvider(logs)));
            builder.ConfigureTestServices(services =>
            {
                // 同 InternalCredentialApiTests:测试宿主下补注册 MediatR 处理器
                services.AddMediatR(cfg =>
                    cfg.RegisterServicesFromAssembly(typeof(YourInterview.Services.AiGateway.Application.CompleteCommand).Assembly));
                services.RemoveAll<IAiKeyProvider>();
                services.AddSingleton<IAiKeyProvider>(new FakeKeyProvider());
            });
        });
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

    private static string Token(string signingKey, params string[] permissions)
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()) };
        claims.AddRange(permissions.Select(p => new Claim(CustomClaims.Permission, p)));
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(Issuer, Audience, claims,
            expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private static string ServiceToken() => Token(SigningKey, Roles.DefaultPermissions[Roles.Service]);

    private Task<HttpResponseMessage> PostCompleteAsync(string? token, Guid owner)
    {
        var body = JsonSerializer.Serialize(new
        {
            ownerUserId = owner,
            purpose = "question-review-auto",
            prompt = "请复盘这道题"
        });
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/internal/complete")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client!.SendAsync(req);
    }

    [Fact]
    public async Task NoToken_Is401()
    {
        using var resp = await PostCompleteAsync(null, KeyedUser);
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task WrongSigningKeyToken_Is401()
    {
        // 用别的密钥签的服务令牌:签名校验失败,与"没有令牌"同口径
        var forged = Token("a-completely-different-signing-key-for-s20-tests-0000",
            Roles.DefaultPermissions[Roles.Service]);
        using var resp = await PostCompleteAsync(forged, KeyedUser);
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task HumanUserWithoutResolvePermission_Is403()
    {
        var userPerms = Roles.DefaultPermissions[Roles.User];
        userPerms.Should().NotContain(Permissions.AiCredentialsResolve);

        using var resp = await PostCompleteAsync(Token(SigningKey, userPerms), KeyedUser);
        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ServiceToken_Is_Accepted_And_Reaches_Handler_Without_Leaking_Key()
    {
        using var resp = await PostCompleteAsync(ServiceToken(), KeyedUser);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("生成文本 OK", "处理器应返回补全文本");
        body.Should().NotContain(UserKeySecret, "响应不得回显用户密钥");

        var logs = string.Join("\n", _logLines);
        logs.Should().NotContain(UserKeySecret, "日志不得出现用户密钥明文");
    }

    [Fact]
    public async Task ServiceToken_For_User_Without_Key_Is_Rejected_By_Handler_Not_By_Auth()
    {
        using var resp = await PostCompleteAsync(ServiceToken(), UnkeyedUser);

        // 授权已通过,失败来自处理器的"未配置凭据"(非 401/403),且不泄露任何密钥
        resp.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
        resp.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        resp.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity,
            HttpStatusCode.InternalServerError);
        var body = await resp.Content.ReadAsStringAsync();
        // S29:内部调用不带 Accept-Language → 默认 en;code 仍为 Ai.NotConfigured(AiGatewayClient 据此判配置错误)
        body.Should().Contain("No LLM credentials are configured yet").And.Contain("Ai.NotConfigured");
        body.Should().NotContain(UserKeySecret);
    }
}
