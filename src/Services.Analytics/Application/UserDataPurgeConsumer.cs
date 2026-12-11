using YourInterview.BuildingBlocks.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YourInterview.Services.Analytics.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Analytics.Application;

/// <summary>
/// S08 账号删除:Analytics 清理读模型中该用户的能力快照、流水线快照、掌握度分解与掌握度条目状态。
/// 事件去重表 processed_events 不含用户数据,保留。幂等。
/// </summary>
public sealed class AnalyticsUserDataPurgeConsumer(
    AnalyticsDbContext db,
    IPublishEndpoint publish,
    ILogger<AnalyticsUserDataPurgeConsumer> logger)
    : IConsumer<UserDataPurgeRequested>
{
    public Task Consume(ConsumeContext<UserDataPurgeRequested> context)
        => HandleAsync(context.Message, context.CancellationToken);

    public async Task<UserDataPurged> HandleAsync(UserDataPurgeRequested message, CancellationToken ct)
    {
        var userId = message.UserId;
        int rows;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            rows = 0;
            rows += await db.AbilitySnapshots.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.PipelineSnapshots.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MasteryBreakdowns.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MasteryItemStates.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await OrphanUserTables.DeleteByUserIdAsync(db, "analytics.application_stage_reached", userId, ct);
            await tx.CommitAsync(ct);
        }

        var result = new UserDataPurged(userId, PurgeServices.Analytics, rows, 0);
        await publish.Publish(result, ct);
        logger.LogInformation("Analytics 账号清理完成 user={UserId} rows={Rows}", userId, rows);
        return result;
    }
}
