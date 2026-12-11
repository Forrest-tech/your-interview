using YourInterview.BuildingBlocks.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Jobs.Application;

/// <summary>
/// S08 账号删除:Jobs 清理该用户全部行(申请、公司、简历正文与 PDF 文件记录、求职信、问答库、沟通记录、收藏、自备问题)。
/// 简历 PDF 的字节存在数据库内,无磁盘文件需要删除。外键级联负责投递的状态变更与轮次。
/// 幂等:无数据时回报 0/0。完成后发布 <see cref="UserDataPurged"/>。
/// </summary>
public sealed class JobsUserDataPurgeConsumer(
    JobsDbContext db,
    IPublishEndpoint publish,
    ILogger<JobsUserDataPurgeConsumer> logger)
    : IConsumer<UserDataPurgeRequested>
{
    public Task Consume(ConsumeContext<UserDataPurgeRequested> context)
        => HandleAsync(context.Message, context.CancellationToken);

    /// <summary>核心清理并回报 <see cref="UserDataPurged"/>(与总线上下文解耦,便于测试)。</summary>
    public async Task<UserDataPurged> HandleAsync(UserDataPurgeRequested message, CancellationToken ct)
    {
        var userId = message.UserId;
        // Program.cs 启用了 EnableRetryOnFailure,用户事务必须包在 execution strategy 里(否则运行时抛异常)。
        var strategy = db.Database.CreateExecutionStrategy();
        var rows = await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var n = 0;
            // 子表(无外键级联到用户)先删;投递与轮次经外键级联随申请删除
            n += await db.ResumeFiles.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            n += await db.CoverLetters.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            n += await db.Resumes.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            n += await db.AnswerTemplates.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            n += await db.Communications.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            n += await db.Favorites.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            n += await db.ApplicationQuestions.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            n += await db.Applications.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            n += await db.Companies.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            // 遗留表(无实体映射,仍含 UserId)
            n += await OrphanUserTables.DeleteByUserIdAsync(db, "jobs.tracker_preferences", userId, ct);
            n += await OrphanUserTables.DeleteByUserIdAsync(db, "jobs.ghosting_dismissals", userId, ct);
            // S24:面试上下文抓取缓存(含用户 JD 派生的外链正文)随账号清除。
            n += await OrphanUserTables.DeleteByUserIdAsync(db, "jobs.application_context_cache", userId, ct);
            await tx.CommitAsync(ct);
            return n;
        });

        var result = new UserDataPurged(userId, PurgeServices.Jobs, rows, 0);
        await publish.Publish(result, ct);
        logger.LogInformation("Jobs 账号清理完成 user={UserId} rows={Rows}", userId, rows);
        return result;
    }
}
