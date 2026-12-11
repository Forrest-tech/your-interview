namespace YourInterview.SharedContracts.Ai;

// ============================================================================
//  AiGateway 客户端契约(票38 ARC-10 单一化,2026-10-22)
//
//  历史:Jobs 与 Interviews 各写一份同名 IAiGatewayClient / AiCompletionResult /
//  AiGatewayException(逐字复制),契约一变要改两处。本文件是唯一定义:
//    契约(本文件,SharedContracts)—— 接口 + DTO + 异常,零 HTTP 依赖;
//    实现(BuildingBlocks/Ai/AiGatewayClient.cs)—— 单一 HTTP adapter。
//  字段与语义逐字承继两副本的并集(Interviews 副本为超集),行为不变。
// ============================================================================

/// <summary>补全结果(与 AiGateway 的 AiCompletionResultDto 同字段)。</summary>
public sealed record AiCompletionResult(
    string Text, string Model, int? PromptTokens, int? CompletionTokens, int? LatencyMs);

/// <summary>AiGateway 调用失败。区分"未配置"与"上游拒绝",便于上层选不同 HTTP 码。</summary>
public sealed class AiGatewayException(string message, bool isConfigurationError = false, Exception? inner = null,
    string? userMessage = null)
    : Exception(message, inner)
{
    public bool IsConfigurationError { get; } = isConfigurationError;

    /// <summary>面向用户的文案(已按请求语言本地化)。缺省与 Message 相同。Message 保持原文,供日志与内部使用。</summary>
    public string UserMessage { get; } = userMessage ?? message;
}

/// <summary>备考数据源配置(与 AiGateway PrepSourceSettingsDto 同字段)。</summary>
public sealed record PrepSourceSettingsDto(
    bool QuestionBankEnabled, bool CompanyBackgroundEnabled,
    bool WebExperiencesEnabled, bool GlassdoorEnabled,
    string? SearchProvider, bool HasSearchKey, string? MaskedSearchKey,
    DateTimeOffset? UpdatedAt);

/// <summary>一条外部检索结果。</summary>
public sealed record PrepSourceResultDto(string Title, string Url, string Snippet);

/// <summary>一次外部源检索的状态与结果(状态口径见 AiGateway)。</summary>
public sealed record PrepSourceSearchDto(
    string Source, string Status, string? Provider,
    IReadOnlyList<PrepSourceResultDto> Results, string? Message);

/// <summary>
/// 内部凭据解析结果(module-review 2026-12 · S03)。含**明文密钥**,只允许服务间调用取得
/// (AiGateway 的 /api/ai/internal/** 需 ai.credentials.resolve 权限,网关对外返回 404)。
/// </summary>
public sealed record ResolvedCredentialDto(
    string Kind, bool HasKey, string? ApiKey,
    string? Protocol, string? Model, string? BaseUrl, string? Endpoint, string? ApiVersion,
    string? Region, string? Provider);

public interface IAiGatewayClient
{
    /// <summary>
    /// 以服务账号身份解析某用户的凭据(kind: llm | speech | search)。
    /// 默认实现抛 NotSupportedException,便于既有测试替身无需改动;
    /// 真实实现(AiGatewayClient)走服务令牌,不转发用户 JWT。
    /// </summary>
    Task<ResolvedCredentialDto> GetCredentialAsync(string kind, Guid ownerUserId, CancellationToken ct)
        => throw new NotSupportedException("当前 IAiGatewayClient 实现不支持凭据解析。");

    /// <summary>
    /// 通用补全。purpose 是用途标签(写入网关的 call_logs,便于按功能统计用量)。
    /// 未配置凭据时抛 AiGatewayException(isConfigurationError: true)。
    /// </summary>
    Task<AiCompletionResult> CompleteAsync(string purpose, string prompt, string? systemPrompt,
        double? temperature, int? maxTokens, CancellationToken ct);

    /// <summary>
    /// 以服务账号身份代某用户补全(S20 自动复盘后台任务用;无用户 JWT 可透传)。
    /// 走 /api/ai/internal/complete(需 ai.credentials.resolve,网关不可达),凭据按 ownerUserId 解析。
    /// 默认实现抛 NotSupportedException,既有测试替身无需改动。
    /// </summary>
    Task<AiCompletionResult> CompleteForUserAsync(Guid ownerUserId, string purpose, string prompt,
        string? systemPrompt, double? temperature, int? maxTokens, CancellationToken ct)
        => throw new NotSupportedException("当前 IAiGatewayClient 实现不支持服务侧补全。");
    /// 调用者(转发其 JWT)的语音密钥是否已配置(S04 预检)。只返回布尔值,绝不含密钥。
    /// 默认实现抛 NotSupportedException,便于既有测试替身无需改动。
    /// </summary>
    Task<bool> GetSpeechConfiguredAsync(CancellationToken ct)
        => throw new NotSupportedException("当前 IAiGatewayClient 实现不支持语音状态查询。");

    /// <summary>读当前用户的备考数据源配置(开关 + 搜索服务是否已配)。</summary>
    Task<PrepSourceSettingsDto> GetPrepSourceSettingsAsync(CancellationToken ct);

    /// <summary>按公司 + 岗位检索一个外部数据源(web / glassdoor),状态如实返回。</summary>
    Task<PrepSourceSearchDto> SearchPrepSourcesAsync(string source, string company,
        string? role, string? stage, CancellationToken ct);
}
