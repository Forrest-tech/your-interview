using MediatR;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Admin;

namespace YourInterview.Services.Identity.Infrastructure.Security;

/// <summary>Identity 自身的授权核验:直接走本地命令,不绕 HTTP。</summary>
public sealed class LocalContentGrantVerifier(ISender sender) : IContentGrantVerifier
{
    public async Task<ContentGrantVerdict> VerifyAsync(ContentGrantCheck check, CancellationToken ct)
    {
        var r = await sender.Send(new VerifyContentGrantCommand(check.GrantId, check.AdminUserId,
            check.TargetUserId, check.Service, check.Path), ct);
        if (!r.IsSuccess) throw new InvalidOperationException(r.Error.Description);
        return r.Value;
    }
}
