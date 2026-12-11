namespace YourInterview.BuildingBlocks.Localization;

/// <summary>
/// 共享消息键(BuildingBlocks 自己发出的文案)。服务专属键放各服务自己的 resx 里,命名空间前缀区分。
/// 键一经发布不改名:前端 i18n 与测试都按键名引用。
/// </summary>
public static class MessageKeys
{
    public const string AuthUnauthorized = "auth.unauthorized";
    public const string AuthForbidden = "auth.forbidden";
    public const string CommonUnexpected = "common.unexpected";
    public const string CommonValidationFailed = "common.validationFailed";
    public const string CommonConcurrencyConflict = "common.concurrencyConflict";
    public const string CommonDataConflict = "common.dataConflict";
    public const string CommonUpstreamTimeout = "common.upstreamTimeout";

    // AI 调用错误的面向用户文案(LlmCallException / AiGatewayException.UserMessage)。
    // 异常的 Message 与日志/DB 记录保持原中文,不走这些键。
    public const string AiLlmApiKeyMissing = "ai.llm.apiKeyMissing";
    public const string AiLlmModelMissing = "ai.llm.modelMissing";
    public const string AiLlmBaseUrlMissing = "ai.llm.baseUrlMissing";
    public const string AiLlmEndpointUnreachable = "ai.llm.endpointUnreachable";
    public const string AiLlmRequestTimeout = "ai.llm.requestTimeout";
    public const string AiLlmUpstreamRejected = "ai.llm.upstreamRejected";
    public const string AiLlmEmptyResponse = "ai.llm.emptyResponse";
    public const string AiLlmAnthropicApiKeyMissing = "ai.llm.anthropic.apiKeyMissing";
    public const string AiLlmAnthropicUnreachable = "ai.llm.anthropic.unreachable";
    public const string AiLlmAnthropicTimeout = "ai.llm.anthropic.timeout";
    public const string AiLlmAnthropicUpstreamRejected = "ai.llm.anthropic.upstreamRejected";
    public const string AiLlmAnthropicEmptyResponse = "ai.llm.anthropic.emptyResponse";
    public const string AiLlmAzureKeyMissing = "ai.llm.azure.keyMissing";
    public const string AiLlmAzureEndpointMissing = "ai.llm.azure.endpointMissing";
    public const string AiLlmAzureDeploymentMissing = "ai.llm.azure.deploymentMissing";
    public const string AiLlmAzureUnreachable = "ai.llm.azure.unreachable";
    public const string AiLlmAzureTimeout = "ai.llm.azure.timeout";
    public const string AiLlmAzureUpstreamRejected = "ai.llm.azure.upstreamRejected";
    public const string AiLlmAzureEmptyResponse = "ai.llm.azure.emptyResponse";
    public const string AiGatewayTokenProviderMissingForCredentials = "ai.gateway.tokenProviderMissingForCredentials";
    public const string AiGatewayTokenUnavailableForCredentials = "ai.gateway.tokenUnavailableForCredentials";
    public const string AiGatewayEmptyCredentialResult = "ai.gateway.emptyCredentialResult";
    public const string AiGatewayTokenProviderMissingForComplete = "ai.gateway.tokenProviderMissingForComplete";
    public const string AiGatewayTokenUnavailableForComplete = "ai.gateway.tokenUnavailableForComplete";
    public const string AiGatewayEmptyCompletionResult = "ai.gateway.emptyCompletionResult";
    public const string AiGatewayUnreachable = "ai.gateway.unreachable";
    public const string AiGatewayGenerationTimeout = "ai.gateway.generationTimeout";
    public const string AiGatewayUpstreamStatus = "ai.gateway.upstreamStatus";
    public const string AiGatewayEmptyPrepSettings = "ai.gateway.emptyPrepSettings";
    public const string AiGatewayEmptySearchResult = "ai.gateway.emptySearchResult";
    public const string AiGatewayRequestTimeout = "ai.gateway.requestTimeout";
    public const string AiGatewayEmptyText = "ai.gateway.emptyText";
}
