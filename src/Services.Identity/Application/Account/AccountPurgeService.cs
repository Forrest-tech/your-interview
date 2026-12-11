using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YourInterview.Services.Identity.Application.Account;

/// <summary>
/// 账号到期清理的长驻循环(S08):默认每小时调用一次 <see cref="AccountPurgeSweeper.RunOnceAsync"/>。
/// 单轮失败只记日志,不退出(与邮件派发器同款)。
/// </summary>
public sealed class AccountPurgeService(
    IServiceScopeFactory scopeFactory,
    IOptions<AccountDeletionOptions> options,
    ILogger<AccountPurgeService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, options.Value.SweepIntervalMinutes));
        logger.LogInformation("账号清理扫描已启动(间隔 {Minutes} 分钟)", interval.TotalMinutes);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var sweeper = scope.ServiceProvider.GetRequiredService<AccountPurgeSweeper>();
                var result = await sweeper.RunOnceAsync(stoppingToken);
                if (result.ScheduledForPurge + result.Broadcasts + result.Finalized > 0)
                    logger.LogInformation("账号清理一轮完成:到期 {Due},广播 {Broadcasts},硬删 {Finalized}",
                        result.ScheduledForPurge, result.Broadcasts, result.Finalized);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "账号清理扫描异常,下一轮重试");
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
