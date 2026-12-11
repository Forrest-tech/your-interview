using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Analytics.Infrastructure.Services;
using Xunit;

namespace YourInterview.Services.Analytics.Tests;

/// <summary>
/// Analytics 服务账号取令牌必须走 Identity 内部端点 <c>/api/internal/auth/service-login</c>
/// (跳过 Turnstile、仅 Service 角色),不能再打公共 <c>/api/auth/login</c>。
/// 令牌提供者复用 BuildingBlocks 的 <see cref="ServiceAccountTokenProvider"/>。
/// </summary>
public sealed class ServiceAccountLoginTests
{
    private sealed record Sent(string Method, string Path, string? Body, string? Authorization);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add(new Sent(request.Method.Method, request.RequestUri!.AbsolutePath, body,
                request.Headers.Authorization?.ToString()));

            if (request.RequestUri!.AbsolutePath == "/api/internal/auth/service-login")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"tokens\":{\"accessToken\":\"svc-token\",\"expiresIn\":3600}}",
                        Encoding.UTF8, "application/json"),
                };
            }
            if (request.RequestUri!.AbsolutePath == "/api/jobs/internal/status-history")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[]", Encoding.UTF8, "application/json"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class StubFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ServiceAccount:Email"] = "service.analytics@test.local",
            ["ServiceAccount:Password"] = "test-password",
            ["Services:Identity"] = "http://identity.test",
            ["Services:Jobs"] = "http://jobs.test",
        })
        .Build();

    [Fact]
    public async Task Analytics_ObtainsServiceToken_ThroughInternalServiceLoginEndpoint()
    {
        var handler = new RecordingHandler();
        var factory = new StubFactory(new HttpClient(handler));
        var config = Config();
        var tokens = new ServiceAccountTokenProvider(factory, config,
            NullLogger<ServiceAccountTokenProvider>.Instance);
        var source = new HttpJobsStatusHistorySource(factory, tokens, config,
            NullLogger<HttpJobsStatusHistorySource>.Instance);

        var rows = await source.GetStatusHistoryAsync(Guid.NewGuid(), CancellationToken.None);

        rows.Should().NotBeNull();
        rows.Should().BeEmpty();

        var login = handler.Requests.Should().ContainSingle(r => r.Path == "/api/internal/auth/service-login").Subject;
        login.Method.Should().Be("POST");
        login.Body.Should().Contain("service.analytics@test.local");
        handler.Requests.Should().NotContain(r => r.Path == "/api/auth/login",
            "Analytics must not use the public, Turnstile-protected login endpoint");

        var jobs = handler.Requests.Should().ContainSingle(r => r.Path == "/api/jobs/internal/status-history").Subject;
        jobs.Authorization.Should().Be("Bearer svc-token");
    }
}
