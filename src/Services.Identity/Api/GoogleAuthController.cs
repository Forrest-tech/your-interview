using YourInterview.Services.Identity.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Application.Logto;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.Services.Identity.Infrastructure.Services;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Identity.Api;

/// <summary>
/// Google 登录(M2.1)。授权码流程:
///   浏览器 → /authorize(302 → Google 授权页)
///   用户点同意 → Google 302 → /callback?code&state
///   后端换身份 → 邮箱找不到就建号(默认 User 角色)→ 发自家 JWT
///   → 302 回前端 /login#access_token=…(fragment 不进服务器日志)
///   票241 灰度期起点:LegacyRegistrationEnabled=false 时不再自动建号,
///   新 Google 身份一律走 Logto Google 连接器 + 审批流。
///
/// 所有失败路径都重定向回登录页带 googleError 参数 —— 中间没有可登录的会话,
/// 返回 500 白页对用户毫无意义。
/// </summary>
[ApiController]
[Route("api/auth/google")]
[Produces("application/json")]
public sealed class GoogleAuthController(
    GoogleOAuthService google,
    IdentityDbContext db,
    IPasswordHasher hasher,
    AuthResponseBuilder authBuilder,
    ICurrentUser currentUser,
    IOptions<LegacyAuthOptions> legacyAuth,
    ILogger<GoogleAuthController> logger) : ControllerBase
{
    private const string StateCookie = "yi.g_state";

    /// <summary>登录页据此决定是否显示 Google 按钮(未配置凭据时隐藏)。</summary>
    [HttpGet("status")]
    [AllowAnonymous]
    public IActionResult Status() => Ok(new { enabled = google.IsConfigured });

    /// <summary>发起 Google 登录。returnUrl(本地路径)原样带回给前端。</summary>
    [HttpGet("authorize")]
    [AllowAnonymous]
    public IActionResult Authorize([FromQuery] string? returnUrl, [FromQuery] bool restore = false)
    {
        if (!google.IsConfigured)
            return FailToLogin(IdentityMessages.Get("identity.google.notConfigured"));

        // returnUrl 只允许站内路径(防开放重定向);为空/非法就回首页
        if (string.IsNullOrWhiteSpace(returnUrl) || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//"))
            returnUrl = "/dashboard";

        var state = GoogleOAuthService.NewState();
        // S08:cookie 格式 state|r-or-l|returnUrl;r 表示用户在宽限期内要求恢复账号
        var restoreFlag = restore ? "r" : "l";
        Response.Cookies.Append(StateCookie, $"{state}|{restoreFlag}|{returnUrl}", new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,   // 回调是跨站顶层 GET 导航,Lax 才会带上 cookie
            MaxAge = TimeSpan.FromMinutes(10),
            Path = "/"
        });

        return Redirect(google.BuildAuthorizeUrl(state));
    }

    /// <summary>Google 授权后的回程。换身份 → 建号/登录 → 带 token 跳回前端。</summary>
    [HttpGet("callback")]
    [AllowAnonymous]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state,
        [FromQuery] string? error, CancellationToken ct)
    {
        // 拆 state(回调里无论对错都要清 cookie)
        var rawState = Request.Cookies.TryGetValue(StateCookie, out var v) ? v : null;
        Response.Cookies.Delete(StateCookie, new CookieOptions { Path = "/" });

        var returnTo = "/dashboard";
        var restoreRequested = false;
        if (!string.IsNullOrEmpty(rawState))
        {
            var parts = rawState.Split('|', 3);
            if (parts.Length == 3 && parts[2].StartsWith('/') && !parts[2].StartsWith("//"))
                returnTo = parts[2];
            restoreRequested = parts.Length == 3 && parts[1] == "r";
        }

        if (!string.IsNullOrEmpty(error))
        {
            logger.LogWarning("Google 登录被用户取消或出错:{Error}", error);
            return FailToLogin(IdentityMessages.Get("identity.google.notCompleted"), returnTo);
        }

        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            return FailToLogin(IdentityMessages.Get("identity.google.missingParameters"), returnTo);

        // state 核对(防 CSRF:发起时种的随机数必须一致)
        if (string.IsNullOrEmpty(rawState) || rawState.Split('|')[0] != state)
            return FailToLogin(IdentityMessages.Get("identity.google.sessionExpired"), returnTo);

        var info = await google.ExchangeAndGetUserAsync(code, ct);
        if (info is null)
        {
            logger.LogWarning("Google 授权码换取失败(code 无效/过期/复用)");
            return FailToLogin(IdentityMessages.Get("identity.google.failed"), returnTo);
        }

        if (!info.EmailVerified)
            return FailToLogin(IdentityMessages.Get("identity.google.emailNotVerified"), returnTo);

        var email = AppUser.Normalize(info.Email);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        if (user is not null && !user.IsActive)
            return FailToLogin(IdentityMessages.Get("identity.account.disabled"), returnTo);

        // S08:宽限期内的账号。普通登录 → 带 pendingDeletion 参数回登录页(前端提供"恢复账号");
        // 恢复请求(state 带 r 标记)→ 撤销删除后正常签发。
        if (user is not null && user.Status == AccountStatus.PendingDeletion)
        {
            if (!restoreRequested)
            {
                var scheduled = (user.DeletionScheduledFor ?? DateTimeOffset.UtcNow).ToString("O");
                return Redirect($"/login?pendingDeletion={Uri.EscapeDataString(scheduled)}"
                                + $"&restoreVia=google&returnUrl={Uri.EscapeDataString(returnTo)}");
            }
            if (user.DeletionScheduledFor is not null && user.DeletionScheduledFor <= DateTimeOffset.UtcNow)
                return FailToLogin(IdentityMessages.Get("identity.account.gracePeriodEnded"), returnTo);
            user.CancelDeletion();
            db.AuditLogs.Add(new AuditLog(user.Id, "auth.account.deletion_restored", "AppUser", user.Id.ToString(),
                "via google", currentUser.IpAddress, currentUser.UserAgent, true));
        }

        if (user is null)
        {
            // 票241 灰度期起点:旧回调不再自动建号 —— 自动建号是第二扇旁门
            // (无审批直接发自家 JWT)。新 Google 身份走 Logto Google 连接器 +
            // 审批流;已有账号不受影响(上方的 IsActive 检查之后直接登录)。
            if (!legacyAuth.Value.LegacyRegistrationEnabled)
                return FailToLogin(IdentityMessages.Get("identity.google.registerViaLogto"), returnTo);

            // Google 账号首次登录:自动注册。密码置为不可登录的随机哈希
            // —— 密码哈希列非空,但随机盐值永远校验不过,密码登录对这类账号天然关闭。
            user = new AppUser(email,
                string.IsNullOrWhiteSpace(info.Name) ? email.Split('@')[0] : info.Name!,
                hasher.Hash(Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")),
                info.Picture);
            user.MarkPasswordUnknown();
            db.Users.Add(user);

            var defaultRole = await db.Roles.FirstOrDefaultAsync(r => r.Name == Roles.User, ct);
            if (defaultRole is not null) user.AssignRole(defaultRole.Id);

            logger.LogInformation("Google 登录自动注册新用户 {Email}", email);
        }
        else if (!string.IsNullOrWhiteSpace(info.Picture) && user.AvatarUrl != info.Picture)
        {
            user.SetAvatar(info.Picture);   // 头像跟随 Google 更新
        }

        // S05:Google 已验证过邮箱(上方 EmailVerified 校验),新建与既有账号一律视为已验证。
        user.MarkEmailVerified(DateTimeOffset.UtcNow);
        user.RecordSuccessfulLogin();
        await db.SaveChangesAsync(ct);

        var result = await authBuilder.BuildAsync(user, "google-oauth", currentUser.IpAddress, ct);

        // token 走 URL fragment(#):不会出现在服务器日志/Referer 里
        var fragment = $"access_token={Uri.EscapeDataString(result.Tokens.AccessToken)}"
            + $"&refresh_token={Uri.EscapeDataString(result.Tokens.RefreshToken)}"
            + $"&expires_at={Uri.EscapeDataString(result.Tokens.AccessTokenExpiresAt.ToString("O"))}"
            + $"&returnUrl={Uri.EscapeDataString(returnTo)}";
        return Redirect($"/login#{fragment}");
    }

    private RedirectResult FailToLogin(string message, string returnUrl = "/login")
        => Redirect($"/login?googleError={Uri.EscapeDataString(message)}"
                    + $"&returnUrl={Uri.EscapeDataString(returnUrl)}");
}
