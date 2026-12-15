using YourInterview.Services.Identity.Localization;
using YourInterview.BuildingBlocks.Security;
using MediatR;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YourInterview.BuildingBlocks.Persistence;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Identity.Application.Abstractions;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.SharedContracts.Security;

namespace YourInterview.Services.Identity.Application.Auth;

// ============================ 契约 ============================

public sealed record AuthTokens(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt);
public sealed record UserProfile(
    Guid Id, string Email, string DisplayName, string? AvatarUrl,
    bool MustChangePassword, string[] Roles, string[] Permissions,
    DateTimeOffset? LastLoginAt, string? PreferredLanguage, string? TimeZone,
    DateTimeOffset CreatedAt,
    uint Version = 0, bool ReminderEmailEnabled = true,
    bool HasPassword = true); // 票101 Version:行 xmin(读时回传给全量保存)

public sealed record AuthResult(AuthTokens Tokens, UserProfile Profile);

/// <summary>
/// 注册(S05):只建号并发验证邮件,不签发任何令牌(回执 <see cref="RegistrationAccepted"/>)。
/// TurnstileToken 由前端 Turnstile 控件签发,处理器先于一切业务校验它。
/// PreferredLanguage 为注册时的界面语言(zh/en/fr),决定验证邮件文种;缺省按 en。
/// TurnstileToken 由前端 Turnstile 控件签发(S07),处理器先于查重校验它。
/// </summary>
public sealed record RegisterUserCommand(string Email, string DisplayName, string Password, string? TurnstileToken = null, string? PreferredLanguage = null)
    : IRequest<Result<RegistrationAccepted>>;

/// <summary>登录。TurnstileToken 同上;人机验证失败不计入账号失败次数。</summary>
public sealed record LoginCommand(string Email, string Password, string? Device = null, string? TurnstileToken = null)
    : IRequest<Result<AuthResult>>;

/// <summary>
/// 服务账号登录(module-review 2026-12 · 服务间取令牌)。仅由 <c>/api/internal/auth/service-login</c> 发出,
/// 网关不转发 /api/internal。不做 Turnstile(服务进程没有浏览器);账号必须持有 Service 角色,否则按凭据错误拒绝。
/// 绝不能暴露给公开端点:公开登录仍须人机验证。
/// </summary>
public sealed record ServiceLoginCommand(string Email, string Password, string? Device = null)
    : IRequest<Result<AuthResult>>;

/// <summary>认证错误码(前端据 code 做本地化文案)。</summary>
public static class AuthErrors
{
    public const string BotCheckFailedCode = "auth.botCheckFailed";

    public static Error BotCheckFailed() =>
        Error.Validation(BotCheckFailedCode, IdentityMessages.Get("identity.auth.botCheckFailed"));
}

/// <summary>
/// 写 auth.login.failed 审计行。只记原因码、用户(已知时)、IP、UA;绝不写入尝试的密码或邮箱。
/// 与业务同一 DbContext、同一次 SaveChanges 写入(见 AuditSaveChangesInterceptor 的取舍说明)。
/// </summary>
internal static class LoginAudit
{
    public const string Action = "auth.login.failed";

    public static void WriteFailed(IdentityDbContext db, ICurrentUser currentUser, Guid? userId, string reason) =>
        db.AuditLogs.Add(new AuditLog(
            userId, Action, userId is null ? "Auth" : "AppUser", userId?.ToString(), reason,
            Truncate(currentUser.IpAddress, 64), Truncate(currentUser.UserAgent, 512), false));

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}

public sealed record RefreshTokenCommand(string RefreshToken, string? Device = null)
    : IRequest<Result<AuthResult>>;

public sealed record LogoutCommand(string RefreshToken) : IRequest<Result>;

public sealed record ChangePasswordCommand(Guid UserId, string CurrentPassword, string NewPassword)
    : IRequest<Result>;

public sealed record UpdateProfileCommand(Guid UserId, string DisplayName, string? AvatarUrl, string? PreferredLanguage, string? TimeZone, uint? Version = null, bool? ReminderEmailEnabled = null) // 票101 Version:读时 xmin
    : IRequest<Result<UserProfile>>;

public sealed record GetCurrentUserQuery(Guid UserId) : IRequest<Result<UserProfile>>;

// ============================ 校验 ============================

public sealed class RegisterUserCommandValidator : AbstractValidator<RegisterUserCommand>
{
    public RegisterUserCommandValidator()
    {
        // 票107:文案分挂各规则(WithMessage 只挂紧邻的前一条规则)——原写法把
        // 格式文案挂在 MaximumLength 上,超长邮箱被误标格式错误、空值只回英文默认。
        RuleFor(x => x.Email).NotEmpty().WithMessage(_ => IdentityMessages.Get("identity.validation.emailRequired"))
            .EmailAddress().WithMessage(_ => IdentityMessages.Get("identity.validation.emailInvalid"))
            .MaximumLength(320).WithMessage(_ => IdentityMessages.Get("identity.validation.emailTooLong"));
        RuleFor(x => x.DisplayName).NotEmpty().WithMessage(_ => IdentityMessages.Get("identity.validation.displayNameRequired"))
            .MaximumLength(200).WithMessage(_ => IdentityMessages.Get("identity.validation.displayNameTooLong"));
        PasswordPolicy.Apply(RuleFor(x => x.Password));
        RuleFor(x => x.PreferredLanguage)
            .Must(l => l is null || l is "zh" or "en" or "fr")
            .WithMessage(_ => IdentityMessages.Get("identity.validation.languageUnsupported"));
    }
}

/// <summary>
/// 密码强度规则(注册与忘记密码重置共用,S06)。规则与文案保持不变:至少 12 位,
/// 含大写、小写、数字与特殊字符。
/// </summary>
public static class PasswordPolicy
{
    public static IRuleBuilderOptions<T, string> Apply<T>(IRuleBuilder<T, string> rule) =>
        rule
            .NotEmpty()
            .MinimumLength(12).WithMessage(_ => IdentityMessages.Get("identity.validation.passwordMinLength"))
            .Matches("[A-Z]").WithMessage(_ => IdentityMessages.Get("identity.validation.passwordUppercase"))
            .Matches("[a-z]").WithMessage(_ => IdentityMessages.Get("identity.validation.passwordLowercase"))
            .Matches("[0-9]").WithMessage(_ => IdentityMessages.Get("identity.validation.passwordDigit"))
            .Matches("[^a-zA-Z0-9]").WithMessage(_ => IdentityMessages.Get("identity.validation.passwordSpecial"));
}

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.Password).NotEmpty();
    }
}

public sealed class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.NewPassword)
            .NotEmpty().MinimumLength(12)
            .Matches("[A-Z]").Matches("[a-z]").Matches("[0-9]").Matches("[^a-zA-Z0-9]");
        RuleFor(x => x.NewPassword).NotEqual(x => x.CurrentPassword)
            .WithMessage(_ => IdentityMessages.Get("identity.validation.newPasswordSameAsCurrent"));
    }
}

/// <summary>
/// 改资料入参校验(M2.2)。此前 UpdateProfileCommand 没有校验器,
/// 传空 DisplayName 会直接把名字改成空串。
/// 语言只认 zh/en/fr(前端 i18n 字典就这三种,存别的值等于脏数据);
/// 头像只存 URL(≤2048),时区只存 IANA 名(≤64)。
/// </summary>
public sealed class UpdateProfileCommandValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileCommandValidator()
    {
        RuleFor(x => x.DisplayName).NotEmpty().WithMessage(_ => IdentityMessages.Get("identity.validation.displayNameRequired"))
            .MaximumLength(200).WithMessage(_ => IdentityMessages.Get("identity.validation.displayNameTooLong"));
        RuleFor(x => x.PreferredLanguage)
            .Must(l => l is null || l is "zh" or "en" or "fr")
            .WithMessage(_ => IdentityMessages.Get("identity.validation.languageUnsupported"));
        RuleFor(x => x.TimeZone).MaximumLength(64);
        RuleFor(x => x.AvatarUrl).MaximumLength(2048);
    }
}

// ============================ 共享逻辑 ============================

/// <summary>
/// 权限解析:用户 → 角色 → 权限集合。缓存友好(可后续加 Redis 二级缓存)。
/// </summary>
public sealed class UserPermissionResolver(IdentityDbContext db)
{
    public async Task<(string[] Roles, string[] Permissions)> ResolveAsync(Guid userId, CancellationToken ct)
    {
        var roleIds = await db.UserRoles.Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToListAsync(ct);
        if (roleIds.Count == 0) return ([], []);

        var roles = await db.Roles.Where(r => roleIds.Contains(r.Id))
            .Select(r => r.Name).ToListAsync(ct);

        var permissions = await db.RolePermissions.Where(rp => roleIds.Contains(rp.RoleId))
            .Select(rp => rp.Permission).Distinct().ToListAsync(ct);

        return (roles.ToArray(), permissions.ToArray());
    }
}

/// <summary>把 token + 权限组装成前端要的响应。</summary>
public sealed class AuthResponseBuilder(
    IdentityDbContext db,
    IJwtTokenService jwt,
    UserPermissionResolver resolver,
    Microsoft.Extensions.Options.IOptions<JwtOptions> jwtOptions,
    TimeProvider clock)
{
    private readonly JwtOptions _o = jwtOptions.Value;

    public async Task<AuthResult> BuildAsync(AppUser user, string? device, string? ip, CancellationToken ct)
    {
        var (roles, permissions) = await resolver.ResolveAsync(user.Id, ct);
        var (access, accessExp) = jwt.CreateAccessToken(user, roles, permissions);

        var rawRefresh = jwt.CreateRawRefreshToken();
        var refreshExpires = clock.GetUtcNow().AddDays(_o.RefreshTokenDays);
        var refresh = new RefreshToken(user.Id, TokenHasher.Hash(rawRefresh), refreshExpires, device, ip);
        db.RefreshTokens.Add(refresh);
        await db.SaveChangesAsync(ct);

        var profile = new UserProfile(user.Id, user.Email, user.DisplayName, user.AvatarUrl,
            user.MustChangePassword, roles, permissions, user.LastLoginAt, user.PreferredLanguage,
            user.TimeZone, user.CreatedAt,
            db.Entry(user).Property<uint>("xmin").CurrentValue, user.ReminderEmailEnabled,
            user.HasPassword); // 票101

        return new AuthResult(
            new AuthTokens(access, accessExp, rawRefresh, refreshExpires),
            profile);
    }
}

// ============================ 处理器 ============================

public sealed class RegisterUserCommandHandler(
    IdentityDbContext db,
    IPasswordHasher hasher,
    VerificationMailer mailer,
    TimeProvider clock,
    ICurrentUser currentUser,
    ITurnstileVerifier turnstile,
    ILogger<RegisterUserCommandHandler> logger)
    : IRequestHandler<RegisterUserCommand, Result<RegistrationAccepted>>
{
    public async Task<Result<RegistrationAccepted>> Handle(RegisterUserCommand request, CancellationToken ct)
    {
        // 校验已由 ValidationBehavior 完成;人机验证先于查重,避免批量探测邮箱是否已注册
        if (!await turnstile.VerifyAsync(request.TurnstileToken, currentUser.IpAddress, ct))
            return Result.Failure<RegistrationAccepted>(AuthErrors.BotCheckFailed());

        var email = AppUser.Normalize(request.Email);

        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            return Result.Failure<RegistrationAccepted>(Error.Conflict("Auth.EmailTaken", IdentityMessages.Get("identity.auth.emailTaken")));

        var user = new AppUser(email, request.DisplayName, hasher.Hash(request.Password));
        user.SetLanguage(request.PreferredLanguage);
        db.Users.Add(user);

        // 新用户默认给 User 角色
        var defaultRole = await db.Roles.FirstOrDefaultAsync(r => r.Name == Roles.User, ct);
        if (defaultRole is not null) user.AssignRole(defaultRole.Id);

        // S05:未验证。令牌与验证邮件同一事务入库;不签发任何令牌。
        mailer.Enqueue(user, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        logger.LogInformation("新用户注册,待验证邮箱 {Email}", email);

        return Result.Success(new RegistrationAccepted(email));
    }
}

public sealed class LoginCommandHandler(
    IdentityDbContext db,
    IPasswordHasher hasher,
    AuthResponseBuilder authBuilder,
    ICurrentUser currentUser,
    ITurnstileVerifier turnstile,
    ILogger<LoginCommandHandler> logger)
    : IRequestHandler<LoginCommand, Result<AuthResult>>, IRequestHandler<ServiceLoginCommand, Result<AuthResult>>
{
    /// <summary>未验证邮箱登录被拒的错误码(前端据此显示"请先验证邮箱"并提供重发)。</summary>
    public const string EmailNotVerifiedCode = "auth.emailNotVerified";

    /// <summary>账号处于删除宽限期的错误码(409)。</summary>
    public const string PendingDeletionCode = "auth.pendingDeletion";

    public async Task<Result<AuthResult>> Handle(LoginCommand request, CancellationToken ct)
    {
        // 人机验证先于账号判断:没有有效令牌的请求既不查账号,也不计入账号失败次数
        if (!await turnstile.VerifyAsync(request.TurnstileToken, currentUser.IpAddress, ct))
            return Result.Failure<AuthResult>(AuthErrors.BotCheckFailed());

        return await AuthenticateAsync(request.Email, request.Password, request.Device, serviceAccountOnly: false, ct);
    }

    /// <summary>服务账号登录:不做人机验证,只接受持有 Service 角色的账号(见 <see cref="ServiceLoginCommand"/>)。</summary>
    public Task<Result<AuthResult>> Handle(ServiceLoginCommand request, CancellationToken ct) =>
        AuthenticateAsync(request.Email, request.Password, request.Device, serviceAccountOnly: true, ct);

    /// <summary>同一账号并发登录时的最大尝试次数。</summary>
    private const int MaxLoginAttempts = 5;

    private async Task<Result<AuthResult>> AuthenticateAsync(string rawEmail, string password, string? device,
        bool serviceAccountOnly, CancellationToken ct)
    {
        // 登录会写用户行(最后登录时间 / 失败计数),两处同时登录会撞 xmin:重读后重做,不把 409 抛给用户
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await AuthenticateOnceAsync(rawEmail, password, device, serviceAccountOnly, ct);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxLoginAttempts)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<Result<AuthResult>> AuthenticateOnceAsync(string rawEmail, string password, string? device,
        bool serviceAccountOnly, CancellationToken ct)
    {
        var email = AppUser.Normalize(rawEmail);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        // 统一错误信息:不泄露"邮箱是否存在"(防用户枚举)
        if (user is null)
        {
            logger.LogWarning("登录失败(用户不存在) {Email} from {Ip}", email, currentUser.IpAddress);
            LoginAudit.WriteFailed(db, currentUser, null, "unknown_account");
            await db.SaveChangesAsync(ct);
            return Result.Failure<AuthResult>(Error.Unauthorized(IdentityMessages.Get("identity.auth.invalidCredentials")));
        }

        if (user.IsLockedOut())
        {
            LoginAudit.WriteFailed(db, currentUser, user.Id, "locked");
            await db.SaveChangesAsync(ct);
            return Result.Failure<AuthResult>(Error.Forbidden(IdentityMessages.Get("identity.auth.lockedOut")));
        }

        if (!user.IsActive)
            return Result.Failure<AuthResult>(Error.Forbidden(IdentityMessages.Get("identity.account.disabled")));

        if (!hasher.Verify(password, user.PasswordHash))
        {
            user.RecordFailedLogin();
            LoginAudit.WriteFailed(db, currentUser, user.Id, "wrong_password");
            await db.SaveChangesAsync(ct);
            logger.LogWarning("登录失败(密码错误) {Email} 第 {Count} 次", email, user.FailedLoginAttempts);
            return Result.Failure<AuthResult>(Error.Unauthorized(IdentityMessages.Get("identity.auth.invalidCredentials")));
        }

        // 服务端点:非服务账号即使密码正确也不签发令牌(与凭据错误同一口径,不泄露账号类型)
        if (serviceAccountOnly && !await db.UserRoles.AnyAsync(ur => ur.UserId == user.Id && ur.Role.Name == Roles.Service, ct))
            return Result.Failure<AuthResult>(Error.Unauthorized(IdentityMessages.Get("identity.auth.invalidCredentials")));

        // S08:宽限期内的账号:密码验对后明示待删除(409 + 到期日),由前端提供"恢复账号"。
        // Description 承载 ISO 到期时间(控制器据此写入 scheduledFor 扩展字段)。
        if (user.Status == AccountStatus.PendingDeletion)
            return Result.Failure<AuthResult>(new Error(PendingDeletionCode,
                (user.DeletionScheduledFor ?? DateTimeOffset.UtcNow).ToString("O"), ErrorType.Conflict));

        // S05:密码验对之后才查验证状态 —— 未验证的账号不能用来探测邮箱是否注册(那一步已在前面统一回 401)。
        if (!user.IsEmailVerified)
            return Result.Failure<AuthResult>(new Error(EmailNotVerifiedCode,
                IdentityMessages.Get("identity.auth.emailNotVerified"), ErrorType.Forbidden));

        user.MarkPasswordKnown();

        // 参数升级:老哈希强度不够时,登录成功顺手重哈希
        if (hasher.NeedsRehash(user.PasswordHash)) user.ChangePassword(hasher.Hash(password));

        user.RecordSuccessfulLogin();
        await db.SaveChangesAsync(ct);

        var result = await authBuilder.BuildAsync(user, device, currentUser.IpAddress, ct);
        return Result.Success(result);
    }
}

public sealed class RefreshTokenCommandHandler(
    IdentityDbContext db,
    AuthResponseBuilder authBuilder,
    ICurrentUser currentUser,
    ILogger<RefreshTokenCommandHandler> logger)
    : IRequestHandler<RefreshTokenCommand, Result<AuthResult>>
{
    public async Task<Result<AuthResult>> Handle(RefreshTokenCommand request, CancellationToken ct)
    {
        var hash = TokenHasher.Hash(request.RefreshToken);
        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (token is null)
            return Result.Failure<AuthResult>(Error.Unauthorized(IdentityMessages.Get("identity.auth.refreshTokenInvalid")));

        // ⚠️ 令牌复用检测:已撤销的令牌再次出现 = 可能被窃取 → 撤销该用户全部令牌
        if (token.RevokedAt is not null)
        {
            logger.LogWarning("检测到刷新令牌复用!UserId={UserId} —— 撤销该用户全部令牌", token.UserId);
            var all = await db.RefreshTokens.Where(t => t.UserId == token.UserId && t.RevokedAt == null).ToListAsync(ct);
            foreach (var t in all) t.Revoke("检测到令牌复用,安全撤销");
            await db.SaveChangesAsync(ct);
            return Result.Failure<AuthResult>(Error.Unauthorized(IdentityMessages.Get("identity.auth.refreshTokenReused")));
        }

        if (token.ExpiresAt <= DateTimeOffset.UtcNow)
            return Result.Failure<AuthResult>(Error.Unauthorized(IdentityMessages.Get("identity.auth.refreshTokenExpired")));

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == token.UserId, ct);
        if (user is null || !user.IsActive || user.Status != AccountStatus.Active)
            return Result.Failure<AuthResult>(Error.Unauthorized(IdentityMessages.Get("identity.auth.userUnavailable")));

        // 轮转:旧令牌立即失效,签发新令牌
        var result = await authBuilder.BuildAsync(user, request.Device ?? token.Device, currentUser.IpAddress, ct);
        var newHash = TokenHasher.Hash(result.Tokens.RefreshToken);
        var newToken = await db.RefreshTokens.FirstAsync(t => t.TokenHash == newHash, ct);
        token.Revoke("已轮转", newToken.Id);
        await db.SaveChangesAsync(ct);

        return Result.Success(result);
    }
}

public sealed class LogoutCommandHandler(IdentityDbContext db)
    : IRequestHandler<LogoutCommand, Result>
{
    public async Task<Result> Handle(LogoutCommand request, CancellationToken ct)
    {
        var hash = TokenHasher.Hash(request.RefreshToken);
        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is null) return Result.Success();
        token.Revoke("用户登出");
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class ChangePasswordCommandHandler(
    IdentityDbContext db,
    IPasswordHasher hasher,
    ILogger<ChangePasswordCommandHandler> logger)
    : IRequestHandler<ChangePasswordCommand, Result>
{
    public async Task<Result> Handle(ChangePasswordCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure(IdentityMessages.UserNotFound());

        if (!hasher.Verify(request.CurrentPassword, user.PasswordHash))
            return Result.Failure(Error.Validation("Auth.WrongPassword", IdentityMessages.Get("identity.auth.currentPasswordIncorrect")));

        user.ChangePassword(hasher.Hash(request.NewPassword));

        // 改密后撤销所有刷新令牌(强制其它设备重新登录)
        var tokens = await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in tokens) t.Revoke("密码已修改");

        await db.SaveChangesAsync(ct);
        logger.LogInformation("用户 {UserId} 修改密码,已撤销 {Count} 个令牌", user.Id, tokens.Count);
        return Result.Success();
    }
}

public sealed class UpdateProfileCommandHandler(IdentityDbContext db, UserPermissionResolver resolver)
    : IRequestHandler<UpdateProfileCommand, Result<UserProfile>>
{
    public async Task<Result<UserProfile>> Handle(UpdateProfileCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure<UserProfile>(IdentityMessages.UserNotFound());

        ConcurrencyPin.Pin(db, user, request.Version); // 票101:旧版本保存 → 409
        user.Rename(request.DisplayName);
        // ⚠️ null = 不修改(保留现值);空串 = 显式清除。
        // 之前无条件 SetAvatar(request.AvatarUrl),而 JSON 里缺省就是 null ——
        // 用户只是改个显示名,Google 头像就被抹掉了(M2.2 修复)。
        if (request.AvatarUrl is not null) user.SetAvatar(request.AvatarUrl);
        user.SetPreferences(request.PreferredLanguage, request.TimeZone);
        user.SetReminderEmailEnabled(request.ReminderEmailEnabled); // S15
        await db.SaveChangesAsync(ct);

        var (roles, permissions) = await resolver.ResolveAsync(user.Id, ct);
        return Result.Success(new UserProfile(user.Id, user.Email, user.DisplayName, user.AvatarUrl,
            user.MustChangePassword, roles, permissions, user.LastLoginAt, user.PreferredLanguage,
            user.TimeZone, user.CreatedAt,
            db.Entry(user).Property<uint>("xmin").CurrentValue, user.ReminderEmailEnabled, user.HasPassword)); // 票101
    }
}

public sealed class GetCurrentUserQueryHandler(IdentityDbContext db, UserPermissionResolver resolver)
    : IRequestHandler<GetCurrentUserQuery, Result<UserProfile>>
{
    public async Task<Result<UserProfile>> Handle(GetCurrentUserQuery request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure<UserProfile>(IdentityMessages.UserNotFound());

        var (roles, permissions) = await resolver.ResolveAsync(user.Id, ct);
        return Result.Success(new UserProfile(user.Id, user.Email, user.DisplayName, user.AvatarUrl,
            user.MustChangePassword, roles, permissions, user.LastLoginAt, user.PreferredLanguage,
            user.TimeZone, user.CreatedAt,
            db.Entry(user).Property<uint>("xmin").CurrentValue, user.ReminderEmailEnabled, user.HasPassword)); // 票101
    }
}
