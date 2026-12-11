using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using YourInterview.BuildingBlocks.Storage;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Analysis.Worker.Consumers;

/// <summary>
/// S08 账号删除:Interviews 发布 <see cref="InterviewEntriesPurged"/> 后,删除该用户各面试条目的 scratch 目录,
/// 然后以 worker 身份回报 <see cref="UserDataPurged"/>(Identity 据此确认 worker 服务)。
/// 条目列表为空时同样回报(空操作)。幂等。
/// </summary>
public sealed class InterviewEntriesPurgedConsumer(
    IConfiguration config,
    IPublishEndpoint publish,
    ILogger<InterviewEntriesPurgedConsumer> logger)
    : IConsumer<InterviewEntriesPurged>
{
    public Task Consume(ConsumeContext<InterviewEntriesPurged> context)
        => HandleAsync(context.Message, context.CancellationToken);

    public async Task<UserDataPurged> HandleAsync(InterviewEntriesPurged message, CancellationToken ct)
    {
        var root = WorkDirectoryResolver.Resolve(config);
        var files = 0;
        foreach (var entryId in message.EntryIds)
            files += UserFilePurge.DeleteDirectory(root, entryId.ToString());

        var result = new UserDataPurged(message.UserId, PurgeServices.Worker, 0, files);
        await publish.Publish(result, ct);
        logger.LogInformation("Worker 账号清理完成 user={UserId} entries={Entries} files={Files}",
            message.UserId, message.EntryIds.Count, files);
        return result;
    }
}
