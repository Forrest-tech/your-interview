using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.AiGateway.Domain;
using YourInterview.Services.AiGateway.Infrastructure.Persistence;
using YourInterview.Services.AiGateway.Infrastructure.Storage;
using YourInterview.SharedContracts.Ai;

using Msg = YourInterview.Services.AiGateway.Localization.AiGatewayMessages;

namespace YourInterview.Services.AiGateway.Application;

// ============================================================================
//  AiGateway 应用层(2026-09-18)
//
//  两类职责:
//    A. 凭据管理 —— 保存/读取/测试用户的 LLM 配置
//    B. 补全转发 —— "把这段 prompt 发给 LLM,把文本还给我"
//
//  为什么 B 要做成服务而不是让调用方直接建客户端:
//    凭据、协议派发、回退顺序都是实现细节。Jobs/Interviews 只该说
//    "帮我生成这封 Cover Letter 草稿",不该知道用的是 DeepSeek 还是 Anthropic。
// ============================================================================

// ---------------------------- DTO ----------------------------

/// <summary>
/// 凭据状态回显。⚠️ 绝不返回 ApiKey 明文,只回掩码与"是否已配置"。
/// </summary>
public sealed record AiSettingStatusDto(
    bool Configured, string? Protocol, string? Model, string? BaseUrl,
    string? Endpoint, string? ApiVersion, string? DisplayName, string? MaskedKey,
    DateTimeOffset? UpdatedAt);

public sealed record AiCompletionResultDto(
    string Text, string Model, int? PromptTokens, int? CompletionTokens, int? LatencyMs);

/// <summary>供前端下拉用的 provider 预设(静态,不含任何密钥)。</summary>
public sealed record AiProviderPresetDto(
    string Protocol, string Name, string DefaultBaseUrl, IReadOnlyList<string> Models);

// ---------------------------- 凭据:读 ----------------------------

public sealed record GetAiSettingQuery(Guid UserId) : IRequest<Result<AiSettingStatusDto>>;

public sealed record ListAiProvidersQuery : IRequest<IReadOnlyList<AiProviderPresetDto>>;

/// <summary>内置 provider 预设(DeepSeek / Qwen / Azure OpenAI / Anthropic…)。
/// M2.3 前这个端点只在 Assessment 有 —— 前端下拉数据随本次收敛一并改由网关提供。</summary>
public sealed class ListAiProvidersQueryHandler : IRequestHandler<ListAiProvidersQuery, IReadOnlyList<AiProviderPresetDto>>
{
    public Task<IReadOnlyList<AiProviderPresetDto>> Handle(ListAiProvidersQuery request, CancellationToken ct)
    {
        IReadOnlyList<AiProviderPresetDto> list = LlmProviders.Presets
            .Select(p => new AiProviderPresetDto(p.Protocol, p.Name, p.DefaultBaseUrl, p.Models))
            .ToList();
        return Task.FromResult(list);
    }
}

public sealed class GetAiSettingQueryHandler(AiGatewayDbContext db, CredentialCipher cipher)
    : IRequestHandler<GetAiSettingQuery, Result<AiSettingStatusDto>>
{
    public async Task<Result<AiSettingStatusDto>> Handle(GetAiSettingQuery request, CancellationToken ct)
    {
        var row = await db.AiSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);

        if (row is null)
            return Result.Success(new AiSettingStatusDto(false, null, null, null, null, null, null, null, null));

        return Result.Success(new AiSettingStatusDto(
            true, row.Protocol, row.Model, row.BaseUrl, row.Endpoint, row.ApiVersion,
            row.DisplayName, Mask(cipher.Decrypt(row.ApiKey)), row.UpdatedAt));
    }

    /// <summary>只露前 3 后 4(与 Assessment 侧同一口径),中间用点。</summary>
    private static string Mask(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        if (key.Length <= 8) return new string('•', key.Length);
        return key[..3] + new string('•', 6) + key[^4..];
    }
}

// ---------------------------- 凭据:写 ----------------------------

/// <summary>
/// 保存凭据。**保存前必须真测一次** —— 不通不入库。
/// 理由:用户填错 key 却保存成功,要到真正生成时才报错,那时排查成本高得多。
/// </summary>
public sealed record SaveAiSettingCommand(Guid UserId, string Protocol, string ApiKey, string? BaseUrl,
    string Model, string? Endpoint, string? ApiVersion, string? DisplayName)
    : IRequest<Result<AiSettingStatusDto>>;

public sealed class SaveAiSettingCommandValidator : AbstractValidator<SaveAiSettingCommand>
{
    public SaveAiSettingCommandValidator()
    {
        // 票109:长度上限 = AiSetting 的 EF 硬限逐字(Protocol 50 / Model 200 /
        // BaseUrl 1024 / Endpoint 1024 / ApiVersion 50 / DisplayName 200)。
        // 此前只有 NotEmpty,超限穿透到 DB 抛错回 500;补 MaximumLength 后走
        // 统一管道回 400 + errors{}。ApiKey 在 EF 是 text(有意不限长),不设。
        // 文案按票107 定版:必填归 NotEmpty、长度归「…长度不能超过 {MaxLength} 个字符」。
        RuleFor(x => x.Model).NotEmpty().WithMessage(_ => Msg.Get("aiGateway.settings.modelRequired"))
            .MaximumLength(200).WithMessage(_ => Msg.Get("aiGateway.settings.modelTooLong"));
        RuleFor(x => x.Protocol).NotEmpty().WithMessage(_ => Msg.Get("aiGateway.settings.protocolRequired"))
            .MaximumLength(50).WithMessage(_ => Msg.Get("aiGateway.settings.protocolTooLong"));
        RuleFor(x => x.ApiKey).NotEmpty().WithMessage(_ => Msg.Get("aiGateway.settings.apiKeyRequired"));
        RuleFor(x => x.BaseUrl)
            .MaximumLength(1024).WithMessage(_ => Msg.Get("aiGateway.settings.baseUrlTooLong"));
        RuleFor(x => x.Endpoint)
            .MaximumLength(1024).WithMessage(_ => Msg.Get("aiGateway.settings.endpointTooLong"));
        RuleFor(x => x.ApiVersion)
            .MaximumLength(50).WithMessage(_ => Msg.Get("aiGateway.settings.apiVersionTooLong"));
        RuleFor(x => x.DisplayName)
            .MaximumLength(200).WithMessage(_ => Msg.Get("aiGateway.settings.displayNameTooLong"));
    }
}

public sealed class SaveAiSettingCommandHandler(
    AiGatewayDbContext db,
    ILlmClientFactory clientFactory,
    CredentialCipher cipher,
    ILogger<SaveAiSettingCommandHandler> logger)
    : IRequestHandler<SaveAiSettingCommand, Result<AiSettingStatusDto>>
{
    public async Task<Result<AiSettingStatusDto>> Handle(SaveAiSettingCommand request, CancellationToken ct)
    {
        if (request.Protocol == LlmProviders.AzureOpenAi && string.IsNullOrWhiteSpace(request.Endpoint))
            return Result.Failure<AiSettingStatusDto>(
                Msg.Validation("Ai.EndpointEmpty", "aiGateway.llm.endpointRequired"));

        var conn = new LlmConnection(request.Protocol, request.ApiKey, request.BaseUrl, request.Model,
            request.Endpoint, request.ApiVersion);

        // 保存前真测 —— 不通就不保存。
        try
        {
            var client = clientFactory.Create(conn);
            await client.CompleteAsync(
                new LlmRequest("Reply with exactly: OK", "You are a connectivity probe.", 0, 16), ct);
        }
        catch (LlmCallException ex)
        {
            logger.LogWarning(ex, "保存 LLM 凭据前的连通性验证失败");
            return Result.Failure<AiSettingStatusDto>(
                new Error("Ai.CredentialRejected", ex.UserMessage, ErrorType.Validation));
        }
        catch (Exception ex)
        {
            return Result.Failure<AiSettingStatusDto>(
                Msg.Failure("Ai.ProbeUnexpected", ErrorType.Validation, "aiGateway.llm.probeFailedBeforeSave", ex.Message));
        }

        // S03:落库只存 v1: 密文;明文不进数据库、不进日志。
        var sealedKey = cipher.Encrypt(request.ApiKey);
        var existing = await db.AiSettings.FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (existing is null)
        {
            var created = new AiSetting(request.UserId, request.Protocol, sealedKey, request.BaseUrl,
                request.Model, request.Endpoint, request.ApiVersion, request.DisplayName);
            db.AiSettings.Add(created);
        }
        else
        {
            existing.Update(request.Protocol, sealedKey, request.BaseUrl, request.Model,
                request.Endpoint, request.ApiVersion, request.DisplayName);
        }

        await db.SaveChangesAsync(ct);
        return await new GetAiSettingQueryHandler(db, cipher).Handle(new GetAiSettingQuery(request.UserId), ct);
    }
}

/// <summary>删除凭据(回到未配置状态)。幂等。</summary>
public sealed record DeleteAiSettingCommand(Guid UserId) : IRequest<Result>;

public sealed class DeleteAiSettingCommandHandler(AiGatewayDbContext db)
    : IRequestHandler<DeleteAiSettingCommand, Result>
{
    public async Task<Result> Handle(DeleteAiSettingCommand request, CancellationToken ct)
    {
        var row = await db.AiSettings.FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (row is null) return Result.Success();     // 幂等

        db.AiSettings.Remove(row);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

// ---------------------------- 凭据:测 ----------------------------

public sealed record TestAiCredentialCommand(string Protocol, string ApiKey, string? BaseUrl, string Model,
    string? Endpoint, string? ApiVersion) : IRequest<Result<AiProbeResultDto>>;

public sealed record AiProbeResultDto(bool Ok, string Message, string? Sample);

public sealed class TestAiCredentialCommandHandler(ILlmClientFactory clientFactory)
    : IRequestHandler<TestAiCredentialCommand, Result<AiProbeResultDto>>
{
    public async Task<Result<AiProbeResultDto>> Handle(TestAiCredentialCommand request, CancellationToken ct)
    {
        if (request.Protocol == LlmProviders.AzureOpenAi && string.IsNullOrWhiteSpace(request.Endpoint))
            return Result.Failure<AiProbeResultDto>(
                Msg.Validation("Ai.EndpointEmpty", "aiGateway.llm.endpointRequired"));

        var conn = new LlmConnection(request.Protocol, request.ApiKey, request.BaseUrl, request.Model,
            request.Endpoint, request.ApiVersion);

        try
        {
            var client = clientFactory.Create(conn);
            // 最小可用请求:短提示 + 极少 token,只验证"能不能通"。
            var resp = await client.CompleteAsync(
                new LlmRequest("Reply with exactly: OK", "You are a connectivity probe.", 0, 16), ct);

            var sample = resp.Text.Trim();
            if (sample.Length > 120) sample = sample[..120] + "…";
            return Result.Success(new AiProbeResultDto(true, Msg.Get("aiGateway.llm.probeOk", resp.Model), sample));
        }
        catch (LlmCallException ex)
        {
            return Result.Failure<AiProbeResultDto>(
                new Error("Ai.CredentialRejected", ex.UserMessage, ErrorType.Validation));
        }
        catch (Exception ex)
        {
            return Result.Failure<AiProbeResultDto>(
                Msg.Failure("Ai.ProbeUnexpected", ErrorType.Validation, "aiGateway.llm.probeFailed", ex.Message));
        }
    }
}

// ---------------------------- 补全转发(核心) ----------------------------

/// <summary>
/// 通用补全 —— AiGateway 存在的理由。
///
/// 调用方只给 prompt 与用途标签;凭据、协议、回退顺序全在网关内部解决。
/// 调用方传 UserId,网关按该用户配置的 key 调用(不同用户可用不同模型)。
///
/// 用途标签(Purpose)会写入 call_logs,用于按功能统计用量与排查问题。
/// ⚠️ prompt 正文绝不落库 —— 里面可能含简历/JD 等用户资料。
/// </summary>
public sealed record CompleteCommand(
    Guid UserId,
    string Purpose,
    string Prompt,
    string? SystemPrompt = null,
    double? Temperature = null,
    int? MaxTokens = null,
    bool PreferJson = false) : IRequest<Result<AiCompletionResultDto>>;

public sealed class CompleteCommandValidator : AbstractValidator<CompleteCommand>
{
    public CompleteCommandValidator()
    {
        RuleFor(x => x.Prompt).NotEmpty().WithMessage(_ => Msg.Get("aiGateway.complete.promptRequired"));
        RuleFor(x => x.Purpose).NotEmpty().WithMessage(_ => Msg.Get("aiGateway.complete.purposeRequired"));
    }
}

public sealed class CompleteCommandHandler(
    AiKeyProviderHolder holder,
    AiGatewayDbContext db,
    ILogger<CompleteCommandHandler> logger,
    Microsoft.Extensions.Configuration.IConfiguration config)
    : IRequestHandler<CompleteCommand, Result<AiCompletionResultDto>>
{
    public async Task<Result<AiCompletionResultDto>> Handle(CompleteCommand request, CancellationToken ct)
    {
        // module-review S23/S21:Llm:Provider=Fake(opt-in,本地验证)时不取用户密钥、不出站,返回固定夹具。
        // 默认(未配置)走下面的真实路径,行为不变。
        if (YourInterview.BuildingBlocks.Ai.FakeLlmClient.IsEnabled(config))
        {
            var fake = await new YourInterview.BuildingBlocks.Ai.FakeLlmClient().CompleteAsync(new LlmRequest(
                request.Prompt, request.SystemPrompt, request.Temperature, request.MaxTokens,
                request.PreferJson), ct);
            db.CallLogs.Add(AiCallLog.Success(request.UserId, request.Purpose, fake.Model,
                fake.PromptTokens, fake.CompletionTokens, fake.Latency));
            await db.SaveChangesAsync(ct);
            return Result.Success(new AiCompletionResultDto(fake.Text, fake.Model,
                fake.PromptTokens, fake.CompletionTokens,
                fake.Latency is null ? null : (int)fake.Latency.Value.TotalMilliseconds));
        }

        var client = await holder.Provider.CreateClientAsync(request.UserId, ct);
        if (client is null)
        {
            // 未配置 key —— 明确报错,绝不静默返回空文本让上层以为成功。
            return Result.Failure<AiCompletionResultDto>(
                Msg.Failure("Ai.NotConfigured", ErrorType.Failure, "aiGateway.llm.notConfigured"));
        }

        var conn = await holder.Provider.ResolveAsync(request.UserId, ct);
        var model = conn?.Model ?? "unknown";

        try
        {
            var resp = await client.CompleteAsync(new LlmRequest(
                request.Prompt, request.SystemPrompt, request.Temperature, request.MaxTokens,
                request.PreferJson), ct);

            db.CallLogs.Add(AiCallLog.Success(request.UserId, request.Purpose, resp.Model,
                resp.PromptTokens, resp.CompletionTokens, resp.Latency));
            await db.SaveChangesAsync(ct);

            return Result.Success(new AiCompletionResultDto(
                resp.Text, resp.Model, resp.PromptTokens, resp.CompletionTokens,
                resp.Latency is null ? null : (int)resp.Latency.Value.TotalMilliseconds));
        }
        catch (LlmCallException ex)
        {
            db.CallLogs.Add(AiCallLog.Failure(request.UserId, request.Purpose, model, ex.Message));
            await db.SaveChangesAsync(ct);

            logger.LogWarning(ex, "LLM 调用失败 purpose={Purpose}", request.Purpose);
            return Result.Failure<AiCompletionResultDto>(
                new Error("Ai.CallFailed", ex.UserMessage, ErrorType.Failure));
        }
    }
}

/// <summary>
/// 持有 IAiKeyProvider 的单例包装。
///
/// 为什么需要它:IAiKeyProvider 内部用 IServiceScopeFactory 开短命 scope
/// 去读 Scoped 的 DbContext,所以它本身是单例安全的。
/// 但 Handler 是 Scoped —— 直接注入 IAiKeyProvider 也能work。
/// 这里用包装是为了让 Handler 依赖更显式,避免将来有人误以为可以
/// 在 Handler 里直接持有 DbContext 跨请求使用。
/// </summary>
public sealed class AiKeyProviderHolder(IAiKeyProvider provider)
{
    public IAiKeyProvider Provider { get; } = provider;
}

// ============================================================================
//  备考数据源(2026-10-21):配置 + 外部检索
//
//  取代旧的「点按钮跳 Google / Glassdoor 外链」:备考生成时由系统按
//  公司 + 岗位自动检索已启用的数据源,结果(标题/链接/摘要)进生成输入。
//  ⚠️ 诚实红线:外部源未启用 → disabled;没配服务商/密钥 → notConfigured;
//     检索失败 → failed;有结果才 fetched。任何状态都不编造面经内容 ——
//     生成侧只能引用这里返回的真实检索结果。
// ============================================================================

/// <summary>备考数据源配置回显。⚠️ 搜索密钥只回掩码,同 AiSettingStatusDto 口径。</summary>
public sealed record PrepSourceSettingsDto(
    bool QuestionBankEnabled, bool CompanyBackgroundEnabled,
    bool WebExperiencesEnabled, bool GlassdoorEnabled,
    string? SearchProvider, bool HasSearchKey, string? MaskedSearchKey,
    DateTimeOffset? UpdatedAt);

/// <summary>一条外部检索结果(标题 / 原文链接 / 摘要摘录)。</summary>
public sealed record PrepSourceResultDto(string Title, string Url, string Snippet);

/// <summary>
/// 一次外部源检索的真实状态:
/// fetched 已抓取(Results 非空) / disabled 未启用 / notConfigured 未配置密钥 /
/// noData 检索成功但无结果 / failed 检索失败。
/// </summary>
public sealed record PrepSourceSearchDto(
    string Source, string Status, string? Provider,
    IReadOnlyList<PrepSourceResultDto> Results, string? Message);

public sealed record GetPrepSourceSettingsQuery(Guid UserId) : IRequest<Result<PrepSourceSettingsDto>>;

public sealed class GetPrepSourceSettingsQueryHandler(AiGatewayDbContext db, CredentialCipher cipher)
    : IRequestHandler<GetPrepSourceSettingsQuery, Result<PrepSourceSettingsDto>>
{
    public async Task<Result<PrepSourceSettingsDto>> Handle(GetPrepSourceSettingsQuery request, CancellationToken ct)
    {
        var row = await db.PrepSourceSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        // 无记录 = 默认口径:内部开、外部关、未配置搜索服务。
        if (row is null)
            return Result.Success(new PrepSourceSettingsDto(true, true, false, false, null, false, null, null));
        return Result.Success(ToDto(row, cipher));
    }

    internal static PrepSourceSettingsDto ToDto(PrepSourceSetting row, CredentialCipher cipher) => new(
        row.QuestionBankEnabled, row.CompanyBackgroundEnabled,
        row.WebExperiencesEnabled, row.GlassdoorEnabled,
        row.SearchProvider,
        !string.IsNullOrWhiteSpace(row.SearchApiKey),
        string.IsNullOrWhiteSpace(row.SearchApiKey) ? null : Mask(cipher.Decrypt(row.SearchApiKey!)),
        row.UpdatedAt);

    private static string Mask(string key)
    {
        if (key.Length <= 8) return new string('•', key.Length);
        return key[..3] + new string('•', 6) + key[^4..];
    }
}

/// <summary>保存备考数据源配置。SearchApiKey 为空/掩码 = 不改原密钥。</summary>
public sealed record SavePrepSourceSettingsCommand(
    Guid UserId, bool QuestionBankEnabled, bool CompanyBackgroundEnabled,
    bool WebExperiencesEnabled, bool GlassdoorEnabled,
    string? SearchProvider, string? SearchApiKey) : IRequest<Result<PrepSourceSettingsDto>>;

public sealed class SavePrepSourceSettingsCommandValidator : AbstractValidator<SavePrepSourceSettingsCommand>
{
    public SavePrepSourceSettingsCommandValidator()
    {
        // 票112:长度上限 = PrepSourceSetting 的 EF 硬限逐字(SearchProvider 50)。
        // 此前该命令无校验器:超限值虽被 Handler 的 tavily/serper 白名单以 400 拦下,
        // 回的却是白名单通用文案、无字段级 errors{};补 MaximumLength 后超限走
        // 统一管道回 400 + errors{SearchProvider:[长度文案]}(票107 定版文案),
        // ≤50 的非法值仍由 Handler 白名单原样拒绝(逐字守恒)。
        // 不加 NotEmpty:SearchProvider 为 null/空 = 未配置,是既有可选语义。
        // SearchApiKey 在 EF 是 text(有意不限长),不设。
        RuleFor(x => x.SearchProvider)
            .MaximumLength(50).WithMessage(_ => Msg.Get("aiGateway.prep.providerTooLong"));
    }
}

public sealed class SavePrepSourceSettingsCommandHandler(AiGatewayDbContext db, CredentialCipher cipher)
    : IRequestHandler<SavePrepSourceSettingsCommand, Result<PrepSourceSettingsDto>>
{
    public async Task<Result<PrepSourceSettingsDto>> Handle(SavePrepSourceSettingsCommand request, CancellationToken ct)
    {
        var provider = string.IsNullOrWhiteSpace(request.SearchProvider)
            ? null : request.SearchProvider.Trim().ToLowerInvariant();
        if (provider is not null && provider is not "tavily" and not "serper")
            return Result.Failure<PrepSourceSettingsDto>(
                Msg.Validation("PrepSources.Provider", "aiGateway.prep.providerUnsupported"));

        // 掩码串(含 •)是回显值,不是凭据 —— 当作"不改"处理,防把掩码写进库覆盖真 key。
        var key = string.IsNullOrWhiteSpace(request.SearchApiKey) || request.SearchApiKey.Contains('•')
            ? null : request.SearchApiKey.Trim();

        var row = await db.PrepSourceSettings.FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (row is null)
        {
            row = new PrepSourceSetting(request.UserId);
            db.PrepSourceSettings.Add(row);
        }
        // S03:搜索密钥落库前加密;null(不改原密钥)原样保留。
        row.Update(request.QuestionBankEnabled, request.CompanyBackgroundEnabled,
            request.WebExperiencesEnabled, request.GlassdoorEnabled, provider,
            key is null ? null : cipher.Encrypt(key));
        await db.SaveChangesAsync(ct);
        return Result.Success(GetPrepSourceSettingsQueryHandler.ToDto(row, cipher));
    }
}

/// <summary>按公司 + 岗位检索一个外部数据源(web / glassdoor)。</summary>
public sealed record SearchPrepSourcesCommand(
    Guid UserId, string Source, string Company, string? Role, string? Stage)
    : IRequest<Result<PrepSourceSearchDto>>;

public sealed class SearchPrepSourcesCommandHandler(
    AiGatewayDbContext db, IHttpClientFactory httpFactory, CredentialCipher cipher,
    ILogger<SearchPrepSourcesCommandHandler> logger)
    : IRequestHandler<SearchPrepSourcesCommand, Result<PrepSourceSearchDto>>
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<Result<PrepSourceSearchDto>> Handle(SearchPrepSourcesCommand request, CancellationToken ct)
    {
        var source = request.Source.Trim().ToLowerInvariant();
        if (source is not "web" and not "glassdoor")
            return Result.Failure<PrepSourceSearchDto>(
                Msg.Validation("PrepSources.Source", "aiGateway.prep.sourceUnsupported"));

        var row = await db.PrepSourceSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        var enabled = source == "glassdoor" ? row?.GlassdoorEnabled == true : row?.WebExperiencesEnabled == true;
        if (!enabled)
            return Result.Success(new PrepSourceSearchDto(source, "disabled", row?.SearchProvider, [], null));

        var provider = row?.SearchProvider;
        var apiKey = string.IsNullOrWhiteSpace(row?.SearchApiKey) ? null : cipher.Decrypt(row!.SearchApiKey!);
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(apiKey))
            return Result.Success(new PrepSourceSearchDto(source, "notConfigured", provider, [], null));

        var query = source == "glassdoor"
            ? $"{request.Company} {request.Role} interview questions glassdoor"
            : $"{request.Company} {request.Role} interview questions experiences";
        if (!string.IsNullOrWhiteSpace(request.Stage))
            query += $" {request.Stage}";

        try
        {
            var results = provider == "tavily"
                ? await SearchTavily(apiKey!, query, source == "glassdoor", ct)
                : await SearchSerper(apiKey!, query, source == "glassdoor", ct);
            return Result.Success(new PrepSourceSearchDto(source,
                results.Count > 0 ? "fetched" : "noData", provider, results, null));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // 失败如实标注,绝不用编造内容顶替(调用方据此在 Sources 行标 failed)。
            logger.LogWarning(ex, "备考数据源检索失败 source={Source} provider={Provider}", source, provider);
            return Result.Success(new PrepSourceSearchDto(source, "failed", provider, [],
                Msg.Get("aiGateway.prep.searchFailed")));
        }
    }

    private async Task<List<PrepSourceResultDto>> SearchTavily(string apiKey, string query, bool glassdoor, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["api_key"] = apiKey,
            ["query"] = query,
            ["max_results"] = 5,
            ["search_depth"] = "basic",
            ["include_answer"] = false
        };
        if (glassdoor) payload["include_domains"] = new JsonArray("glassdoor.com");
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/search")
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        var client = httpFactory.CreateClient("prep-search");
        using var resp = await client.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Tavily 返回 {(int)resp.StatusCode}");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<PrepSourceResultDto>();
        if (doc.RootElement.TryGetProperty("results", out var arr))
        {
            foreach (var el in arr.EnumerateArray())
            {
                var url = el.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (string.IsNullOrWhiteSpace(url)) continue;
                list.Add(new PrepSourceResultDto(
                    el.TryGetProperty("title", out var t) ? t.GetString() ?? url : url,
                    url,
                    Trunc(el.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "", 600)));
            }
        }
        return list;
    }

    private async Task<List<PrepSourceResultDto>> SearchSerper(string apiKey, string query, bool glassdoor, CancellationToken ct)
    {
        var q = glassdoor ? query + " site:glassdoor.com" : query;
        var payload = new JsonObject { ["q"] = q, ["num"] = 5 };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://google.serper.dev/search")
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("X-API-KEY", apiKey);
        var client = httpFactory.CreateClient("prep-search");
        using var resp = await client.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Serper 返回 {(int)resp.StatusCode}");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<PrepSourceResultDto>();
        if (doc.RootElement.TryGetProperty("organic", out var arr))
        {
            foreach (var el in arr.EnumerateArray())
            {
                var url = el.TryGetProperty("link", out var u) ? u.GetString() : null;
                if (string.IsNullOrWhiteSpace(url)) continue;
                list.Add(new PrepSourceResultDto(
                    el.TryGetProperty("title", out var t) ? t.GetString() ?? url : url,
                    url,
                    Trunc(el.TryGetProperty("snippet", out var c) ? c.GetString() ?? "" : "", 600)));
            }
        }
        return list;
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
}

// ============================ 视觉 OCR(截图 → 文字) ============================
//
// 定稿默认规则①「截图解析走现有 AI 网关视觉读图」(2026-10-21):统一入口粘贴的
// 邮件/转写截图先在这里经用户已配置的 LLM 做视觉转写,拿到的文字再回前端走
// 与粘文字完全相同的解析管线。网关此前只有文本补全通道(LlmRequest 是纯文本),
// 这里补一个最小视觉通道:直接按协议组 chat 请求体,不改共享 LlmRequest 形状。
// 支持 openai-compatible(多模态 content parts)与 anthropic(image block);
// azure-openai 的部署式 URL 不同,本版如实回 unsupported,不假装能识别。
// 模型与密钥走用户既有 AiSetting,不新引第三方、不另存密钥。

public sealed record ExtractImageTextCommand(Guid UserId, string ImageBase64, string? MimeType)
    : IRequest<ImageTextDto>;

/// <summary>Status: ok / notConfigured / unsupported / failed —— 失败只回状态,
/// 本地化文案在前端;绝不编造识别结果。</summary>
public sealed record ImageTextDto(string Status, string? Text);

public sealed class ExtractImageTextCommandHandler(
    AiGatewayDbContext db, IHttpClientFactory httpFactory, CredentialCipher cipher,
    ILogger<ExtractImageTextCommandHandler> logger)
    : IRequestHandler<ExtractImageTextCommand, ImageTextDto>
{
    private const string OcrPrompt =
        "Transcribe ALL visible text in this image exactly, line by line, in reading order. " +
        "If the image shows an email, keep its header lines as plain 'Key: value' lines " +
        "(From / Sent / Date / Subject / To), then a blank line, then the body text. " +
        "Output ONLY the transcribed text — no commentary, no code fences.";

    public async Task<ImageTextDto> Handle(ExtractImageTextCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ImageBase64) || request.ImageBase64.Length > 16 * 1024 * 1024)
            return new ImageTextDto("failed", null);
        var row = await db.AiSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == request.UserId, ct);
        if (row is null || string.IsNullOrWhiteSpace(row.ApiKey) || string.IsNullOrWhiteSpace(row.Model))
            return new ImageTextDto("notConfigured", null);
        var plainKey = cipher.Decrypt(row.ApiKey);
        var mime = string.IsNullOrWhiteSpace(request.MimeType) ? "image/png" : request.MimeType.Trim();
        try
        {
            return (row.Protocol ?? "").Trim().ToLowerInvariant() switch
            {
                "anthropic" => await ViaAnthropic(row, plainKey, request.ImageBase64, mime, ct),
                "openai-compatible" => await ViaOpenAiCompatible(row, plainKey, request.ImageBase64, mime, ct),
                _ => new ImageTextDto("unsupported", null),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "视觉 OCR 调用失败(协议 {Protocol})", row.Protocol);
            return new ImageTextDto("failed", null);
        }
    }

    private async Task<ImageTextDto> ViaOpenAiCompatible(
        AiSetting row, string apiKey, string b64, string mime, CancellationToken ct)
    {
        var baseUrl = (row.BaseUrl ?? "").TrimEnd('/');
        if (baseUrl.Length == 0) return new ImageTextDto("failed", null);
        var payload = new
        {
            model = row.Model,
            temperature = 0,
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = OcrPrompt },
                        new { type = "image_url", image_url = new { url = $"data:{mime};base64,{b64}" } },
                    },
                },
            },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        var client = httpFactory.CreateClient("vision");
        using var resp = await client.SendAsync(req, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            logger.LogWarning("视觉 OCR 上游 {Status}:{Body}", (int)resp.StatusCode, Trunc(raw, 300));
            return new ImageTextDto("failed", null);
        }
        using var doc = JsonDocument.Parse(raw);
        var text = doc.RootElement.GetProperty("choices")[0]
            .GetProperty("message").GetProperty("content").GetString();
        return string.IsNullOrWhiteSpace(text)
            ? new ImageTextDto("failed", null)
            : new ImageTextDto("ok", text);
    }

    private async Task<ImageTextDto> ViaAnthropic(
        AiSetting row, string apiKey, string b64, string mime, CancellationToken ct)
    {
        var baseUrl = string.IsNullOrWhiteSpace(row.BaseUrl)
            ? "https://api.anthropic.com/v1" : row.BaseUrl.TrimEnd('/');
        var payload = new
        {
            model = row.Model,
            max_tokens = 4096,
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "image", source = new { type = "base64", media_type = mime, data = b64 } },
                        new { type = "text", text = OcrPrompt },
                    },
                },
            },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/messages")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("x-api-key", apiKey.Trim());
        req.Headers.Add("anthropic-version", "2023-06-01");
        var client = httpFactory.CreateClient("vision");
        using var resp = await client.SendAsync(req, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            logger.LogWarning("视觉 OCR(anthropic)上游 {Status}:{Body}", (int)resp.StatusCode, Trunc(raw, 300));
            return new ImageTextDto("failed", null);
        }
        using var doc = JsonDocument.Parse(raw);
        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("content", out var blocks))
            foreach (var b in blocks.EnumerateArray())
                if (b.TryGetProperty("type", out var tp) && tp.GetString() == "text"
                    && b.TryGetProperty("text", out var tx))
                    sb.Append(tx.GetString());
        var text = sb.ToString();
        return string.IsNullOrWhiteSpace(text)
            ? new ImageTextDto("failed", null)
            : new ImageTextDto("ok", text);
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
}
