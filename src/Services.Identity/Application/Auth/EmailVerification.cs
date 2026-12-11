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

/// <summary>邮箱验证参数(配置节 EmailVerification)。</summary>
public sealed class EmailVerificationOptions
{
    public const string SectionName = "EmailVerification";

    /// <summary>验证链接有效期(小时)。</summary>
    public int TokenLifetimeHours { get; set; } = 24;

    /// <summary>
    /// 每小时内允许发出的验证邮件总数(含注册时那封)。默认 4 = 注册 1 封 + 最多 3 次重发。
    /// 第 4 次重发起即不再入队(仍返回 202,不泄露邮箱是否存在)。
    /// </summary>
    public int MaxVerificationEmailsPerHour { get; set; } = 4;

    /// <summary>
    /// 迁移回填开关(一次性、默认关闭):设为 ISO-8601 时间后,启动时把「创建于该时间之前」且仍未验证
    /// 的既有账号标记为已验证。留空 = 不回填。写在配置里而非代码里,真实库只在 Forrest 同意后设置。
    /// </summary>
    public DateTimeOffset? BackfillExistingUsersBefore { get; set; }
}

/// <summary>应用公开地址(配置节 App),用于拼验证链接。</summary>
public sealed class AppPublicOptions
{
    public const string SectionName = "App";

    public string PublicBaseUrl { get; set; } = "http://localhost:4200";
}

/// <summary>
/// 生成验证令牌并入出站表。不 SaveChanges —— 由调用方与用户/作废操作同一事务提交。
/// 令牌原值只进链接;库里只留 SHA-256 哈希与出站表里的链接(出站表行发出后保留,
/// 令牌 24 小时过期且一次性)。
/// </summary>
public sealed class VerificationMailer(
    IdentityDbContext db,
    IOptions<AppPublicOptions> app,
    IOptions<EmailVerificationOptions> options)
{
    public void Enqueue(AppUser user, DateTimeOffset now)
    {
        var raw = TokenHasher.CreateRaw(32);
        var token = new EmailVerificationToken(
            user.Id, TokenHasher.Hash(raw), now.AddHours(options.Value.TokenLifetimeHours), now);
        db.EmailVerificationTokens.Add(token);

        var baseUrl = app.Value.PublicBaseUrl.TrimEnd('/');
        var model = new Dictionary<string, string>
        {
            ["DisplayName"] = user.DisplayName,
            ["VerifyUrl"] = $"{baseUrl}/verify-email?token={Uri.EscapeDataString(raw)}"
        };
        db.EmailOutbox.Add(new EmailOutboxMessage(
            user.Email, "verify-email", user.PreferredLanguage ?? "en",
            JsonSerializer.Serialize(model), now, idempotencyKey: "verify-email:" + token.Id));
    }
}

/// <summary>注册成功但尚未验证的回执(对应 202 verificationRequired,不含任何令牌)。</summary>
public sealed record RegistrationAccepted(string Email);

public sealed record VerifyEmailCommand(string Token) : IRequest<Result<AuthResult>>;

public sealed record ResendVerificationCommand(string Email) : IRequest<Result>;

public sealed class VerifyEmailCommandValidator : AbstractValidator<VerifyEmailCommand>
{
    public VerifyEmailCommandValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(256);
    }
}

public sealed class ResendVerificationCommandValidator : AbstractValidator<ResendVerificationCommand>
{
    public ResendVerificationCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(320);
    }
}

public sealed class VerifyEmailCommandHandler(
    IdentityDbContext db,
    AuthResponseBuilder authBuilder,
    ICurrentUser currentUser,
    TimeProvider clock)
    : IRequestHandler<VerifyEmailCommand, Result<AuthResult>>
{
    public const string InvalidCode = "auth.verificationInvalid";
    public const string ExpiredCode = "auth.verificationExpired";

    public async Task<Result<AuthResult>> Handle(VerifyEmailCommand request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = TokenHasher.Hash(request.Token.Trim());
        var token = await db.EmailVerificationTokens.AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (token is null || token.UsedAt is not null)
            return Result.Failure<AuthResult>(new Error(InvalidCode, IdentityMessages.Get("identity.verification.invalid"), ErrorType.Validation));
        if (token.IsExpired(now))
            return Result.Failure<AuthResult>(new Error(ExpiredCode, IdentityMessages.Get("identity.verification.expired"), ErrorType.Validation));

        // 原子消费:只有 UsedAt 仍为空的那一次更新能成功,并发的第二次请求拿到 0 行。
        var consumed = await db.EmailVerificationTokens
            .Where(t => t.Id == token.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
        if (consumed == 0)
            return Result.Failure<AuthResult>(new Error(InvalidCode, IdentityMessages.Get("identity.verification.invalid"), ErrorType.Validation));

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == token.UserId, ct);
        if (user is null || !user.IsActive)
            return Result.Failure<AuthResult>(new Error(InvalidCode, IdentityMessages.Get("identity.verification.accountUnavailable"), ErrorType.Validation));

        user.MarkEmailVerified(now);
        db.AuditLogs.Add(new AuditLog(user.Id, "auth.email.verified", "AppUser", user.Id.ToString(),
            null, currentUser.IpAddress, null, true));
        await db.SaveChangesAsync(ct);

        var result = await authBuilder.BuildAsync(user, null, currentUser.IpAddress, ct);
        return Result.Success(result);
    }
}

public sealed class ResendVerificationCommandHandler(
    IdentityDbContext db,
    VerificationMailer mailer,
    IOptions<EmailVerificationOptions> options,
    TimeProvider clock,
    ILogger<ResendVerificationCommandHandler> logger)
    : IRequestHandler<ResendVerificationCommand, Result>
{
    /// <summary>
    /// 对外永远成功(调用方返回 202):不存在 / 已验证 / 已停用 / 超限 都静默处理,
    /// 不泄露邮箱是否注册。只有真正入队时才写出站表。
    /// </summary>
    public async Task<Result> Handle(ResendVerificationCommand request, CancellationToken ct)
    {
        var email = AppUser.Normalize(request.Email);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (user is null || user.IsEmailVerified || !user.IsActive) return Result.Success();

        var now = clock.GetUtcNow();
        var windowStart = now.AddHours(-1);
        var sentInWindow = await db.EmailVerificationTokens
            .CountAsync(t => t.UserId == user.Id && t.CreatedAt > windowStart, ct);
        if (sentInWindow >= options.Value.MaxVerificationEmailsPerHour)
        {
            logger.LogInformation("验证邮件重发被限流 user={UserId} 近 1 小时已发 {Count} 封", user.Id, sentInWindow);
            return Result.Success();
        }

        var outstanding = await db.EmailVerificationTokens
            .Where(t => t.UserId == user.Id && t.UsedAt == null)
            .ToListAsync(ct);
        foreach (var old in outstanding) old.Invalidate(now);

        mailer.Enqueue(user, now);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}
