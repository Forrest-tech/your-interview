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

        // speech_settings 由开关控制建表(Migrations:S03SpeechEnabled);未建表时没有可清的数据。
        // 放在事务外:表缺失的错误不能让上面的清理回滚。
        try
        {
            rows += await db.SpeechSettings.IgnoreQueryFilters().Where(x => x.UserId == userId).ExecuteDeleteAsync(ct);
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.UndefinedTable)
        {
            logger.LogDebug("speech_settings 未建表,跳过 user={UserId}", userId);
        }

        var result = new UserDataPurged(userId, PurgeServices.AiGateway, rows, 0);
        await publish.Publish(result, ct);
        logger.LogInformation("AiGateway 账号清理完成 user={UserId} rows={Rows}", userId, rows);
        return result;
    }
}
