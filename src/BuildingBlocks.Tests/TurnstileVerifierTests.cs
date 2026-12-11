using System.Net;
using System.Net.Http;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using YourInterview.BuildingBlocks.Security;

namespace YourInterview.BuildingBlocks.Tests;

/// <summary>
/// S07:TurnstileVerifier 的桩 HTTP 处理器测试。不连网、不连库。
/// 覆盖:成功 / 校验失败码 / HTTP 错误 / 超时失败关闭 / 缺令牌 / 未配密钥 /
/// 网络异常 / Development 下可关闭 / 非 Development 关闭被拒绝。
/// </summary>
public sealed class TurnstileVerifierTests
{
    private const string Secret = "test-secret";

    private static TurnstileVerifier Build(StubHandler handler, TurnstileOptions? opts = null, string env = "Production")
    {
        var o = opts ?? new TurnstileOptions { SecretKey = Secret, TimeoutSeconds = 5 };
        return new TurnstileVerifier(new HttpClient(handler), Options.Create(o),
            new FakeEnv(env), NullLogger<TurnstileVerifier>.Instance);
    }

    [Fact]
    public async Task Success_ReturnsTrue_AndSendsSecretResponseAndRemoteIp()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, "{\"success\":true}"));
        var verifier = Build(handler);

        var ok = await verifier.VerifyAsync("tok-123", "203.0.113.7");

        ok.Should().BeTrue();
        handler.Calls.Should().Be(1);
        handler.LastUri!.ToString().Should().Be(TurnstileOptions.SiteVerifyUrl);
        handler.LastForm.Should().Contain("secret=test-secret")
            .And.Contain("response=tok-123")
            .And.Contain("remoteip=203.0.113.7");
    }

    [Fact]
    public async Task Success_WithoutIp_OmitsRemoteIp()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, "{\"success\":true}"));
        var verifier = Build(handler);

        (await verifier.VerifyAsync("tok", null)).Should().BeTrue();
        handler.LastForm.Should().NotContain("remoteip");
    }

    [Theory]
    [InlineData("{\"success\":false,\"error-codes\":[\"invalid-input-response\"]}")]
    [InlineData("{\"success\":false,\"error-codes\":[\"timeout-or-duplicate\"]}")]
    [InlineData("{\"success\":false,\"error-codes\":[\"invalid-input-secret\"]}")]
    [InlineData("{\"success\":false}")]
    public async Task FailureCodes_ReturnFalse(string body)
    {
        var verifier = Build(new StubHandler(_ => Reply(HttpStatusCode.OK, body)));
        (await verifier.VerifyAsync("tok", null)).Should().BeFalse();
    }

    [Fact]
    public async Task HttpError_FailsClosed()
    {
        var verifier = Build(new StubHandler(_ => Reply(HttpStatusCode.InternalServerError, "{\"success\":true}")));
        (await verifier.VerifyAsync("tok", null)).Should().BeFalse();
    }

    [Fact]
    public async Task NetworkException_FailsClosed()
    {
        var verifier = Build(new StubHandler(_ => throw new HttpRequestException("boom")));
        (await verifier.VerifyAsync("tok", null)).Should().BeFalse();
    }

    [Fact]
    public async Task Timeout_FailsClosed_WithinConfiguredWindow()
    {
        var handler = new StubHandler(async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct); // 挂住:必须被超时打断
            return Json(HttpStatusCode.OK, "{\"success\":true}");
        });
        var verifier = Build(handler, new TurnstileOptions { SecretKey = Secret, TimeoutSeconds = 0.2 });

        var started = DateTimeOffset.UtcNow;
        var ok = await verifier.VerifyAsync("tok", null);

        ok.Should().BeFalse();
        (DateTimeOffset.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task MissingToken_ReturnsFalse_WithoutCallingCloudflare()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, "{\"success\":true}"));
        var verifier = Build(handler);

        (await verifier.VerifyAsync(null, null)).Should().BeFalse();
        (await verifier.VerifyAsync("   ", null)).Should().BeFalse();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task MissingSecret_FailsClosed_WithoutCallingCloudflare()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, "{\"success\":true}"));
        var verifier = Build(handler, new TurnstileOptions { SecretKey = "", TimeoutSeconds = 5 });

        (await verifier.VerifyAsync("tok", null)).Should().BeFalse();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Disabled_InDevelopment_ReturnsTrue_WithoutCallingCloudflare()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, "{\"success\":false}"));
        var verifier = Build(handler, new TurnstileOptions { Enabled = false, TimeoutSeconds = 5 }, "Development");

        (await verifier.VerifyAsync(null, null)).Should().BeTrue();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Disabled_OutsideDevelopment_FailsClosed()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, "{\"success\":true}"));
        var verifier = Build(handler, new TurnstileOptions { Enabled = false, SecretKey = Secret, TimeoutSeconds = 5 }, "Production");

        (await verifier.VerifyAsync("tok", null)).Should().BeFalse();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public void AddTurnstileVerification_BindsKeysFromConfiguration()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Turnstile:SiteKey"] = "1x00000000000000000000AA",
            ["Turnstile:SecretKey"] = "1x0000000000000000000000000000000AA",
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new FakeEnv("Development")); // 真实宿主会注册它
        services.AddTurnstileVerification(cfg, new FakeEnv("Development"));
        using var sp = services.AddLogging().BuildServiceProvider();

        var opts = sp.GetRequiredService<IOptions<TurnstileOptions>>().Value;
        opts.SiteKey.Should().Be("1x00000000000000000000AA");
        opts.SecretKey.Should().Be("1x0000000000000000000000000000000AA");
        opts.Enabled.Should().BeTrue("Enabled 默认 true");
        sp.GetRequiredService<ITurnstileVerifier>().Should().BeOfType<TurnstileVerifier>();
    }

    [Fact]
    public void AddTurnstileVerification_RejectsDisabled_OutsideDevelopment()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Turnstile:Enabled"] = "false",
        }).Build();

        var act = () => new ServiceCollection().AddTurnstileVerification(cfg, new FakeEnv("Production"));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Development*");
    }

    [Fact]
    public void AddTurnstileVerification_AllowsDisabled_InDevelopment()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Turnstile:Enabled"] = "false",
        }).Build();

        var act = () => new ServiceCollection().AddTurnstileVerification(cfg, new FakeEnv("Development"));
        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("1x0000000000000000000000000000000AA")]
    [InlineData("2x0000000000000000000000000000000AA")]
    [InlineData("3x0000000000000000000000000000000AA")]
    public void AddTurnstileVerification_RejectsPublishedTestSecret_OutsideDevelopment(string testSecret)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Turnstile:SecretKey"] = testSecret,
        }).Build();

        var act = () => new ServiceCollection().AddTurnstileVerification(cfg, new FakeEnv("Production"));
        act.Should().Throw<InvalidOperationException>().WithMessage("*公开测试密钥*");
    }

    [Fact]
    public void AddTurnstileVerification_AcceptsRealLookingSecret_OutsideDevelopment()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Turnstile:SecretKey"] = "0x4AAAAAAAreal-production-secret",
        }).Build();

        var act = () => new ServiceCollection().AddTurnstileVerification(cfg, new FakeEnv("Production"));
        act.Should().NotThrow();
    }

    [Fact]
    public async Task Published_pass_secret_selected_by_configuration_is_forwarded_and_accepted()
    {
        const string passSecret = "1x0000000000000000000000000000000AA";
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, "{\"success\":true}"));
        var verifier = Build(handler, new TurnstileOptions { SecretKey = passSecret, TimeoutSeconds = 5 }, "Development");

        (await verifier.VerifyAsync("XXXX.DUMMY.TOKEN.XXXX", "203.0.113.7")).Should().BeTrue();
        handler.LastForm.Should().Contain("secret=1x0000000000000000000000000000000AA");
    }

    [Fact]
    public async Task Published_always_fail_secret_is_forwarded_and_rejected()
    {
        const string failSecret = "2x0000000000000000000000000000000AA";
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK,
            "{\"success\":false,\"error-codes\":[\"invalid-input-response\"]}"));
        var verifier = Build(handler, new TurnstileOptions { SecretKey = failSecret, TimeoutSeconds = 5 }, "Development");

        (await verifier.VerifyAsync("XXXX.DUMMY.TOKEN.XXXX", null)).Should().BeFalse();
        handler.Calls.Should().Be(1);
        handler.LastForm.Should().Contain("secret=2x0000000000000000000000000000000AA");
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<HttpResponseMessage> Reply(HttpStatusCode code, string body) =>
        Task.FromResult(Json(code, body));

    private sealed class StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Uri? LastUri { get; private set; }
        public string LastForm { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastUri = request.RequestUri;
            LastForm = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            return await respond(ct);
        }
    }

    private sealed class FakeEnv(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
