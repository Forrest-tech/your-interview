using YourInterview.BuildingBlocks.Persistence;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YourInterview.Services.Assessment.Infrastructure.Persistence;
using YourInterview.Services.Assessment.Infrastructure.Storage;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Assessment.Application;

/// <summary>
/// S08 账号删除:Assessment 清理该用户的模拟面试、练习材料/分类/录音(连带评分)、TTS 缓存、
/// 存储设置与语音设置;并删除其录音、人声轨、TTS 音频文件与用户目录。
/// 文件先删(幂等,失败可重试),再删库行。幂等:无数据时回报 0/0。
/// </summary>
public sealed class AssessmentUserDataPurgeConsumer(
    AssessmentDbContext db,
    IAudioStore audio,
    IPublishEndpoint publish,
    ILogger<AssessmentUserDataPurgeConsumer> logger)
    : IConsumer<UserDataPurgeRequested>
{
    public Task Consume(ConsumeContext<UserDataPurgeRequested> context)
        => HandleAsync(context.Message, context.CancellationToken);

    public async Task<UserDataPurged> HandleAsync(UserDataPurgeRequested message, CancellationToken ct)
    {
        var userId = message.UserId;

        // 1) 文件:录音、人声轨、TTS 缓存(均经同一存储抽象落盘,存库为相对路径)+ 用户目录
        var recordingPaths = await db.Recordings.IgnoreQueryFilters()
            .Where(r => r.UserId == userId)
            .Select(r => new { r.StoragePath, r.VoiceStoragePath })
            .ToListAsync(ct);
        var ttsPaths = await db.TtsCache.IgnoreQueryFilters()
            .Where(t => t.UserId == userId).Select(t => t.StoragePath).ToListAsync(ct);
        var paths = recordingPaths
            .SelectMany(r => new[] { r.StoragePath, r.VoiceStoragePath })
            .Concat(ttsPaths)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var files = await audio.PurgeUserFilesAsync(userId, paths, ct);

        // 2) 数据库行(评分、问题、问题议题经外键级联)
        int rows;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            rows = 0;
            rows += await db.Recordings.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.Materials.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.Categories.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.Sessions.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.TtsCache.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.StorageSettings.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.SpeechSettings.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await OrphanUserTables.DeleteByUserIdAsync(db, "assessment.resumes", userId, ct);
            await tx.CommitAsync(ct);
        }

        var result = new UserDataPurged(userId, PurgeServices.Assessment, rows, files);
        await publish.Publish(result, ct);
        logger.LogInformation("Assessment 账号清理完成 user={UserId} rows={Rows} files={Files}", userId, rows, files);
        return result;
    }
}
