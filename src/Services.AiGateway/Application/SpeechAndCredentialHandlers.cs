using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.AiGateway.Domain;
using YourInterview.Services.AiGateway.Infrastructure.Persistence;
using YourInterview.Services.AiGateway.Infrastructure.Speech;
using YourInterview.SharedContracts.Ai;

using Msg = YourInterview.Services.AiGateway.Localization.AiGatewayMessages;

namespace YourInterview.Services.AiGateway.Application;

// ============================================================================
//  Azure Speech 凭据(module-review 2026-12 · S03)
//
//  语音密钥与 LLM 密钥同在 AiGateway 保管、同样加密、同样"保存前必测、不通不入库"。
//  对外只回显掩码与状态;明文只在服务间内部凭据端点(ResolveCredentialQuery)里出现。
// ============================================================================

/// <summary>对外状态:只有这些字段,永远不含密钥本身(形状与旧 Assessment 接口保持一致)。</summary>
public sealed record SpeechSettingStatusDto(bool HasKey, string? Region, string? MaskedKey,
    string Source, string? Endpoint);

public sealed record SpeechTestResultDto(bool Ok, string Message);

/// <summary>凭据校验与"拒绝"文案的统一出口。</summary>
internal static class SpeechCredentialRules
{
    public const string RejectedCode = "Speech.CredentialRejected";
    public const string ProbeUnexpectedCode = "Speech.ProbeUnexpected";
    /// <summary>S29:按请求语言渲染(每次读取)。</summary>
    public static string RejectedMessage => Msg.Get("aiGateway.speech.rejected");

    public static Error? Validate(string? key, string? region)
    {
        if (string.IsNullOrWhiteSpace(key))
            return Msg.Validation("Speech.KeyEmpty", "aiGateway.speech.keyRequired");
        if (key.Trim().Length < 16)
            return Msg.Validation("Speech.KeyTooShort", "aiGateway.speech.keyTooShort");
        if (string.IsNullOrWhiteSpace(region))
            return Msg.Validation("Speech.RegionEmpty", "aiGateway.speech.regionRequired");
        if (!AzureSpeechCredentialProbe.RegionPattern.IsMatch(region.Trim().ToLowerInvariant()))
            return Msg.Validation("Speech.RegionInvalid", "aiGateway.speech.regionInvalid");
        return null;
    }

    public static string Mask(string key) =>
        key.Length <= 8 ? "••••••••" : key[..4] + "••••••••" + key[^4..];
}

// ---------------------------- 读 ----------------------------

public sealed record GetSpeechSettingQuery(Guid UserId) : IRequest<Result<SpeechSettingStatusDto>>;

public sealed class GetSpeechSettingQueryHandler(AiGatewayDbContext db, CredentialCipher cipher)
    : IRequestHandler<GetSpeechSettingQuery, Result<SpeechSettingStatusDto>>
{
    public async Task<Result<SpeechSettingStatusDto>> Handle(GetSpeechSettingQuery r, CancellationToken ct)
    {
        var row = await db.SpeechSettings.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == r.UserId, ct);
        if (row is not null && !string.IsNullOrWhiteSpace(row.KeyCipher))
        {
            var plain = cipher.Decrypt(row.KeyCipher);
            return Result.Success(new SpeechSettingStatusDto(true, row.Region,
                SpeechCredentialRules.Mask(plain), "database", row.Endpoint));
        }
        // 未配置:区域给默认值便于下拉预选,但明确 hasKey=false
        return Result.Success(new SpeechSettingStatusDto(false, "canadacentral", null, "none", null));
    }
}

// ---------------------------- 写 ----------------------------

/// <summary>保存前必测:真打 Azure 令牌端点,不通不入库。</summary>
public sealed record SaveSpeechSettingCommand(Guid UserId, string Key, string Region, string? Endpoint)
    : IRequest<Result<SpeechSettingStatusDto>>;

public sealed class SaveSpeechSettingCommandHandler(AiGatewayDbContext db, IAzureSpeechCredentialProbe probe,
    CredentialCipher cipher, ILogger<SaveSpeechSettingCommandHandler> logger)
    : IRequestHandler<SaveSpeechSettingCommand, Result<SpeechSettingStatusDto>>
{
    public async Task<Result<SpeechSettingStatusDto>> Handle(SaveSpeechSettingCommand r, CancellationToken ct)
    {
        var v = SpeechCredentialRules.Validate(r.Key, r.Region);
        if (v is not null) return Result.Failure<SpeechSettingStatusDto>(v);

        var key = r.Key.Trim();
        var region = r.Region.Trim().ToLowerInvariant();
        try
        {
            await probe.ProbeAsync(key, region, ct);
        }
        catch (SpeechCredentialRejectedException ex)
        {
            logger.LogWarning(ex, "保存语音凭据被 Azure 拒绝,未写库");
            return Result.Failure<SpeechSettingStatusDto>(
                new Error(SpeechCredentialRules.RejectedCode, SpeechCredentialRules.RejectedMessage, ErrorType.Failure));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "保存语音凭据时 Azure 令牌端点不可达,未写库");
            return Result.Failure<SpeechSettingStatusDto>(Msg.Failure(SpeechCredentialRules.ProbeUnexpectedCode,
                ErrorType.Failure, "aiGateway.speech.saveUnexpected"));
        }

        // S03:落库只存 v1: 密文。
        var sealedKey = cipher.Encrypt(key);
        var row = await db.SpeechSettings.FirstOrDefaultAsync(x => x.UserId == r.UserId, ct);
        if (row is null)
        {
            row = new SpeechSetting(r.UserId, sealedKey, region, r.Endpoint);
            db.SpeechSettings.Add(row);
        }
        else
        {
            row.Update(sealedKey, region, r.Endpoint);
        }
        await db.SaveChangesAsync(ct);

        return Result.Success(new SpeechSettingStatusDto(true, region,
            SpeechCredentialRules.Mask(key), "database", row.Endpoint));
    }
}

/// <summary>删除语音凭据(回到未配置)。幂等。</summary>
public sealed record DeleteSpeechSettingCommand(Guid UserId) : IRequest<Result>;

public sealed class DeleteSpeechSettingCommandHandler(AiGatewayDbContext db)
    : IRequestHandler<DeleteSpeechSettingCommand, Result>
{
    public async Task<Result> Handle(DeleteSpeechSettingCommand r, CancellationToken ct)
    {
        var row = await db.SpeechSettings.FirstOrDefaultAsync(x => x.UserId == r.UserId, ct);
        if (row is null) return Result.Success();
        db.SpeechSettings.Remove(row);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

// ---------------------------- 测(不落库) ----------------------------

/// <summary>测一把尚未保存的候选语音凭据。不读库、不写库。</summary>
public sealed record TestSpeechCredentialCommand(string Key, string Region)
    : IRequest<Result<SpeechTestResultDto>>;

public sealed class TestSpeechCredentialCommandHandler(IAzureSpeechCredentialProbe probe,
    ILogger<TestSpeechCredentialCommandHandler> logger)
    : IRequestHandler<TestSpeechCredentialCommand, Result<SpeechTestResultDto>>
{
    public async Task<Result<SpeechTestResultDto>> Handle(TestSpeechCredentialCommand r, CancellationToken ct)
    {
        var v = SpeechCredentialRules.Validate(r.Key, r.Region);
        if (v is not null) return Result.Failure<SpeechTestResultDto>(v);
        try
        {
            await probe.ProbeAsync(r.Key.Trim(), r.Region.Trim().ToLowerInvariant(), ct);
            return Result.Success(new SpeechTestResultDto(true, Msg.Get("aiGateway.speech.testOk")));
        }
        catch (SpeechCredentialRejectedException ex)
        {
            logger.LogWarning(ex, "测试候选语音凭据被 Azure 拒绝");
            return Result.Failure<SpeechTestResultDto>(
                new Error(SpeechCredentialRules.RejectedCode, SpeechCredentialRules.RejectedMessage, ErrorType.Failure));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "测试语音凭据时 Azure 令牌端点不可达");
            return Result.Failure<SpeechTestResultDto>(Msg.Failure(SpeechCredentialRules.ProbeUnexpectedCode,
                ErrorType.Failure, "aiGateway.speech.testUnexpected"));
        }
    }
}

// ---------------------------- 服务间内部解析(明文,仅 Service 角色) ----------------------------

/// <summary>
/// 解析某用户的凭据明文,供服务账号调用(kind: llm | speech | search)。
/// 调用方必须持有 ai.credentials.resolve;网关对 /api/ai/internal/** 返回 404。
/// </summary>
public sealed record ResolveCredentialQuery(string Kind, Guid OwnerUserId)
    : IRequest<Result<ResolvedCredentialDto>>;

public sealed class ResolveCredentialQueryHandler(AiGatewayDbContext db, CredentialCipher cipher)
    : IRequestHandler<ResolveCredentialQuery, Result<ResolvedCredentialDto>>
{
    public async Task<Result<ResolvedCredentialDto>> Handle(ResolveCredentialQuery r, CancellationToken ct)
    {
        switch (r.Kind)
        {
            case "llm":
            {
                var row = await db.AiSettings.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == r.OwnerUserId, ct);
                if (row is null || string.IsNullOrWhiteSpace(row.ApiKey))
                    return Result.Success(Empty("llm"));
                return Result.Success(new ResolvedCredentialDto("llm", true, cipher.Decrypt(row.ApiKey),
                    row.Protocol, row.Model, row.BaseUrl, row.Endpoint, row.ApiVersion, null, null));
            }
            case "speech":
            {
                var row = await db.SpeechSettings.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == r.OwnerUserId, ct);
                if (row is null || string.IsNullOrWhiteSpace(row.KeyCipher))
                    return Result.Success(Empty("speech"));
                return Result.Success(new ResolvedCredentialDto("speech", true, cipher.Decrypt(row.KeyCipher),
                    null, null, null, row.Endpoint, null, row.Region, null));
            }
            case "search":
            {
                var row = await db.PrepSourceSettings.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == r.OwnerUserId, ct);
                if (row is null || string.IsNullOrWhiteSpace(row.SearchApiKey))
                    return Result.Success(Empty("search"));
                return Result.Success(new ResolvedCredentialDto("search", true, cipher.Decrypt(row.SearchApiKey),
                    null, null, null, null, null, null, row.SearchProvider));
            }
            default:
                return Result.Failure<ResolvedCredentialDto>(
                    Msg.Validation("Credential.UnknownKind", "aiGateway.credential.unknownKind"));
        }
    }

    private static ResolvedCredentialDto Empty(string kind) =>
        new(kind, false, null, null, null, null, null, null, null, null);
}
