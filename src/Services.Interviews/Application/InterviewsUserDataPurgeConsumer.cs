using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using YourInterview.BuildingBlocks.Storage;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Interviews.Application;

/// <summary>
/// S08 账号删除:Interviews 清理该用户的面试条目(连带资产、问题、弱点、轮次、材料、动作、快照)、
/// 分析任务、故事库、旧复盘与粘贴材料、轮次提醒、邮箱连接与同步数据;并删除录音文件与条目目录。
///
/// 顺序:
///  1) 先删文件(幂等,失败可重试);
///  2) 发布 <see cref="InterviewEntriesPurged"/>(携带条目 Id,供 Analysis.Worker 清理 scratch);
///  3) 同一事务删除数据库行;
///  4) 发布 <see cref="UserDataPurged"/>。
/// 同一用户可能被重复投递:第二次时条目已空,回报 0 行,并仍会再发 InterviewEntriesPurged(空列表)。
/// </summary>
public sealed class InterviewsUserDataPurgeConsumer(
    InterviewsDbContext db,
    IConfiguration configuration,
    IPublishEndpoint publish,
    ILogger<InterviewsUserDataPurgeConsumer> logger)
    : IConsumer<UserDataPurgeRequested>
{
    public Task Consume(ConsumeContext<UserDataPurgeRequested> context)
        => HandleAsync(context.Message, context.CancellationToken);

    public async Task<UserDataPurged> HandleAsync(UserDataPurgeRequested message, CancellationToken ct)
    {
        var userId = message.UserId;
        var root = StorageRootResolver.ResolveInterviewsRoot(configuration);

        var entryIds = await db.Entries.IgnoreQueryFilters()
            .Where(x => x.UserId == userId).Select(x => x.Id).ToListAsync(ct);

        // 1) 文件:录音路径(存库的相对路径)+ 条目目录
        var storedPaths = entryIds.Count == 0
            ? new List<string?>()
            : await db.Assets.IgnoreQueryFilters()
                .Where(a => entryIds.Contains(a.InterviewEntryId) && a.StoragePath != null)
                .Select(a => a.StoragePath).ToListAsync(ct);
        var files = 0;
        if (Directory.Exists(root))
        {
            var byPath = UserFilePurge.DeleteFiles(root, storedPaths);
            files += byPath.FilesDeleted;
            foreach (var entryId in entryIds)
                files += UserFilePurge.DeleteDirectory(root, entryId.ToString());
        }

        // 2) 通知 Worker 清理其 scratch 目录(条目 Id 随事件带出)
        await publish.Publish(new InterviewEntriesPurged(userId, entryIds), ct);

        // 3) 数据库行
        int rows;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            rows = 0;
            if (entryIds.Count > 0)
            {
                rows += await db.AnalysisJobs.Where(x => entryIds.Contains(x.InterviewEntryId)).ExecuteDeleteAsync(ct);
                // 条目删除经外键级联带走资产、问题、弱点、轮次、材料、动作、快照
                rows += await db.Entries.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            }
            rows += await db.QuestionReviewJobs.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.StarStories.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.LegacyDebriefs.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.LegacyPastedMaterials.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.RoundReminders.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MailboxCatchUpMarkers.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MailboxBackfillProgress.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MailboxImportRecords.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MailboxPendingItems.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MailContactMaps.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MailMatchRules.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.MailboxConnections.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        }

        var result = new UserDataPurged(userId, PurgeServices.Interviews, rows, files);
        await publish.Publish(result, ct);
        logger.LogInformation("Interviews 账号清理完成 user={UserId} entries={Entries} rows={Rows} files={Files}",
            userId, entryIds.Count, rows, files);
        return result;
    }
}
