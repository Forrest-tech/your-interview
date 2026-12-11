using YourInterview.Services.Identity.Localization;
using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Email;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Abstractions;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;

namespace YourInterview.Services.Identity.Application.Auth;

/// <summary>忘记密码参数(配置节 PasswordReset)。</summary>
public sealed class PasswordResetOptions
{
    public const string SectionName = "PasswordReset";

    /// <summary>重置链接有效期(分钟)。比邮箱验证短:它能直接改密码。</summary>
    public int TokenLifetimeMinutes { get; set; } = 30;

    /// <summary>每用户每小时最多入队的重置邮件数。超出静默不发(仍返回 202)。</summary>
    public int MaxRequestsPerHour { get; set; } = 3;
}

/// <summary>
/// 生成重置令牌并入出站表。不 SaveChanges —— 由调用方同一事务提交。
/// 与 <see cref="VerificationMailer"/> 同一约定:令牌原值只进链接,库里只留 SHA-256 哈希。
/// </summary>
public sealed class PasswordResetMailer(
    IdentityDbContext db,
    IOptions<AppPublicOptions> app,
    IOptions<PasswordResetOptions> options)
{
    public void Enqueue(AppUser user, string? requestedIp, DateTimeOffset now)
    {
        var raw = TokenHasher.CreateRaw(32);
        var token = new PasswordResetToken(
            user.Id, TokenHasher.Hash(raw), now.AddMinutes(options.Value.TokenLifetimeMinutes), now, requestedIp);
        db.PasswordResetTokens.Add(token);

        var baseUrl = app.Value.PublicBaseUrl.TrimEnd('/');
        var model = new Dictionary<string, string>
        {
            ["DisplayName"] = user.DisplayName,
            ["ResetUrl"] = $"{baseUrl}/reset-password?token={Uri.EscapeDataString(raw)}",
            ["ExpiryMinutes"] = options.Value.TokenLifetimeMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        db.EmailOutbox.Add(new EmailOutboxMessage(
            user.Email, "reset-password", user.PreferredLanguage ?? "en",
            JsonSerializer.Serialize(model), now, idempotencyKey: "reset-password:" + token.Id));
    }
}

/// <summary>忘记密码(对外永远 202,不泄露邮箱是否注册)。</summary>
public sealed record ForgotPasswordCommand(string Email, string? TurnstileToken = null) : IRequest<Result>;

/// <summary>凭重置链接中的令牌设置新密码。</summary>
public sealed record ResetPasswordCommand(string Token, string NewPassword) : IRequest<Result>;

public sealed class ForgotPasswordCommandValidator : AbstractValidator<ForgotPasswordCommand>
{
    public ForgotPasswordCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(320);
    }
}

public sealed class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(256);
        PasswordPolicy.Apply(RuleFor(x => x.NewPassword));
    }
}

public sealed class ForgotPasswordCommandHandler(
    IdentityDbContext db,
    PasswordResetMailer mailer,
    ITurnstileVerifier turnstile,
    ICurrentUser currentUser,
    IOptions<PasswordResetOptions> options,
    TimeProvider clock,
    ILogger<ForgotPasswordCommandHandler> logger)
    : IRequestHandler<ForgotPasswordCommand, Result>
{
    public async Task<Result> Handle(ForgotPasswordCommand request, CancellationToken ct)
    {
        // 人机验证先于账号查找:无有效令牌的请求既不查账号,也不发信(防批量探测与滥发)。
        if (!await turnstile.VerifyAsync(request.TurnstileToken, currentUser.IpAddress, ct))
            return Result.Failure(AuthErrors.BotCheckFailed());

        var email = AppUser.Normalize(request.Email);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        // 不存在 / 已停用 / 待删除 / 清理中:静默成功,不写库、不发信。
        if (user is null || !user.IsActive || user.Status != AccountStatus.Active) return Result.Success();

        var now = clock.GetUtcNow();
        var windowStart = now.AddHours(-1);
        var requestedInWindow = await db.PasswordResetTokens
            .CountAsync(t => t.UserId == user.Id && t.CreatedAt > windowStart, ct);
        if (requestedInWindow >= options.Value.MaxRequestsPerHour)
        {
            logger.LogInformation("忘记密码邮件被限流 user={UserId} 近 1 小时已发 {Count} 封", user.Id, requestedInWindow);
            return Result.Success();
        }

        // 旧的未用重置链接全部作废:同一时刻只有最新一封有效。
        var outstanding = await db.PasswordResetTokens
            .Where(t => t.UserId == user.Id && t.UsedAt == null)
            .ToListAsync(ct);
        foreach (var old in outstanding) old.Invalidate(now);

        mailer.Enqueue(user, currentUser.IpAddress, now);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class ResetPasswordCommandHandler(
    IdentityDbContext db,
    IPasswordHasher hasher,
    ICurrentUser currentUser,
    TimeProvider clock,
    ILogger<ResetPasswordCommandHandler> logger)
    : IRequestHandler<ResetPasswordCommand, Result>
{
    public const string InvalidCode = "auth.resetInvalid";
    public const string ExpiredCode = "auth.resetExpired";
    public const string AuditAction = "auth.password_reset";

    public async Task<Result> Handle(ResetPasswordCommand request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = TokenHasher.Hash(request.Token.Trim());
        var token = await db.PasswordResetTokens.AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (token is null || token.UsedAt is not null)
            return Result.Failure(Invalid());
        if (token.IsExpired(now))
            return Result.Failure(new Error(ExpiredCode,
                IdentityMessages.Get("identity.reset.expired"), ErrorType.Validation));

        // 原子消费:只有 UsedAt 仍为空的那一次更新能成功,并发的第二次请求拿到 0 行。
        var consumed = await db.PasswordResetTokens
            .Where(t => t.Id == token.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
        if (consumed == 0) return Result.Failure(Invalid());

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == token.UserId, ct);
        if (user is null || !user.IsActive || user.Status != AccountStatus.Active)
            return Result.Failure(Invalid());

        user.CompletePasswordReset(hasher.Hash(request.NewPassword), now);

        // 撤销全部刷新令牌:所有设备都须重新登录(与改密一致)。
        var tokens = await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in tokens) t.Revoke("Password reset");

        db.AuditLogs.Add(new AuditLog(user.Id, AuditAction, "AppUser", user.Id.ToString(),
            null, currentUser.IpAddress, null, true));
        await db.SaveChangesAsync(ct);

        logger.LogInformation("用户 {UserId} 通过重置链接改密,已撤销 {Count} 个令牌", user.Id, tokens.Count);
        return Result.Success();
    }

    private static Error Invalid() => new(InvalidCode,
        IdentityMessages.Get("identity.reset.invalid"), ErrorType.Validation);
}
