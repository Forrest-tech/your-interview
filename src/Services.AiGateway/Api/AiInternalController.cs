using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using YourInterview.BuildingBlocks.Security;
using YourInterview.BuildingBlocks.Web;
using YourInterview.Services.AiGateway.Application;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.AiGateway.Api;

/// <summary>
/// 服务间内部凭据端点(module-review 2026-12 · S03)。
///
/// 返回**明文**密钥,因此只允许持有 ai.credentials.resolve 的服务账号(Service 角色)访问。
/// 网关对 /api/ai/internal/** 返回 404(见 Services.Gateway Program),人类账号经网关无法触达。
/// 服务直连 AiGateway 内部地址调用本端点。
/// </summary>
[ApiController]
[Route("api/ai/internal")]
[Authorize(Policy = PermissionPolicy.Prefix + Permissions.AiCredentialsResolve)]
[Produces("application/json")]
public sealed class AiInternalController(ISender sender) : ControllerBase
{
    /// <summary>解析某用户的凭据明文。kind: llm | speech | search。</summary>
    [HttpGet("credentials/{kind}")]
    public async Task<IResult> ResolveCredential(string kind, [FromQuery] Guid ownerUserId, CancellationToken ct)
    {
        var r = await sender.Send(new ResolveCredentialQuery(kind, ownerUserId), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(r.Value) : r.ToProblemDetails();
    }

    /// <summary>
    /// 服务侧代用户补全(S20 自动复盘后台任务)。用 ownerUserId 取该用户的 LLM 凭据,
    /// 调用记入 call_logs(purpose 原样保留,便于按功能统计)。prompt 正文不落库。
    /// </summary>
    [HttpPost("complete")]
    public async Task<IResult> Complete([FromBody] InternalCompleteBody body, CancellationToken ct)
    {
        var r = await sender.Send(new CompleteCommand(body.OwnerUserId, body.Purpose, body.Prompt,
            body.SystemPrompt, body.Temperature, body.MaxTokens), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(r.Value) : r.ToProblemDetails();
    }
}

/// <summary>服务侧补全请求体(ownerUserId 为凭据归属用户,由服务账号代为指定)。</summary>
public sealed record InternalCompleteBody(Guid OwnerUserId, string Purpose, string Prompt,
    string? SystemPrompt = null, double? Temperature = null, int? MaxTokens = null);
