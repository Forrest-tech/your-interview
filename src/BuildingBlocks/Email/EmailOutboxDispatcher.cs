using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace YourInterview.BuildingBlocks.Email;

/// <summary>
/// 出站表投递的单批逻辑(可直接测试):取到期的 ≤BatchSize 条 → 渲染 → IEmailSender 发送 → 记录结果。
/// 失败不抛出:每条独立记账(退避或 Dead),一条坏数据不拖累整批。
/// 日志只记 id、模板、错误类型摘要 —— 不记收件人正文与令牌。
/// </summary>
public static class EmailOutboxProcessor
{
    public const int MaxAttempts = 6;
    public static readonly TimeSpan BaseBackoff = TimeSpan.FromSeconds(30);
    public const int BatchSize = 20;

    public static async Task<int> ProcessBatchAsync(
        DbContext db, DbSet<EmailOutboxMessage> outbox, IEmailSender sender,
        IEmailTemplateRenderer renderer, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        var due = await outbox
            .Where(m => (m.Status == EmailOutboxStatus.Pending || m.Status == EmailOutboxStatus.Failed)
                        && (m.NextAttemptAt == null || m.NextAttemptAt <= now))
            .OrderBy(m => m.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        foreach (var message in due)
        {
            try
            {
                var values = JsonSerializer.Deserialize<Dictionary<string, string>>(message.ModelJson)
                             ?? new Dictionary<string, string>();
                var rendered = renderer.Render(message.Template, message.Culture, values);
                var providerId = await sender.SendAsync(
                    new EmailMessage(message.To, rendered.Subject, rendered.Html, rendered.Text), ct);
                message.MarkSent(providerId, now);
                logger.LogInformation("邮件已投递 outbox={OutboxId} template={Template} attempt={Attempt}",
                    message.Id, message.Template, message.Attempts);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                message.RecordFailure(ex.GetType().Name + ": " + ex.Message, now, MaxAttempts, BaseBackoff);
                logger.LogWarning("邮件投递失败 outbox={OutboxId} template={Template} attempt={Attempt} status={Status}",
                    message.Id, message.Template, message.Attempts, message.Status);
            }
        }

        if (due.Count > 0) await db.SaveChangesAsync(ct);
        return due.Count;
    }
}

/// <summary>
/// 出站表派发器(BackgroundService):与 AnalysisJobDispatcher 同款——长驻、轮询、单轮失败不退出。
/// 轮询 10 秒;指数退避与最大次数见 EmailOutboxProcessor。
/// </summary>
public sealed class EmailOutboxDispatcher<TContext>(
    IServiceScopeFactory scopeFactory,
    Func<TContext, DbSet<EmailOutboxMessage>> outboxSelector,
    ILogger<EmailOutboxDispatcher<TContext>> logger) : BackgroundService
    where TContext : DbContext
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("邮件出站派发器已启动(轮询 {Interval}s)", PollInterval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TContext>();
                await EmailOutboxProcessor.ProcessBatchAsync(
                    db, outboxSelector(db),
                    scope.ServiceProvider.GetRequiredService<IEmailSender>(),
                    scope.ServiceProvider.GetRequiredService<IEmailTemplateRenderer>(),
                    DateTimeOffset.UtcNow,
                    logger, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "邮件派发循环异常,下一轮重试");
            }

            try { await Task.Delay(PollInterval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
