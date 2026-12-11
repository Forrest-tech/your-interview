using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YourInterview.Services.AiGateway.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.AiGateway.Application;

/// <summary>
/// S08 账号删除:AiGateway 清理该用户的 AI 设置、来源设置与调用日志。
/// 加密密钥随 ai_settings 行一并删除。幂等。
/// </summary>
public sealed class AiGatewayUserDataPurgeConsumer(
    AiGatewayDbContext db,
    IPublishEndpoint publish,
    ILogger<AiGatewayUserDataPurgeConsumer> logger)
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
            rows += await db.AiSettings.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.PrepSourceSettings.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            rows += await db.CallLogs.Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        }

        var result = new UserDataPurged(userId, PurgeServices.AiGateway, rows, 0);
        await publish.Publish(result, ct);
        logger.LogInformation("AiGateway 账号清理完成 user={UserId} rows={Rows}", userId, rows);
        return result;
    }
}
