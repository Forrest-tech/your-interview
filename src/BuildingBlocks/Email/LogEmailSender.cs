using Microsoft.Extensions.Logging;

namespace YourInterview.BuildingBlocks.Email;

/// <summary>
/// 日志发信器(Email:Provider=Log,测试与本地开发用)。绝不对外发送。
/// 只记主题与本地编号 —— 正文里带验证链接(一次性令牌),不写入日志。
/// 正文保留在出站表 email_outbox 的 ModelJson 中,供开发态 dev 端点读取做 E2E。
/// </summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task<string?> SendAsync(EmailMessage message, CancellationToken ct)
    {
        var id = "log-" + Guid.NewGuid().ToString("N");
        logger.LogInformation("[email:log] 未真发,记录完成 id={MessageId} subject={Subject}", id, message.Subject);
        return Task.FromResult<string?>(id);
    }
}
