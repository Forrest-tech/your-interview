using YourInterview.Services.Identity.Localization;
using System.Globalization;
using System.Text.Json;
using FluentValidation;
using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Email;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Admin;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Identity.Application.Account;

// ============================ 配置 ============================

/// <summary>账号删除参数(配置节 AccountDeletion)。</summary>
public sealed class AccountDeletionOptions
{
    public const string SectionName = "AccountDeletion";

    /// <summary>宽限期天数(默认 30)。</summary>
    public int GracePeriodDays { get; set; } = 30;

    /// <summary>到期扫描间隔(分钟)。</summary>
    public int SweepIntervalMinutes { get; set; } = 60;

    /// <summary>未确认的服务多久后重新收到清理事件(小时)。</summary>
    public int RetryAfterHours { get; set; } = 24;

    /// <summary>每个服务最多收到的广播次数(首次 + 重试 7 次 = 8)。</summary>
    public int MaxBroadcasts { get; set; } = 8;
}

// ============================ 邮件 ============================

/// <summary>账号删除相关邮件入队(与 VerificationMailer 同款:同一事务入出站表)。</summary>
public sealed class AccountDeletionMailer(
    IdentityDbContext db,
    Microsoft.Extensions.Options.IOptions<AppPublicOptions> app)
{
    /// <summary>宽限期开始:告知 30 天内可恢复。</summary>
    public void EnqueueScheduled(AppUser user, DateTimeOffset scheduledFor, DateTimeOffset now)
    {
        var baseUrl = app.Value.PublicBaseUrl.TrimEnd('/');
        var model = new Dictionary<string, string>
        {
            ["DisplayName"] = user.DisplayName,
            ["ScheduledFor"] = scheduledFor.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["LoginUrl"] = $"{baseUrl}/login"
        };
        db.EmailOutbox.Add(new EmailOutboxMessage(
            user.Email, "account-deletion-scheduled", user.PreferredLanguage ?? "en",
            JsonSerializer.Serialize(model), now,
            idempotencyKey: $"account-deletion-scheduled:{user.Id:N}:{now.UtcTicks}"));
    }

    /// <summary>硬清理完成:发给捕获到的邮箱(用户行删除前调用)。</summary>
    public void EnqueueDeleted(string email, string displayName, string? culture, Guid userId, DateTimeOffset now)
    {
        var model = new Dictionary<string, string> { ["DisplayName"] = displayName };
        db.EmailOutbox.Add(new EmailOutboxMessage(
            email, EmailOutboxMessage.AccountDeletedTemplate, culture ?? "en",
            JsonSerializer.Serialize(model), now,
            idempotencyKey: $"account-deleted:{userId:N}"));
    }
}

// ============================ 共享的"排定删除"动作 ============================

/// <summary>
/// 自助删除与管理员删除共用的唯一路径(S08):进入宽限期、撤销全部刷新令牌、写审计、发邮件。
/// 调用方负责守卫(密码/邮箱确认、最后管理员保护、版本号)与 SaveChanges。
/// </summary>
public static class AccountDeletionFlow
{
    public const string SelfAction = "auth.account.deletion_requested";
    public const string AdminAction = "admin.user.deletion_scheduled";

    public static DateTimeOffset Schedule(
        IdentityDbContext db, AppUser user, DateTimeOffset now, AccountDeletionOptions options,
        AccountDeletionMailer mailer, ICurrentUser actor, bool adminInitiated)
    {
        var scheduledFor = now.AddDays(options.GracePeriodDays);
        user.RequestDeletion(now, scheduledFor);

        // 刷新令牌即刻撤销:已签发的会话在 access token 过期(≤30 分钟)后失效。
        var tokens = db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null).ToList();
        foreach (var t in tokens) t.Revoke(adminInitiated ? "管理员排定删除" : "账号删除申请");

        if (adminInitiated)
            AdminAudit.Write(db, actor, AdminAction, "AppUser", user.Id.ToString(),
                $"target: {user.Email}; scheduledFor: {scheduledFor:O}");
        else
            db.AuditLogs.Add(new AuditLog(user.Id, SelfAction, "AppUser", user.Id.ToString(),
                $"scheduledFor: {scheduledFor:O}", actor.IpAddress, actor.UserAgent, true));

        mailer.EnqueueScheduled(user, scheduledFor, now);
        return scheduledFor;
    }
}

// ============================ 自助删除 ============================

/// <summary>
/// 自助申请删除。有密码的账号(<see cref="AppUser.HasPassword"/>)必须重新输入密码;
/// 没有密码的账号(Google 等)输入邮箱确认。
/// </summary>
public sealed record RequestAccountDeletionCommand(Guid UserId, string? Password, string? ConfirmEmail)
    : IRequest<Result<DateTimeOffset>>;

public sealed class RequestAccountDeletionCommandValidator : AbstractValidator<RequestAccountDeletionCommand>
{
    public RequestAccountDeletionCommandValidator()
    {
        RuleFor(x => x.Password).MaximumLength(256);
        RuleFor(x => x.ConfirmEmail).MaximumLength(320);
    }
}

public sealed class RequestAccountDeletionCommandHandler(
    IdentityDbContext db,
    IPasswordHasher hasher,
    AccountDeletionMailer mailer,
    IOptions<AccountDeletionOptions> options,
    ICurrentUser currentUser,
    TimeProvider clock)
    : IRequestHandler<RequestAccountDeletionCommand, Result<DateTimeOffset>>
{
    public const string ConfirmationRequiredCode = "account.deleteConfirmationRequired";

    public async Task<Result<DateTimeOffset>> Handle(RequestAccountDeletionCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure<DateTimeOffset>(IdentityMessages.UserNotFound());

        if (user.Status == AccountStatus.PendingDeletion)
            return Result.Failure<DateTimeOffset>(Error.Conflict("Account.AlreadyScheduled", IdentityMessages.Get("identity.account.alreadyScheduled")));
        if (user.Status == AccountStatus.Purging)
            return Result.Failure<DateTimeOffset>(Error.Conflict("Account.Purging", IdentityMessages.Get("identity.account.purging")));

        if (user.HasPassword)
        {
            if (string.IsNullOrEmpty(request.Password))
                return Result.Failure<DateTimeOffset>(Error.Validation(ConfirmationRequiredCode,
                    IdentityMessages.Get("identity.account.passwordRequired")));
            if (!hasher.Verify(request.Password, user.PasswordHash))
                return Result.Failure<DateTimeOffset>(Error.Validation("Auth.WrongPassword", IdentityMessages.Get("identity.auth.passwordIncorrect")));
        }
        else if (string.IsNullOrWhiteSpace(request.ConfirmEmail)
                 || AppUser.Normalize(request.ConfirmEmail) != user.Email)
        {
            return Result.Failure<DateTimeOffset>(Error.Validation(ConfirmationRequiredCode,
                IdentityMessages.Get("identity.account.confirmationRequired")));
        }

        // 最后一个启用的管理员不能删除自己(否则系统没人能进后台)
        if (await AdminGuard.ActiveAdminCountAsync(db, ct) <= 1
            && await IsActiveAdminAsync(user.Id, ct))
            return Result.Failure<DateTimeOffset>(Error.Conflict("Admin.LastAdmin", IdentityMessages.Get("identity.admin.lastAdmin")));

        var now = clock.GetUtcNow();
        var scheduledFor = AccountDeletionFlow.Schedule(db, user, now, options.Value, mailer, currentUser, adminInitiated: false);
        await db.SaveChangesAsync(ct);
        return Result.Success(scheduledFor);
    }

    private async Task<bool> IsActiveAdminAsync(Guid userId, CancellationToken ct)
    {
        var adminRoleId = await AdminGuard.AdminRoleIdAsync(db, ct);
        return adminRoleId is not null
               && await db.UserRoles.AnyAsync(ur => ur.UserId == userId && ur.RoleId == adminRoleId.Value, ct);
    }
}

// ============================ 恢复 ============================

/// <summary>宽限期内恢复账号:邮箱 + 密码验证后撤销删除并签发会话。</summary>
public sealed record RestoreAccountCommand(string Email, string Password, string? TurnstileToken = null)
    : IRequest<Result<AuthResult>>;

public sealed class RestoreAccountCommandValidator : AbstractValidator<RestoreAccountCommand>
{
    public RestoreAccountCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(320);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(256);
    }
}

public sealed class RestoreAccountCommandHandler(
    IdentityDbContext db,
    IPasswordHasher hasher,
    AuthResponseBuilder authBuilder,
    ICurrentUser currentUser,
    TimeProvider clock,
    ITurnstileVerifier turnstile)
    : IRequestHandler<RestoreAccountCommand, Result<AuthResult>>
{
    public const string NotPendingCode = "auth.notPendingDeletion";
    public const string ExpiredCode = "auth.deletionExpired";

    public async Task<Result<AuthResult>> Handle(RestoreAccountCommand request, CancellationToken ct)
    {
        // 与登录同口径:人机验证先行;不存在 / 密码错误回统一的 401;错密码计数、锁定、记审计。
        if (!await turnstile.VerifyAsync(request.TurnstileToken, currentUser.IpAddress, ct))
            return Result.Failure<AuthResult>(AuthErrors.BotCheckFailed());

        var email = AppUser.Normalize(request.Email);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        if (user is not null && user.IsLockedOut())
        {
            LoginAudit.WriteFailed(db, currentUser, user.Id, "locked");
            await db.SaveChangesAsync(ct);
            return Result.Failure<AuthResult>(Error.Forbidden(IdentityMessages.Get("identity.auth.lockedOut")));
        }

        if (user is null || !hasher.Verify(request.Password, user.PasswordHash))
        {
            user?.RecordFailedLogin();
            LoginAudit.WriteFailed(db, currentUser, user?.Id, user is null ? "unknown_account" : "wrong_password");
            await db.SaveChangesAsync(ct);
            return Result.Failure<AuthResult>(Error.Unauthorized(IdentityMessages.Get("identity.auth.invalidCredentials")));
        }

        if (user.Status != AccountStatus.PendingDeletion)
            return Result.Failure<AuthResult>(new Error(NotPendingCode, IdentityMessages.Get("identity.account.notInGracePeriod"), ErrorType.Conflict));

        var now = clock.GetUtcNow();
        if (user.DeletionScheduledFor is not null && user.DeletionScheduledFor <= now)
            return Result.Failure<AuthResult>(new Error(ExpiredCode, IdentityMessages.Get("identity.account.gracePeriodEnded"), ErrorType.Conflict));

        user.CancelDeletion();
        db.AuditLogs.Add(new AuditLog(user.Id, "auth.account.deletion_restored", "AppUser", user.Id.ToString(),
            null, currentUser.IpAddress, currentUser.UserAgent, true));
        await db.SaveChangesAsync(ct);

        var result = await authBuilder.BuildAsync(user, null, currentUser.IpAddress, ct);
        return Result.Success(result);
    }
}

// ============================ 管理员:撤销删除 / 手动重试清理 ============================

public sealed record AdminCancelAccountDeletionCommand(Guid UserId) : IRequest<Result>;

public sealed class AdminCancelAccountDeletionCommandHandler(
    IdentityDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<AdminCancelAccountDeletionCommand, Result>
{
    public async Task<Result> Handle(AdminCancelAccountDeletionCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure(IdentityMessages.UserNotFound());
        if (user.Status != AccountStatus.PendingDeletion)
            return Result.Failure(Error.Conflict("Account.NotPendingDeletion", IdentityMessages.Get("identity.account.cancelOnlyPending")));

        user.CancelDeletion();
        AdminAudit.Write(db, currentUser, "admin.user.deletion_cancelled", "AppUser", user.Id.ToString(),
            $"target: {user.Email}");
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed record AdminRetryAccountPurgeCommand(Guid UserId) : IRequest<Result>;

public sealed class AdminRetryAccountPurgeCommandHandler(
    IdentityDbContext db,
    ICurrentUser currentUser,
    IUserPurgePublisher publisher,
    AccountPurgeFinalizer finalizer,
    TimeProvider clock)
    : IRequestHandler<AdminRetryAccountPurgeCommand, Result>
{
    public async Task<Result> Handle(AdminRetryAccountPurgeCommand request, CancellationToken ct)
    {
        var user = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure(IdentityMessages.UserNotFound());
        if (user.Status != AccountStatus.Purging)
            return Result.Failure(Error.Conflict("Account.NotPurging", IdentityMessages.Get("identity.account.retryOnlyPurging")));

        var rows = await db.UserPurgeStatuses.Where(r => r.UserId == user.Id && r.ConfirmedAt == null).ToListAsync(ct);
        foreach (var r in rows) r.ResetAttempts();
        AdminAudit.Write(db, currentUser, "admin.user.purge_retried", "AppUser", user.Id.ToString(),
            $"target: {user.Email}; services: {rows.Count}");
        await db.SaveChangesAsync(ct);

        var now = clock.GetUtcNow();
        if (rows.Count == 0)
        {
            await finalizer.TryFinalizeAsync(user.Id, now, ct);
        }
        else
        {
            await publisher.BroadcastAsync(user.Id, now, ct);
            foreach (var r in rows) r.RecordBroadcast(now);
            await db.SaveChangesAsync(ct);
        }
        return Result.Success();
    }
}

// ============================ 到期清理:扫描 + 广播 + 重试 ============================

/// <summary>广播 <see cref="UserDataPurgeRequested"/> 的抽象(便于测试替换为记录器)。</summary>
public interface IUserPurgePublisher
{
    Task BroadcastAsync(Guid userId, DateTimeOffset requestedAt, CancellationToken ct);
}

public sealed class MassTransitUserPurgePublisher(IPublishEndpoint publish) : IUserPurgePublisher
{
    public Task BroadcastAsync(Guid userId, DateTimeOffset requestedAt, CancellationToken ct)
        => publish.Publish(new UserDataPurgeRequested(userId, requestedAt), ct);
}

/// <summary>
/// 每小时一轮(BackgroundService 调用 <see cref="RunOnceAsync"/>):
/// 1) 宽限期到期的账号转入 Purging 并为 7 个服务播种进度行;
/// 2) 对仍有未确认服务的 Purging 账号广播清理事件(首次,或距上次广播已超 RetryAfterHours 且未达上限);
/// 3) 全部确认的账号由 <see cref="AccountPurgeFinalizer"/> 硬删。
/// </summary>
public sealed class AccountPurgeSweeper(
    IdentityDbContext db,
    IUserPurgePublisher publisher,
    AccountPurgeFinalizer finalizer,
    IOptions<AccountDeletionOptions> options,
    TimeProvider clock,
    ILogger<AccountPurgeSweeper> logger)
{
    public async Task<AccountPurgeSweepResult> RunOnceAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var opts = options.Value;

        // 1) 到期转入清理中(跨副本/并发安全,见 ClaimAndSeedDueAsync)
        var scheduled = await ClaimAndSeedDueAsync(now, ct);

        // 2) 广播 / 重试
        var cutoff = now.AddHours(-opts.RetryAfterHours);
        var purgingIds = await db.Users.IgnoreQueryFilters().Where(u => u.Status == AccountStatus.Purging).Select(u => u.Id).ToListAsync(ct);
        var broadcast = 0;
        var finalized = 0;
        foreach (var userId in purgingIds)
        {
            ct.ThrowIfCancellationRequested();
            var anyUnconfirmed = await db.UserPurgeStatuses.AsNoTracking()
                .AnyAsync(r => r.UserId == userId && r.ConfirmedAt == null, ct);
            if (!anyUnconfirmed)
            {
                if (await finalizer.TryFinalizeAsync(userId, now, ct)) finalized++;
                continue;
            }

            if (await TryBroadcastAsync(userId, now, cutoff, opts.MaxBroadcasts, ct)) broadcast++;
        }

        return new AccountPurgeSweepResult(scheduled, broadcast, finalized);
    }

    /// <summary>
    /// 认领到期账号并播种进度行。一个事务内 SELECT ... FOR UPDATE SKIP LOCKED 锁住到期的 PendingDeletion 用户
    /// (与 S20 QuestionReviewJobs.ClaimDueAsync 同口径):并发的另一轮扫描(多副本,或同库的其它宿主)
    /// 要么跳过被锁的行,要么在本事务提交后看到已是 Purging 而不再选中,因此同一用户只会被一个扫描者转入清理中。
    /// 播种用 INSERT ... ON CONFLICT DO NOTHING,与既有残留行(如管理员重试)共存也不会撞主键。
    /// 返回本轮实际认领的用户数。
    /// </summary>
    private async Task<int> ClaimAndSeedDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var ids = await db.Database.SqlQuery<Guid>($"""
                SELECT "Id" FROM identity.users
                WHERE "Status" = 'PendingDeletion'
                  AND NOT "IsDeleted"
                  AND "DeletionScheduledFor" <= {now}
                ORDER BY "Id"
                FOR UPDATE SKIP LOCKED
                """).ToListAsync(ct);

            if (ids.Count == 0)
            {
                await tx.CommitAsync(ct);
                return 0;
            }

            var users = await db.Users.Where(u => ids.Contains(u.Id)).ToListAsync(ct);
            foreach (var user in users) user.MarkPurging();
            await db.SaveChangesAsync(ct);

            foreach (var user in users)
                foreach (var svc in YourInterview.SharedContracts.Events.PurgeServices.All)
                    await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO identity.user_purge_status ("UserId", "Service", "RequestedAt", "Attempts")
                        VALUES ({user.Id}, {svc}, {now}, 0)
                        ON CONFLICT ("UserId", "Service") DO NOTHING
                        """, ct);

            await tx.CommitAsync(ct);
            return users.Count;
        });
    }

    /// <summary>
    /// 对一个 Purging 用户尝试广播。事务内以 FOR UPDATE SKIP LOCKED 锁住"到期可广播"的未确认进度行:
    /// 另一个并发扫描者已持锁(或已提交了 LastRequestedAt/Attempts)时这里取不到行,直接跳过,
    /// 因此同一用户同一时刻只会被广播一次。发布与记录在同一把锁内完成,失败语义与原先一致(记录错误、下轮重试)。
    /// </summary>
    private async Task<bool> TryBroadcastAsync(Guid userId, DateTimeOffset now, DateTimeOffset cutoff,
        int maxBroadcasts, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var rows = await db.UserPurgeStatuses.FromSql($"""
                SELECT * FROM identity.user_purge_status
                WHERE "UserId" = {userId}
                  AND "ConfirmedAt" IS NULL
                  AND "Attempts" < {maxBroadcasts}
                  AND ("LastRequestedAt" IS NULL OR "LastRequestedAt" <= {cutoff})
                FOR UPDATE SKIP LOCKED
                """).ToListAsync(ct);

            if (rows.Count == 0)
            {
                await tx.CommitAsync(ct);
                return false;
            }

            try
            {
                await publisher.BroadcastAsync(userId, now, ct);
                foreach (var r in rows) r.RecordBroadcast(now);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                foreach (var r in rows) r.RecordError($"广播失败: {ex.GetType().Name}");
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                logger.LogWarning(ex, "账号清理广播失败 user={UserId}", userId);
                return false;
            }
        });
    }
}

public sealed record AccountPurgeSweepResult(int ScheduledForPurge, int Broadcasts, int Finalized);

/// <summary>
/// 硬删用户行(收齐全部服务确认后)。同一事务内:
///  - 审计日志中的邮箱改写为 deleted-user-{id:N}(UserId 作为 GUID 保留);
///  - 写入"账号已删除"邮件到出站表(发往删除前捕获的地址);
///  - 删除用户行(角色随 FK 级联),并删除刷新令牌与邮箱验证令牌。
/// 幂等:用户已不存在或仍有未确认服务时返回 false。
/// </summary>
public sealed class AccountPurgeFinalizer(
    IdentityDbContext db,
    AccountDeletionMailer deletionMailer,
    ILogger<AccountPurgeFinalizer> logger)
{
    public async Task<bool> TryFinalizeAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        // 启用了 EnableRetryOnFailure:用户事务必须包在 execution strategy 里,否则运行时抛异常(扫描每轮失败)。
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var user = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user is null) return false;
            if (user.Status != AccountStatus.Purging) return false;

            var statuses = await db.UserPurgeStatuses.Where(r => r.UserId == userId).ToListAsync(ct);
            var allConfirmed = statuses.Count == YourInterview.SharedContracts.Events.PurgeServices.All.Count
                               && statuses.All(s => s.IsConfirmed);
            if (!allConfirmed) return false;

            await using var tx = await db.Database.BeginTransactionAsync(ct);

        var email = user.Email;
        var anonymised = $"deleted-user-{userId:N}";
        // 审计:邮箱从 Detail 中抹去;UserId / ResourceId 保留为 GUID(无个人信息)
        await db.AuditLogs.Where(a => a.Detail != null && a.Detail.Contains(email))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Detail, a => a.Detail!.Replace(email, anonymised)), ct);

        // 清掉该账号的重置令牌与历史邮件行(收件人、姓名都是个人信息);最后那封"已删除"通知在此之后入队。
        await db.PasswordResetTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await db.EmailOutbox.Where(m => m.To == email).ExecuteDeleteAsync(ct);

        deletionMailer.EnqueueDeleted(email, user.DisplayName, user.PreferredLanguage, userId, now);
        await db.SaveChangesAsync(ct);

        await db.RefreshTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await db.EmailVerificationTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await db.UserRoles.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).ExecuteDeleteAsync(ct);

        await tx.CommitAsync(ct);
        logger.LogInformation("账号已彻底删除 user={UserId}", userId);
        return true;
        });
    }
}

// ============================ 消费各服务的确认 ============================

public sealed class UserDataPurgedConsumer(
    AccountPurgeFinalizer finalizer,
    IdentityDbContext db,
    ILogger<UserDataPurgedConsumer> logger)
    : IConsumer<UserDataPurged>
{
    public Task Consume(ConsumeContext<UserDataPurged> context)
        => HandleAsync(context.Message, context.CancellationToken);

    /// <summary>核心处理(与 MassTransit 上下文解耦,便于测试)。重复确认幂等。</summary>
    public async Task HandleAsync(UserDataPurged message, CancellationToken ct)
    {
        var row = await db.UserPurgeStatuses.FirstOrDefaultAsync(
            r => r.UserId == message.UserId && r.Service == message.Service, ct);
        if (row is null)
        {
            logger.LogWarning("收到未播种服务的清理确认 user={UserId} service={Service},忽略",
                message.UserId, message.Service);
            return;
        }

        row.Confirm(DateTimeOffset.UtcNow, message.RowsDeleted, message.FilesDeleted);
        await db.SaveChangesAsync(ct);
        await finalizer.TryFinalizeAsync(message.UserId, DateTimeOffset.UtcNow, ct);
    }
}
