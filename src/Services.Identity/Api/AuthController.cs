using YourInterview.Services.Identity.Localization;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MediatR;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Web;
using YourInterview.Services.Identity.Application;
using YourInterview.Services.Identity.Application.Abstractions;
using YourInterview.Services.Identity.Application.Account;
using YourInterview.Services.Identity.Application.Admin;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Application.Logto;
using YourInterview.BuildingBlocks.Security;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Identity.Api;

/// <summary>
/// 认证控制器。RESTful 设计要点:
///  - 资源化路径 /api/auth/*、/api/admin/*
///  - 正确语义的状态码(201 建资源、204 无内容、400 校验、401 未认证、403 无权限、409 冲突)
///  - 错误统一 ProblemDetails(RFC 9457)
/// </summary>
[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController(
    ISender sender, ICurrentUser currentUser, IOptions<LegacyAuthOptions> legacyAuth) : ControllerBase
{
    /// <summary>
    /// 注册新用户(默认 User 角色)。
    /// 票241 灰度期起点:LegacyRegistrationEnabled=false 时服务端直接回 410
    /// (指向 Logto 注册)—— 旧注册签发即登录、无验证无审批,灰度期留着它
    /// 等于给审批门开旁门,藏前端入口是不够的。
    /// </summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IResult> Register([FromBody] RegisterUserCommand command, CancellationToken ct)
    {
        if (!legacyAuth.Value.LegacyRegistrationEnabled)
            return Microsoft.AspNetCore.Http.Results.Problem(
                statusCode: StatusCodes.Status410Gone, title: IdentityMessages.Get("identity.legacy.registrationClosedTitle"),
                detail: IdentityMessages.Get("identity.legacy.registrationClosed"));
        var result = await sender.Send(command, ct);
        // S05:注册只建号并发验证邮件,不签发令牌 —— 202 + 回执,用户点击邮件链接后才能登录。
        return result.IsSuccess
            ? Microsoft.AspNetCore.Http.Results.Json(
                new { status = "verificationRequired", email = result.Value.Email },
                statusCode: StatusCodes.Status202Accepted)
            : result.ToProblemDetails();
    }

    /// <summary>
    /// 点击验证邮件的链接后调用:令牌有效则标记邮箱已验证并直接签发会话(200 + AuthResult)。
    /// 过期回 410(auth.verificationExpired);无效或已用回 400(auth.verificationInvalid)。
    /// </summary>
    [HttpPost("verify-email")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    public async Task<IResult> VerifyEmail([FromBody] VerifyEmailCommand command, CancellationToken ct)
    {
        var result = await sender.Send(command, ct);
        if (result.IsSuccess) return Microsoft.AspNetCore.Http.Results.Ok(result.Value);
        if (result.Error.Code == VerifyEmailCommandHandler.ExpiredCode)
            return Microsoft.AspNetCore.Http.Results.Problem(
                statusCode: StatusCodes.Status410Gone, title: IdentityMessages.Get("identity.verification.expiredTitle"),
                detail: result.Error.Description,
                extensions: new Dictionary<string, object?> { ["code"] = result.Error.Code });
        return result.ToProblemDetails();
    }

    /// <summary>
    /// 重发验证邮件。无论邮箱是否存在、是否已验证、是否超出限额,一律 202 —— 不泄露账号信息。
    /// 限额见 EmailVerificationOptions(每小时总计 4 封,含注册那封)。
    /// </summary>
    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> ResendVerification([FromBody] ResendVerificationCommand command, CancellationToken ct)
    {
        await sender.Send(command, ct);
        return Microsoft.AspNetCore.Http.Results.Json(new { status = "accepted" }, statusCode: StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// S06 忘记密码:发送重置链接。Turnstile 失败回 400;其余一律 202(不泄露邮箱是否注册)。
    /// 每用户每小时最多 3 封(超出静默不发)。
    /// </summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> ForgotPassword([FromBody] ForgotPasswordCommand command, CancellationToken ct)
    {
        var result = await sender.Send(command, ct);
        return result.IsSuccess
            ? Microsoft.AspNetCore.Http.Results.Json(new { status = "accepted" }, statusCode: StatusCodes.Status202Accepted)
            : result.ToProblemDetails();
    }

    /// <summary>
    /// S06 重置密码:凭重置链接中的令牌设新密码。成功 204 并撤销全部会话(用户随后正常登录);
    /// 过期 410(auth.resetExpired);无效或已用 400(auth.resetInvalid)。
    /// </summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    public async Task<IResult> ResetPassword([FromBody] ResetPasswordCommand command, CancellationToken ct)
    {
        var result = await sender.Send(command, ct);
        if (result.IsSuccess) return Microsoft.AspNetCore.Http.Results.NoContent();
        if (result.Error.Code == ResetPasswordCommandHandler.ExpiredCode)
            return Microsoft.AspNetCore.Http.Results.Problem(
                statusCode: StatusCodes.Status410Gone, title: "Reset link expired",
                detail: result.Error.Description,
                extensions: new Dictionary<string, object?> { ["code"] = result.Error.Code });
        return result.ToProblemDetails();
    }

    /// <summary>
    /// 登录,返回 access token + refresh token。
    /// 票241 收敛日:IssuanceEnabled=false 时回 410,用户下次刷新时被迫走
    /// Logto 重登录(不是全量踢下线);回滚时翻回 true + Identity 重启即恢复签发。
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IResult> Login([FromBody] LoginCommand command, CancellationToken ct)
    {
        if (!legacyAuth.Value.IssuanceEnabled)
            return Microsoft.AspNetCore.Http.Results.Problem(
                statusCode: StatusCodes.Status410Gone, title: IdentityMessages.Get("identity.legacy.loginClosedTitle"),
                detail: IdentityMessages.Get("identity.legacy.useLogto"));
        var cmd = command with { Device = command.Device ?? Request.Headers.UserAgent.FirstOrDefault() };
        var result = await sender.Send(cmd, ct);
        if (result.IsSuccess) return Microsoft.AspNetCore.Http.Results.Ok(result.Value);
        // S08:宽限期内的账号 → 409 + 到期日(Error.Description 为 ISO 时间),前端据此显示恢复入口
        if (result.Error.Code == LoginCommandHandler.PendingDeletionCode)
            return Microsoft.AspNetCore.Http.Results.Problem(
                statusCode: StatusCodes.Status409Conflict, title: "Conflict",
                detail: IdentityMessages.Get("identity.account.pendingDeletion"),
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = result.Error.Code,
                    ["scheduledFor"] = result.Error.Description
                });
        return result.ToProblemDetails();
    }

    /// <summary>
    /// S08:申请删除自己的账号。密码用户输入 password;Google 用户输入 confirmEmail。
    /// 立即锁定、撤销全部刷新令牌,30 天后硬删。返回 202 与到期时间。
    /// </summary>
    [HttpDelete("me")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IResult> RequestAccountDeletion([FromBody] DeleteAccountBody? body, CancellationToken ct)
    {
        var userId = currentUser.UserId;
        if (userId is null) return Microsoft.AspNetCore.Http.Results.Unauthorized();

        var result = await sender.Send(new RequestAccountDeletionCommand(
            userId.Value, body?.Password, body?.ConfirmEmail), ct);
        return result.IsSuccess
            ? Microsoft.AspNetCore.Http.Results.Json(new { status = "pendingDeletion", scheduledFor = result.Value },
                statusCode: StatusCodes.Status202Accepted)
            : result.ToProblemDetails();
    }

    /// <summary>S08:宽限期内恢复账号(邮箱 + 密码)。成功即签发会话;已过期回 409 auth.deletionExpired。</summary>
    [HttpPost("restore")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IResult> Restore([FromBody] RestoreAccountCommand command, CancellationToken ct)
    {
        var result = await sender.Send(command, ct);
        return result.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(result.Value) : result.ToProblemDetails();
    }

    public sealed record DeleteAccountBody(string? Password, string? ConfirmEmail);

    /// <summary>用刷新令牌换取新的访问令牌(轮转 + 复用检测)。收敛日同 login 回 410。</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IResult> Refresh([FromBody] RefreshTokenCommand command, CancellationToken ct)
    {
        if (!legacyAuth.Value.IssuanceEnabled)
            return Microsoft.AspNetCore.Http.Results.Problem(
                statusCode: StatusCodes.Status410Gone, title: IdentityMessages.Get("identity.legacy.refreshClosedTitle"),
                detail: IdentityMessages.Get("identity.legacy.useLogto"));
        var result = await sender.Send(command, ct);
        return result.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(result.Value) : result.ToProblemDetails();
    }

    /// <summary>登出(撤销当前刷新令牌)。</summary>
    [HttpPost("logout")]
    [Authorize]
    public async Task<IResult> Logout([FromBody] LogoutCommand command, CancellationToken ct)
    {
        var result = await sender.Send(command, ct);
        return result.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : result.ToProblemDetails();
    }

    /// <summary>
    /// 匿名公开配置:Turnstile 站点密钥(环境变量 Turnstile__SiteKey)与 Google 登录开关。
    /// 前端登录/注册页启动时读取,不在构建期写死密钥。
    /// </summary>
    [HttpGet("client-config")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IResult ClientConfig(
        [FromServices] Microsoft.Extensions.Options.IOptions<YourInterview.BuildingBlocks.Security.TurnstileOptions> turnstile,
        [FromServices] YourInterview.Services.Identity.Infrastructure.Services.GoogleOAuthService google) =>
        Microsoft.AspNetCore.Http.Results.Ok(new
        {
            turnstileSiteKey = turnstile.Value.SiteKey,
            googleEnabled = google.IsConfigured
        });

    /// <summary>获取当前登录用户(含角色与权限点,前端据此渲染菜单)。</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(UserProfile), StatusCodes.Status200OK)]
    public async Task<IResult> Me(CancellationToken ct)
    {
        var userId = currentUser.UserId;
        if (userId is null) return Microsoft.AspNetCore.Http.Results.Unauthorized();

        var result = await sender.Send(new GetCurrentUserQuery(userId.Value), ct);
        return result.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(result.Value) : result.ToProblemDetails();
    }

    /// <summary>修改自己的密码(会踢掉其它设备)。</summary>
    [HttpPost("change-password")]
    [Authorize]
    public async Task<IResult> ChangePassword([FromBody] ChangePasswordRequest body, CancellationToken ct)
    {
        var userId = currentUser.UserId;
        if (userId is null) return Microsoft.AspNetCore.Http.Results.Unauthorized();

        var result = await sender.Send(
            new ChangePasswordCommand(userId.Value, body.CurrentPassword, body.NewPassword), ct);
        return result.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : result.ToProblemDetails();
    }

    /// <summary>更新自己的资料。</summary>
    [HttpPut("me")]
    [Authorize]
    public async Task<IResult> UpdateProfile([FromBody] UpdateProfileRequest body, CancellationToken ct)
    {
        var userId = currentUser.UserId;
        if (userId is null) return Microsoft.AspNetCore.Http.Results.Unauthorized();

        var result = await sender.Send(new UpdateProfileCommand(
            userId.Value, body.DisplayName, body.AvatarUrl, body.PreferredLanguage, body.TimeZone, body.Version,
            body.ReminderEmailEnabled), ct);
        return result.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(result.Value) : result.ToProblemDetails();
    }

    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
    public sealed record UpdateProfileRequest(string DisplayName, string? AvatarUrl, string? PreferredLanguage, string? TimeZone, uint? Version = null, bool? ReminderEmailEnabled = null); // 票101 Version:读时 xmin
}

/// <summary>
/// 管理后台控制器。整控制器要求已认证 + 具体权限点(MVP 权限模型)。
/// 每个动作单独挂权限策略 —— 这是"最小权限原则"的落地。
/// </summary>
[ApiController]
[Route("api/admin")]
[Authorize]
[Produces("application/json")]
public sealed class AdminController(ISender sender) : ControllerBase
{
    // ---------- 概览 ----------

    [HttpGet("stats")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersRead)]
    public async Task<IResult> Stats(CancellationToken ct)
    {
        var r = await sender.Send(new AdminStatsQuery(), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(r.Value) : r.ToProblemDetails();
    }

    // ---------- 用户 ----------

    [HttpGet("users")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersRead)]
    public async Task<IResult> ListUsers([FromQuery] string? search, [FromQuery] string? role,
        [FromQuery] bool? isActive, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var r = await sender.Send(new AdminUserQuery(search, role, isActive, page, pageSize), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(r.Value) : r.ToProblemDetails();
    }

    [HttpPost("users")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersWrite)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public async Task<IResult> CreateUser([FromBody] AdminCreateUserCommand command, CancellationToken ct)
    {
        var r = await sender.Send(command, ct);
        return r.IsSuccess
            ? Microsoft.AspNetCore.Http.Results.Created($"/api/admin/users/{r.Value}", new { id = r.Value })
            : r.ToProblemDetails();
    }

    [HttpPut("users/{id:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersWrite)]
    public async Task<IResult> UpdateUser(Guid id, [FromBody] AdminUpdateUserBody body, CancellationToken ct)
    {
        var r = await sender.Send(new AdminUpdateUserCommand(id, body.DisplayName, body.IsActive,
            body.RequirePasswordChange, body.Roles, body.Version), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : r.ToProblemDetails();
    }

    [HttpPost("users/{id:guid}/reset-password")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersWrite)]
    public async Task<IResult> ResetPassword(Guid id, [FromBody] ResetPasswordBody body, CancellationToken ct)
    {
        var r = await sender.Send(new AdminResetPasswordCommand(id, body.NewPassword), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : r.ToProblemDetails();
    }

    /// <summary>
    /// M2.4:解锁因连续登录失败被临时锁定的账号。
    /// 锁是自动的(8 次失败锁 15 分钟),但真实用户可能就在外地等着 —— 没有人工解锁只能干等。
    /// </summary>
    [HttpPost("users/{id:guid}/unlock")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersWrite)]
    public async Task<IResult> UnlockUser(Guid id, CancellationToken ct)
    {
        var r = await sender.Send(new AdminUnlockUserCommand(id), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : r.ToProblemDetails();
    }

    [HttpDelete("users/{id:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersWrite)]
    public async Task<IResult> DeleteUser(Guid id, CancellationToken ct,
        [FromHeader(Name = "If-Match")] string? ifMatch = null)
    {
        // S08:管理员删除与自助删除走同一宽限期路径(30 天,可恢复)。返回 202 与到期时间。
        var r = await sender.Send(new AdminDeleteUserCommand(id, ConcurrencyPin.ParseIfMatch(ifMatch)), ct);
        return r.IsSuccess
            ? Microsoft.AspNetCore.Http.Results.Json(new { status = "pendingDeletion", scheduledFor = r.Value },
                statusCode: StatusCodes.Status202Accepted)
            : r.ToProblemDetails();
    }

    /// <summary>S08:撤销待删除账号的删除申请(管理员"撤销删除")。</summary>
    [HttpPost("users/{id:guid}/cancel-deletion")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersWrite)]
    public async Task<IResult> CancelUserDeletion(Guid id, CancellationToken ct)
    {
        var r = await sender.Send(new AdminCancelAccountDeletionCommand(id), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : r.ToProblemDetails();
    }

    /// <summary>S08:清理中的账号手动重试未确认服务的清理(管理员"重试清理")。</summary>
    [HttpPost("users/{id:guid}/retry-purge")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersWrite)]
    public async Task<IResult> RetryUserPurge(Guid id, CancellationToken ct)
    {
        var r = await sender.Send(new AdminRetryAccountPurgeCommand(id), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : r.ToProblemDetails();
    }

    // ---------- 角色 ----------

    [HttpGet("roles")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersRead)]
    public async Task<IResult> ListRoles(CancellationToken ct)
    {
        var r = await sender.Send(new AdminRolesQuery(), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(r.Value) : r.ToProblemDetails();
    }

    [HttpPost("roles")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminRolesWrite)]
    public async Task<IResult> CreateRole([FromBody] AdminUpsertRoleCommand command, CancellationToken ct)
    {
        var r = await sender.Send(command with { RoleId = null }, ct);
        return r.IsSuccess
            ? Microsoft.AspNetCore.Http.Results.Created($"/api/admin/roles/{r.Value}", new { id = r.Value })
            : r.ToProblemDetails();
    }

    [HttpPut("roles/{id:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminRolesWrite)]
    public async Task<IResult> UpdateRole(Guid id, [FromBody] AdminUpsertRoleBody body, CancellationToken ct)
    {
        var r = await sender.Send(new AdminUpsertRoleCommand(id, body.Name, body.Description, body.Permissions, body.Version), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : r.ToProblemDetails();
    }

    [HttpDelete("roles/{id:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminRolesWrite)]
    public async Task<IResult> DeleteRole(Guid id, CancellationToken ct,
        [FromHeader(Name = "If-Match")] string? ifMatch = null)
    {
        var r = await sender.Send(new AdminDeleteRoleCommand(id, ConcurrencyPin.ParseIfMatch(ifMatch)), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : r.ToProblemDetails();
    }

    [HttpGet("permissions")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminUsersRead)]
    public async Task<IResult> PermissionCatalog(CancellationToken ct)
    {
        var r = await sender.Send(new AdminPermissionCatalogQuery(), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(r.Value) : r.ToProblemDetails();
    }

    // ---------- 审计 ----------

    [HttpGet("audit")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminAuditRead)]
    public async Task<IResult> Audit([FromQuery] string? action, [FromQuery] Guid? userId,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var r = await sender.Send(new AdminAuditLogQuery(action, userId, from, to, page, pageSize), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.Ok(r.Value) : r.ToProblemDetails();
    }

    // ---------- 内容查看授权(S09) ----------

    /// <summary>管理员以只读身份查看用户内容:需理由,授权 30 分钟,返回只读授权令牌。</summary>
    [HttpPost("users/{id:guid}/content-access")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminContentModerate)]
    public async Task<IResult> IssueContentAccess(Guid id, [FromBody] ContentAccessBody body, CancellationToken ct)
    {
        var r = await sender.Send(new IssueContentGrantCommand(id, body.Reason), ct);
        return r.IsSuccess
            ? Microsoft.AspNetCore.Http.Results.Ok(new { grantId = r.Value.GrantId, targetUserId = r.Value.TargetUserId,
                token = r.Value.Token, expiresAt = r.Value.ExpiresAt })
            : r.ToProblemDetails();
    }

    /// <summary>撤销内容查看授权(立即生效:各服务下次请求时核验)。</summary>
    [HttpDelete("content-access/{grantId:guid}")]
    [Authorize(Policy = PermissionPolicy.Prefix + Permissions.AdminContentModerate)]
    public async Task<IResult> RevokeContentAccess(Guid grantId, CancellationToken ct)
    {
        var r = await sender.Send(new RevokeContentGrantCommand(grantId), ct);
        return r.IsSuccess ? Microsoft.AspNetCore.Http.Results.NoContent() : r.ToProblemDetails();
    }

    public sealed record ContentAccessBody(string Reason);

    public sealed record AdminUpdateUserBody(string DisplayName, bool IsActive, bool RequirePasswordChange, string[] Roles, uint? Version = null); // 票101 Version
    public sealed record ResetPasswordBody(string NewPassword);
    public sealed record AdminUpsertRoleBody(string Name, string? Description, string[] Permissions, uint? Version = null); // 票101 Version
}
