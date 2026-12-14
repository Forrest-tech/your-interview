using MassTransit;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Interviews.Application;

/// <summary>发布 RoundReminderDue 的抽象(便于单测用假发布器计数)。</summary>
public interface IRoundReminderPublisher
{
    Task PublishAsync(RoundReminderDue message, CancellationToken ct);
}

/// <summary>生产实现:经 MassTransit 发布到消息总线(Messaging:Enabled=false 时为空实现)。</summary>
public sealed class MassTransitRoundReminderPublisher(IPublishEndpoint publish) : IRoundReminderPublisher
{
    public Task PublishAsync(RoundReminderDue message, CancellationToken ct)
        => publish.Publish(message, ct);
}

/// <summary>
/// 提醒到期派发的单批逻辑(可直接测试):
///  1. 对账近两分钟内有改动的用户(SyncUserAsync),补平旁路变更;
///  2. 取 Pending 且 RemindAt ≤ now 且 EmailDispatchedAt 为空的提醒,每条发布一次 RoundReminderDue;
///  3. 发布成功后记 EmailDispatchedAt。发布失败的那条保持未记录,下一轮重试。
/// 去重:发布成功但落库失败时会在下一轮重发同一事件;消费端以 ReminderId 作幂等键,邮件只入队一次。
/// 已取消/已确认的提醒不会被发布(查询只取 Pending)。
/// </summary>
public static class ReminderDueBatch
{
    public const int BatchSize = 100;
    public static readonly TimeSpan ChangeWindow = TimeSpan.FromMinutes(2);

    /// <summary>"1 天前"邮件至少要在开场前这么久发出,否则文案"1 天后"已不成立,由"1 小时前"那封覆盖。</summary>
    public static readonly TimeSpan DayBeforeMinimumNotice = TimeSpan.FromHours(12);

    /// <summary>
    /// 提前量已不成立的提醒不发邮件:面试已开场(含补录历史轮次),或临近开场才排期时的"1 天前"。
    /// </summary>
    public static bool IsTooLateToEmail(RoundReminderKind kind, DateTimeOffset startsAt, DateTimeOffset now)
        => now >= startsAt
           || (kind == RoundReminderKind.DayBefore && startsAt - now < DayBeforeMinimumNotice);

    public static async Task<int> DispatchOnceAsync(
        InterviewsDbContext db, IRoundReminderPublisher publisher, DateTimeOffset now,
        ILogger logger, CancellationToken ct)
    {
        var since = now - ChangeWindow;
        var changedUsers = await db.Entries.IgnoreQueryFilters()
            .Where(x => !x.IsDeleted && x.UpdatedAt != null && x.UpdatedAt >= since)
            .Select(x => x.UserId).Distinct().Take(BatchSize)
            .ToListAsync(ct);
        foreach (var userId in changedUsers)
            await ReminderSync.SyncUserAsync(db, userId, ct);
        if (changedUsers.Count > 0) await db.SaveChangesAsync(ct);

        var due = await db.RoundReminders.IgnoreQueryFilters()
            .Where(x => x.Status == RoundReminderStatus.Pending
                        && x.RemindAt <= now
                        && x.EmailDispatchedAt == null)
            .OrderBy(x => x.RemindAt)
            .Take(BatchSize)
            .ToListAsync(ct);
        if (due.Count == 0) return 0;

        var entryIds = due.Select(x => x.EntryId).Distinct().ToList();
        var entries = await db.Entries.IgnoreQueryFilters()
            .Include(x => x.Rounds)
            .Where(x => entryIds.Contains(x.Id) && !x.IsDeleted)
            .ToListAsync(ct);
        var entryById = entries.ToDictionary(x => x.Id);
        var roundById = entries.SelectMany(e => e.Rounds).ToDictionary(r => r.Id);

        var published = 0;
        foreach (var row in due)
        {
            // 条目/轮次已删而提醒尚未取消:跳过,下一轮对账会取消它。
            if (!entryById.TryGetValue(row.EntryId, out var entry)) continue;
            if (!roundById.TryGetValue(row.RoundId, out var round)) continue;

            // 事件带的是开场时刻(不是触发时刻):邮件要告诉用户"几点面试"。
            if (round.ScheduledDate is null) continue;
            var startsAt = ReminderSchedule.ComputeStart(round.ScheduledDate.Value, round.ScheduledTime, round.TimeZone);
            var message = new RoundReminderDue(
                row.Id, row.UserId, row.EntryId, row.RoundId, row.Kind.ToString(),
                startsAt, string.IsNullOrWhiteSpace(round.TimeZone) ? "UTC" : round.TimeZone,
                entry.CompanyName, entry.Role, round.Stage, round.MeetingLink);
            // 过期的那封直接记账跳过(不再重试);应用内提醒不受影响。
            if (IsTooLateToEmail(row.Kind, startsAt, now))
            {
                await MarkDispatchedAsync(db, row, now, ct);
                continue;
            }
            try
            {
                await publisher.PublishAsync(message, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning("轮次提醒发布失败 reminder={ReminderId} 类型={Error},下一轮重试",
                    row.Id, ex.GetType().Name);
                continue;
            }

            published += await MarkDispatchedAsync(db, row, now, ct);
        }

        return published;
    }

    // 条件化记账:只有发布期间提醒未被改期/取消/确认(触发时刻、状态、派发标记都未变)才记。
    // 用条件 UPDATE 而非整批 SaveChanges:与用户操作并发时不会让整批报并发冲突;
    // 被改期的那条保持未记录,会按新时刻在之后的轮次再发。
    private static Task<int> MarkDispatchedAsync(
        InterviewsDbContext db, RoundReminder row, DateTimeOffset now, CancellationToken ct)
        => db.RoundReminders.IgnoreQueryFilters()
            .Where(x => x.Id == row.Id
                        && x.RemindAt == row.RemindAt
                        && x.Status == RoundReminderStatus.Pending
                        && x.EmailDispatchedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.EmailDispatchedAt, now), ct);
}

/// <summary>轮次提醒派发器(BackgroundService):每分钟一轮,单轮失败不退出。</summary>
public sealed class ReminderDueDispatcher(
    IServiceScopeFactory scopeFactory,
    ILogger<ReminderDueDispatcher> logger) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("轮次提醒派发器已启动(轮询 {Interval}s)", PollInterval.TotalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<InterviewsDbContext>();
                var publisher = scope.ServiceProvider.GetRequiredService<IRoundReminderPublisher>();
                var n = await ReminderDueBatch.DispatchOnceAsync(
                    db, publisher, DateTimeOffset.UtcNow, logger, stoppingToken);
                if (n > 0) logger.LogInformation("轮次提醒已发布 {Count} 条", n);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "轮次提醒派发循环异常,下一轮重试");
            }

            try { await Task.Delay(PollInterval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
