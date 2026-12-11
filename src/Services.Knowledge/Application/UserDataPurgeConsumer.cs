using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Knowledge.Application;

/// <summary>
/// S08 账号删除:Knowledge 清理该用户的知识条目(连带复习日志与关联)、分类、技术栈分类与复习活动。
/// 先删条目再删分类(条目到分类的外键为 RESTRICT)。幂等。
/// </summary>
public sealed class KnowledgeUserDataPurgeConsumer(
    KnowledgeDbContext db,
    IPublishEndpoint publish,
    ILogger<KnowledgeUserDataPurgeConsumer> logger)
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
            rows += await db.Items.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.CustomCategories.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.ReviewActivities.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.Categories.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        }

        var result = new UserDataPurged(userId, PurgeServices.Knowledge, rows, 0);
        await publish.Publish(result, ct);
        logger.LogInformation("Knowledge 账号清理完成 user={UserId} rows={Rows}", userId, rows);
        return result;
    }
}
