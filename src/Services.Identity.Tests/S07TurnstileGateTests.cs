using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S07:人机验证闸门(register / login / forgot-password)。
/// 使用真实 TurnstileVerifier + 桩 HTTP 处理器(代替 Cloudflare),验证:
/// 缺令牌与无效令牌被拒绝且不触达账号;Cloudflare 公开测试密钥可按配置选用。
/// 拒绝路径在人机验证处即返回,不访问数据库,因此本类不依赖测试库。
/// </summary>
public sealed class S07TurnstileGateTests
{
    private const string PassSecret = "1x0000000000000000000000000000000AA";
    private const string FailSecret = "2x0000000000000000000000000000000AA";

    [Fact]
    public async Task Register_without_token_is_rejected_and_cloudflare_is_never_called()
    {
        var stub = new SiteVerifyStub(success: true);
        var result = await BuildRegister(stub).Handle(
            new RegisterUserCommand("gate@test.local", "Gate", "Passw0rd-gate!", TurnstileToken: null), default);

        AssertBotCheckFailed(result);
        stub.Calls.Should().Be(0, "缺令牌必须在本地拒绝,不向 Cloudflare 发请求");
    }

    [Fact]
    public async Task Register_with_invalid_token_is_rejected()
    {
        var stub = new SiteVerifyStub(success: false);
        var result = await BuildRegister(stub).Handle(
            new RegisterUserCommand("gate@test.local", "Gate", "Passw0rd-gate!", TurnstileToken: "forged"), default);

        AssertBotCheckFailed(result);
        stub.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Login_without_token_is_rejected_and_cloudflare_is_never_called()
    {
        var stub = new SiteVerifyStub(success: true);
        var result = await BuildLogin(stub).Handle(
            new LoginCommand("gate@test.local", "Passw0rd-gate!", null, TurnstileToken: null), default);

        AssertBotCheckFailed(result);
        stub.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Login_with_invalid_token_is_rejected()
    {
        var stub = new SiteVerifyStub(success: false);
        var result = await BuildLogin(stub).Handle(
            new LoginCommand("gate@test.local", "Passw0rd-gate!", null, TurnstileToken: "forged"), default);

        AssertBotCheckFailed(result);
        stub.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Forgot_password_without_token_is_rejected_and_cloudflare_is_never_called()
    {
        var stub = new SiteVerifyStub(success: true);
        var result = await BuildForgot(stub).Handle(
            new ForgotPasswordCommand("gate@test.local", TurnstileToken: null), default);

        AssertBotCheckFailed(result);
        stub.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Forgot_password_with_invalid_token_is_rejected()
    {
        var stub = new SiteVerifyStub(success: false);
        var result = await BuildForgot(stub).Handle(
            new ForgotPasswordCommand("gate@test.local", TurnstileToken: "forged"), default);

        AssertBotCheckFailed(result);
        stub.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Published_pass_secret_from_configuration_accepts_a_token_at_the_gate()
    {
        // 测试/本地模式:密钥由配置选用(1x 恒通过),不是硬编码在校验器里
        var stub = new SiteVerifyStub(success: true);
        var verifier = BuildVerifier(stub, PassSecret, "Development");

        (await verifier.VerifyAsync("XXXX.DUMMY.TOKEN.XXXX", "203.0.113.7")).Should().BeTrue();
        stub.LastForm.Should().Contain("secret=1x0000000000000000000000000000000AA");
    }

    [Fact]
    public async Task Published_fail_secret_from_configuration_rejects_at_the_gate()
    {
        var stub = new SiteVerifyStub(success: false);
        var verifier = BuildVerifier(stub, FailSecret, "Development");

        (await verifier.VerifyAsync("XXXX.DUMMY.TOKEN.XXXX", null)).Should().BeFalse();
        stub.LastForm.Should().Contain("secret=2x0000000000000000000000000000000AA");
    }

    // ---------- 辅助 ----------

    private static void AssertBotCheckFailed<T>(Result<T> result)
    {
        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(AuthErrors.BotCheckFailedCode);
    }

    private static void AssertBotCheckFailed(Result result)
    {
        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(AuthErrors.BotCheckFailedCode);
    }

    /// <summary>不连接数据库:拒绝路径在人机验证处返回,永远不会真正打开连接。</summary>
    private static IdentityDbContext NoConnectionDb() =>
        new(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused")
            .Options);

    private static TurnstileVerifier BuildVerifier(SiteVerifyStub stub, string secret, string environment) =>
        new(new HttpClient(stub),
            Options.Create(new TurnstileOptions { SecretKey = secret, Enabled = true, TimeoutSeconds = 5 }),
            new Env(environment),
            NullLogger<TurnstileVerifier>.Instance);

    private static TurnstileVerifier ProductionVerifier(SiteVerifyStub stub) =>
        BuildVerifier(stub, PassSecret, "Production");

    private static RegisterUserCommandHandler BuildRegister(SiteVerifyStub stub)
    {
        var db = NoConnectionDb();
        return new RegisterUserCommandHandler(db, new Argon2PasswordHasher(),
            new VerificationMailer(db, Options.Create(new AppPublicOptions()),
                Options.Create(new EmailVerificationOptions())),
            TimeProvider.System, new Cu(), ProductionVerifier(stub),
            NullLogger<RegisterUserCommandHandler>.Instance);
    }

    private static LoginCommandHandler BuildLogin(SiteVerifyStub stub)
    {
        var db = NoConnectionDb();
        var jwtOptions = new JwtOptions { SigningKey = "s07-gate-signing-key-0123456789abcdef0123456789" };
        var jwt = new JwtTokenService(Options.Create(jwtOptions), TimeProvider.System);
        var authBuilder = new AuthResponseBuilder(db, jwt, new UserPermissionResolver(db),
            Options.Create(jwtOptions), TimeProvider.System);
        return new LoginCommandHandler(db, new Argon2PasswordHasher(), authBuilder, new Cu(),
            ProductionVerifier(stub), NullLogger<LoginCommandHandler>.Instance);
    }

    private static ForgotPasswordCommandHandler BuildForgot(SiteVerifyStub stub)
    {
        var db = NoConnectionDb();
        return new ForgotPasswordCommandHandler(db,
            new PasswordResetMailer(db, Options.Create(new AppPublicOptions()),
                Options.Create(new PasswordResetOptions())),
            ProductionVerifier(stub), new Cu(),
            Options.Create(new PasswordResetOptions()), TimeProvider.System,
            NullLogger<ForgotPasswordCommandHandler>.Instance);
    }

    /// <summary>Cloudflare siteverify 桩:记录调用次数与表单,返回预设的 success 结果。</summary>
    private sealed class SiteVerifyStub(bool success) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string LastForm { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastForm = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            var body = success
                ? "{\"success\":true}"
                : "{\"success\":false,\"error-codes\":[\"invalid-input-response\"]}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "identity-tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; }
            = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class Cu : ICurrentUser
    {
        public Guid? UserId => null;
        public string? Email => null;
        public bool IsAuthenticated => false;
        public string? IpAddress => "198.51.100.10";
        public string? UserAgent => "s07-gate";
        public IReadOnlyList<string> Roles { get; } = Array.Empty<string>();
    }
}
