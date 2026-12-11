using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.BuildingBlocks.Web;
using YourInterview.Services.Identity.Application.Admin;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Identity.Api;

/// <summary>
/// 服务间内容查看授权核验(S09)。仅 Service 角色(content.grant.verify)可调;网关不转发 /api/internal。
/// 各服务的 ContentGrantMiddleware 每次收到授权令牌请求时调用一次:返回 active=false 即拒绝。
/// </summary>
[ApiController]
[Route("api/internal/content-grants")]
[Authorize(Policy = PermissionPolicy.Prefix + Permissions.ContentGrantVerify)]
public sealed class ContentGrantInternalController(ISender sender) : ControllerBase
{
    [HttpPost("{grantId:guid}/verify")]
    public async Task<IResult> Verify(Guid grantId, [FromBody] VerifyBody body, CancellationToken ct)
    {
        var r = await sender.Send(new VerifyContentGrantCommand(grantId, body.AdminUserId, body.TargetUserId,
            body.Service ?? string.Empty, body.Path ?? string.Empty), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(r.Value) : r.ToProblemDetails();
    }

    public sealed record VerifyBody(Guid AdminUserId, Guid TargetUserId, string? Service, string? Path);
}
