using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.BuildingBlocks.Ai;
using YourInterview.BuildingBlocks.Security;
using YourInterview.SharedContracts.Ai;
using Xunit;

namespace YourInterview.BuildingBlocks.Tests;

// ============================================================================
//  module-review 2026-12 · S03:AiGatewayClient.GetCredentialAsync 的口径。
//  · 必须走服务账号令牌(不转发用户 JWT);
//  · 未注册令牌提供者时明确失败;
//  · 解析结果反序列化为 ResolvedCredentialDto。
// ============================================================================
public sealed class AiGatewayCredentialClientTests
{
    private sealed class RoutingHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            if (request.RequestUri!.Host == "identity.test")
            {
                return Json(HttpStatusCode.OK,
                    "{\"tokens\":{\"accessToken\":\"service-token-xyz\",\"expiresIn\":3600}}");
            }
            return Json(HttpStatusCode.OK,
                "{\"kind\":\"speech\",\"hasKey\":true,\"apiKey\":\"azure-plain-key-0001\",\"region\":\"canadacentral\"," +
                "\"protocol\":null,\"model\":null,\"baseUrl\":null,\"endpoint\":null,\"apiVersion\":null,\"provider\":null}");
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
            new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task GetCredential_SendsServiceToken_AndParsesResult()
    {
        var handler = new RoutingHandler();
        var factory = new SingleClientFactory(handler);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Services:Identity"] = "http://identity.test",
                ["ServiceAccount:Email"] = "svc@test.local",
                ["ServiceAccount:Password"] = "svc-password-not-real",
            }).Build();
        var tokens = new ServiceAccountTokenProvider(factory, config,
            NullLogger<ServiceAccountTokenProvider>.Instance);
        var http = new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("http://aigateway.test/"),
        };
        var client = new AiGatewayClient(http, new Microsoft.AspNetCore.Http.HttpContextAccessor(),
            NullLogger<AiGatewayClient>.Instance, tokens);

        var owner = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var dto = await client.GetCredentialAsync("speech", owner, default);

        dto.HasKey.Should().BeTrue();
        dto.ApiKey.Should().Be("azure-plain-key-0001");
        dto.Region.Should().Be("canadacentral");

        var gatewayCall = handler.Seen.Single(r => r.RequestUri!.Host == "aigateway.test");
        gatewayCall.RequestUri!.AbsolutePath.Should().Be("/api/ai/internal/credentials/speech");
        gatewayCall.RequestUri.Query.Should().Contain(owner.ToString("D"));
        gatewayCall.Headers.Authorization!.Parameter.Should().Be("service-token-xyz");
    }

    [Fact]
    public async Task GetCredential_WithoutTokenProvider_FailsExplicitly()
    {
        var handler = new RoutingHandler();
        var http = new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("http://aigateway.test/") };
        var client = new AiGatewayClient(http, new Microsoft.AspNetCore.Http.HttpContextAccessor(),
            NullLogger<AiGatewayClient>.Instance);

        var act = () => client.GetCredentialAsync("speech", Guid.NewGuid(), default);

        await act.Should().ThrowAsync<AiGatewayException>();
        handler.Seen.Should().BeEmpty("没有服务令牌时不得发出任何请求");
    }
}
