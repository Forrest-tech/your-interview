using YourInterview.Services.Identity.Localization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Identity.Application.Admin;

// ============================ 管理员内容查看(module-review 2026-12 · S09) ============================
// 管理员需填写理由才能以只读身份查看某用户内容。授权 30 分钟,可撤销;签发、撤销与每次查看都写审计。
// 查看时的授权核验(撤销/过期)与审计由各服务的 ContentGrantMiddleware 经本文件的 Verify 命令完成。

public sealed record IssueContentGrantCommand(Guid TargetUserId, string Reason) : IRequest<Result<ContentGrantIssued>>;

/// <summary>签发结果。Token 仅返回给发起请求的管理员,前端只放内存、不落 localStorage。</summary>
public sealed record ContentGrantIssued(Guid GrantId, Guid TargetUserId, string Token, DateTimeOffset ExpiresAt);

public sealed record RevokeContentGrantCommand(Guid GrantId) : IRequest<Result>;

public sealed record VerifyContentGrantCommand(Guid GrantId, Guid AdminUserId, Guid TargetUserId, string Service, string Path)
    : IRequest<Result<ContentGrantVerdict>>;

public sealed class IssueContentGrantCommandHandler(
    IdentityDbContext db, ICurrentUser currentUser, IJwtTokenService jwt, TimeProvider clock)
    : IRequestHandler<IssueContentGrantCommand, Result<ContentGrantIssued>>
{
    public async Task<Result<ContentGrantIssued>> Handle(IssueContentGrantCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } adminId) return Result.Failure<ContentGrantIssued>(Error.Unauthorized());

        var reason = (request.Reason ?? string.Empty).Trim();
        if (reason.Length < AdminContentGrant.MinReasonLength || reason.Length > AdminContentGrant.MaxReasonLength)
            return Result.Failure<ContentGrantIssued>(Error.Validation("admin.content.reasonLength",
                IdentityMessages.Get("identity.contentAccess.reasonLength",
                    AdminContentGrant.MinReasonLength, AdminContentGrant.MaxReasonLength)));

        if (request.TargetUserId == adminId)
            return Result.Failure<ContentGrantIssued>(Error.Validation("admin.content.selfView",
                IdentityMessages.Get("identity.contentAccess.selfView")));

        var targetExists = await db.Users.AsNoTracking().AnyAsync(u => u.Id == request.TargetUserId, ct);
        if (!targetExists) return Result.Failure<ContentGrantIssued>(IdentityMessages.UserNotFound());

        var now = clock.GetUtcNow();
        var grant = new AdminContentGrant(adminId, request.TargetUserId, reason, now);
        db.AdminContentGrants.Add(grant);

        // 只读权限:取 User 角色的 *.read 权限点(见 PLAN §10 风险说明)
        var readPermissions = Roles.DefaultPermissions[Roles.User]
            .Where(p => p.EndsWith(".read", StringComparison.Ordinal)).ToArray();
        var token = jwt.CreateContentGrantToken(request.TargetUserId, adminId, grant.Id,
            readPermissions, grant.ExpiresAt);
        var expiresAt = grant.ExpiresAt;

        AdminAudit.Write(db, currentUser, "admin.content.grant_issued", "AdminContentGrant", grant.Id.ToString(),
            $"target: {request.TargetUserId}; expiresAt: {expiresAt:O}; reason: {reason}");

        await db.SaveChangesAsync(ct);
        return Result.Success(new ContentGrantIssued(grant.Id, request.TargetUserId, token, expiresAt));
    }
}

public sealed class RevokeContentGrantCommandHandler(IdentityDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<RevokeContentGrantCommand, Result>
{
    public async Task<Result> Handle(RevokeContentGrantCommand request, CancellationToken ct)
    {
        var grant = await db.AdminContentGrants.FirstOrDefaultAsync(g => g.Id == request.GrantId, ct);
        if (grant is null) return Result.Failure(IdentityMessages.Failure("内容查看授权.NotFound", ErrorType.NotFound, "identity.notFound.contentGrant"));

        // 幂等:已撤销或已过期的授权再次撤销不产生新审计
        if (grant.RevokedAt is null && grant.IsActive(clock.GetUtcNow()))
        {
            grant.Revoke(clock.GetUtcNow());
            AdminAudit.Write(db, currentUser, "admin.content.grant_revoked", "AdminContentGrant",
                grant.Id.ToString(), $"target: {grant.TargetUserId}");
            await db.SaveChangesAsync(ct);
        }
        return Result.Success();
    }
}

public sealed class VerifyContentGrantCommandHandler(IdentityDbContext db, TimeProvider clock)
    : IRequestHandler<VerifyContentGrantCommand, Result<ContentGrantVerdict>>
{
    public const string ViewedAction = "admin.content.viewed";
    private static readonly TimeSpan AuditCap = TimeSpan.FromMinutes(1);

    public async Task<Result<ContentGrantVerdict>> Handle(VerifyContentGrantCommand request, CancellationToken ct)
    {
        var grant = await db.AdminContentGrants.AsNoTracking()
            .FirstOrDefaultAsync(g => g.Id == request.GrantId, ct);

        // 未知授权、令牌声明与记录不一致、已撤销或已过期 → 不放行(不记审计)
        if (grant is null
            || grant.AdminUserId != request.AdminUserId
            || grant.TargetUserId != request.TargetUserId)
            return Result.Success(new ContentGrantVerdict(false));

        var now = clock.GetUtcNow();
        if (!grant.IsActive(now)) return Result.Success(new ContentGrantVerdict(false));

        // 审计:同一授权、同一服务、同一路径每分钟最多一条(防止页面刷新刷屏)
        var detail = $"service: {request.Service}; path: {request.Path}; target: {request.TargetUserId}";
        var cutoff = now - AuditCap;
        var recently = await db.AuditLogs.AnyAsync(a => a.Action == ViewedAction
            && a.ResourceId == request.GrantId.ToString() && a.Detail == detail && a.OccurredAt >= cutoff, ct);
        if (!recently)
        {
            db.AuditLogs.Add(new AuditLog(request.AdminUserId, ViewedAction, "AdminContentGrant",
                request.GrantId.ToString(), detail, null, null, true));
            await db.SaveChangesAsync(ct);
        }
        return Result.Success(new ContentGrantVerdict(true));
    }
}
