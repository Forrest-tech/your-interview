using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.Services.Identity.Localization;
using Xunit;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S29 Identity 消息本地化:resx 三语完整性(纯单测)+ 宿主级 Accept-Language: fr
/// (校验失败与 404 的 detail 为法语)。宿主级部分需测试库 5434,不可达时跳过(REQUIRE_TEST_DB=1 时失败)。
/// </summary>
public sealed class S29ResxCompletenessTests
{
    private static readonly Regex Placeholder = new(@"\{[A-Za-z0-9]+\}", RegexOptions.Compiled);

    [Fact]
    public void Every_key_exists_in_en_zh_and_fr()
    {
        var en = IdentityMessages.KeysOf(MessageCatalog.English);
        en.Should().NotBeEmpty();
        foreach (var language in new[] { MessageCatalog.ChineseSimplified, MessageCatalog.French })
        {
            var other = IdentityMessages.KeysOf(language);
            other.Except(en).Should().BeEmpty($"{language} 不得有 en 之外的键");
            en.Except(other).Should().BeEmpty($"{language} 缺键");
        }
    }

    [Fact]
    public void Every_value_is_non_empty_and_keeps_the_same_placeholders()
    {
        foreach (var key in IdentityMessages.KeysOf(MessageCatalog.English))
        {
            var enText = IdentityMessages.Lookup(key, MessageCatalog.English)!;
            var expected = Placeholder.Matches(enText).Select(m => m.Value).OrderBy(x => x).ToArray();
            foreach (var language in MessageCatalog.SupportedLanguages)
            {
                var text = IdentityMessages.Lookup(key, language);
                text.Should().NotBeNullOrWhiteSpace($"{language}:{key}");
                Placeholder.Matches(text!).Select(m => m.Value).OrderBy(x => x).ToArray()
                    .Should().Equal(expected, $"{language}:{key} 的占位符须与 en 一致");
            }
        }
    }

    [Fact]
    public void Keys_use_the_service_prefix()
    {
        IdentityMessages.KeysOf(MessageCatalog.English).Should().OnlyContain(k => k.StartsWith("identity."));
    }

    [Fact]
    public void Missing_language_falls_back_to_english_and_errors_keep_their_codes()
    {
        IdentityMessages.Resolve("identity.notFound.user", "de").Should().Be("User not found.");
        RequestLanguage.Value = MessageCatalog.French;
        try
        {
            var error = IdentityMessages.UserNotFound();
            error.Code.Should().Be("用户.NotFound", "错误码保持历史值不变");
            error.Description.Should().Be("Utilisateur introuvable.");
        }
        finally { RequestLanguage.Value = MessageCatalog.English; }
    }
}

[Collection("IdentityEmailEnv")]
public sealed class S29LocalizedApiTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string SigningKey = "identity-s29-test-signing-key-0123456789abcdef";

    private WebApplicationFactory<Program>? _factory;
    private bool _available;

    public async Task InitializeAsync()
    {
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(Cs).Options);
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (!_available) return;

        Environment.SetEnvironmentVariable("ConnectionStrings__Identity", Cs);
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Email__Provider", "Log");
        Environment.SetEnvironmentVariable("Turnstile__Enabled", "false");
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.ConfigureTestServices(services =>
                {
                    services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(RegisterUserCommand).Assembly));
                    // 同理,校验器也按入口程序集扫描:补注册 Identity 的 FluentValidation 校验器,校验失败才走真实管道
                    services.AddValidatorsFromAssembly(typeof(RegisterUserCommand).Assembly);
                    services.AddSingleton<ITurnstileVerifier>(new PassTurnstile());
                });
            });
    }

    public Task DisposeAsync()
    {
        _factory?.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Validation_failure_is_french_for_accept_language_fr()
    {
        if (!_available) return;

        // FluentValidation 路径:弱密码 → 400 ValidationProblemDetails(title 与各字段消息为法语)
        var weak = await Send(HttpMethod.Post, "/api/auth/reset-password", "fr",
            new { token = "s29-any-token", newPassword = "short" });
        weak.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await Json(weak);
        body.GetProperty("title").GetString().Should().Be("Une ou plusieurs erreurs de validation se sont produites.");
        var messages = body.GetProperty("errors").GetProperty("NewPassword").EnumerateArray().Select(e => e.GetString()).ToList();
        messages.Should().Contain("Le mot de passe doit contenir au moins 12 caractères (recommandation OWASP).");
        messages.Should().Contain("Le mot de passe doit contenir une lettre majuscule.");

        // Result 校验错误路径:无效重置令牌 → 400,detail 法语,code 不变
        var invalid = await Send(HttpMethod.Post, "/api/auth/reset-password", "fr",
            new { token = "s29-unknown-token-" + Guid.NewGuid().ToString("N"), newPassword = "Str0ng-Passw0rd!" });
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await Json(invalid);
        problem.GetProperty("code").GetString().Should().Be(ResetPasswordCommandHandler.InvalidCode);
        problem.GetProperty("detail").GetString().Should().Be(
            "Le lien de réinitialisation est invalide ou a déjà été utilisé. Demandez-en un nouveau.");
    }

    [Fact]
    public async Task Not_found_is_french_for_accept_language_fr()
    {
        if (!_available) return;

        // 合法令牌但用户不存在 → GET /me 404,detail 法语,code 保持历史值
        var ghost = new AppUser($"s29-ghost-{Guid.NewGuid():N}@test.local", "S29 Ghost", "not-a-real-hash");
        string jwt;
        using (var scope = _factory!.Services.CreateScope())
            jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>().CreateAccessToken(ghost, [], []).Token;

        var response = await Send(HttpMethod.Get, "/api/auth/me", "fr", body: null, bearer: jwt);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var problem = await Json(response);
        problem.GetProperty("code").GetString().Should().Be("用户.NotFound");
        problem.GetProperty("detail").GetString().Should().Be("Utilisateur introuvable.");
    }

    [Fact]
    public async Task Same_error_follows_the_request_language()
    {
        if (!_available) return;

        async Task<string?> DetailFor(string? language)
        {
            var r = await Send(HttpMethod.Get, "/api/auth/me", language, body: null);
            r.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            return (await Json(r)).GetProperty("detail").GetString();
        }

        (await DetailFor("fr-FR,fr;q=0.9")).Should().Be("Votre jeton d'accès est manquant ou invalide. Veuillez vous reconnecter.");
        (await DetailFor("zh-CN")).Should().Be("访问令牌缺失或无效,请重新登录");
        (await DetailFor(null)).Should().Be("Your access token is missing or invalid. Please sign in again.");
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, string? language, object? body, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (language is not null) request.Headers.TryAddWithoutValidation("Accept-Language", language);
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _factory!.CreateClient().SendAsync(request);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private sealed class PassTurnstile : ITurnstileVerifier
    {
        public Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default) => Task.FromResult(true);
    }
}
