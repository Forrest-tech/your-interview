using MassTransit;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Ai;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Interviews.Infrastructure.Services;

/// <summary>
/// 逐题自动复盘派发器(S20):按台账逐个执行到期的 question_review_jobs。
/// 与 AnalysisJobDispatcher 同一台账模式:每个任务独立作用域;失败退避重试,耗尽判 Dead,不静默丢弃。
/// 任务执行与发布见 <see cref="QuestionReviewJobs.RunAsync"/>。
/// </summary>
public sealed class QuestionReviewJobDispatcher(
    IServiceScopeFactory scopeFactory,
    ILogger<QuestionReviewJobDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    /// <summary>每轮最多处理几个任务:复盘一轮要多次 LLM 调用,串行且小批量,避免占满限流额度。</summary>
    private const int BatchSize = 3;

    /// <summary>
    /// 执行租约时长。处理过程中每次 LLM 调用前与发布前会续租(见 <see cref="QuestionReviewJobs.RenewLeaseAsync"/>),
    /// 因此活任务不会因为总耗时超过本时长而被回收。持有者崩溃后,续租停止,最多等这么久任务即可被其它副本重新认领。
    /// </summary>
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(10);

    /// <summary>本派发器实例的租约持有者标识(多副本下区分各自认领的行)。</summary>
    private readonly string _owner = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("逐题自动复盘派发器已启动(轮询 {Interval}s)", PollInterval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "逐题自动复盘循环异常,下一轮重试");
            }

            try { await Task.Delay(PollInterval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunBatchAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InterviewsDbContext>();
        var ai = scope.ServiceProvider.GetRequiredService<IAiGatewayClient>();
        var publish = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

        // 系统级任务:无当前用户,跨用户扫描(任务表不挂归属过滤器,见 DbContext 映射)
        // 跨副本安全:FOR UPDATE SKIP LOCKED + 执行租约认领,同一任务不会被两个副本同时拿到(见 ClaimDueAsync)
        var due = await QuestionReviewJobs.ClaimDueAsync(db, _owner, DateTimeOffset.UtcNow,
            LeaseDuration, BatchSize, ct);

        foreach (var job in due)
        {
            try
            {
                // 长任务续租:每次 LLM 调用前与发布前续租;续租被拒(租约已丢失)则停止且不发布
                var guard = new ReviewLeaseGuard(_owner, LeaseDuration);
                await QuestionReviewJobs.RunAsync(db, ai, job,
                    (evt, c) => publish.Publish(evt, c), DateTimeOffset.UtcNow, ct, guard);
                logger.LogInformation("复盘任务 {JobId}(轮次 {RoundId})处理完成,状态 {Status}",
                    job.Id, job.RoundId, job.Status);
            }
            catch (QuestionReviewLeaseLostException ex)
            {
                // 租约已被他人接管:这不是本次执行的失败,不记 Attempts,由新持有者负责
                logger.LogWarning("复盘任务 {JobId} 租约已丢失,停止本副本的处理(不发布)", ex.JobId);
                continue;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                job.MarkAttemptFailed(ex.Message, DateTimeOffset.UtcNow);
                logger.LogWarning(ex, "复盘任务 {JobId} 失败(第 {Attempts}/{Max} 次)",
                    job.Id, job.Attempts, job.MaxAttempts);
            }
            await db.SaveChangesAsync(ct);
        }
    }
}
