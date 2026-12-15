namespace YourInterview.BuildingBlocks.Email;

public enum EmailOutboxStatus
{
    /// <summary>已入队,尚未尝试过发送。</summary>
    Pending = 0,
    /// <summary>已发送(真发或 Log 记录)。</summary>
    Sent = 1,
    /// <summary>上次尝试失败,已排定退避重试。</summary>
    Failed = 2,
    /// <summary>尝试次数耗尽,不再重试(留痕,不静默丢弃)。</summary>
    Dead = 3
}

/// <summary>
/// 邮件出站表(DB 台账,至少一次投递)。各服务按自己的库映射此表(表名 email_outbox)。
/// ModelJson 保存渲染所需的取值(JSON 字典);正文在发送时才渲染,不落库。
/// IdempotencyKey 唯一:同一业务事件只入队一次(例如每张验证令牌一封邮件)。
/// </summary>
public sealed class EmailOutboxMessage
{
    public const int MaxLastErrorLength = 1000;
    /// <summary>账号硬删后的最后一封信:投递结束(已发或放弃)即抹掉收件人与正文变量(S08)。</summary>
    public const string AccountDeletedTemplate = "account-deleted";
    public const string RedactedRecipient = "redacted";

    private EmailOutboxMessage() { }

    public EmailOutboxMessage(string to, string template, string culture, string modelJson,
        DateTimeOffset now, string? idempotencyKey = null)
    {
        Id = Guid.NewGuid();
        To = to;
        Template = template;
        Culture = culture;
        ModelJson = modelJson;
        Status = EmailOutboxStatus.Pending;
        Attempts = 0;
        CreatedAt = now;
        IdempotencyKey = idempotencyKey;
    }

    public Guid Id { get; private set; }
    public string To { get; private set; } = string.Empty;
    public string Template { get; private set; } = string.Empty;
    public string Culture { get; private set; } = string.Empty;
    public string ModelJson { get; private set; } = "{}";
    public EmailOutboxStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public string? ProviderMessageId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public string? IdempotencyKey { get; private set; }

    /// <summary>到期可投递:待发或失败待重试,且退避时间已过(无退避时间视为立即可发)。</summary>
    public bool IsDue(DateTimeOffset now)
        => (Status == EmailOutboxStatus.Pending || Status == EmailOutboxStatus.Failed)
           && (NextAttemptAt is null || NextAttemptAt <= now);

    public void MarkSent(string? providerMessageId, DateTimeOffset now)
    {
        Attempts++;
        Status = EmailOutboxStatus.Sent;
        ProviderMessageId = providerMessageId;
        SentAt = now;
        NextAttemptAt = null;
        LastError = null;
        RedactIfFinalNotice();
    }

    private void RedactIfFinalNotice()
    {
        if (Template != AccountDeletedTemplate) return;
        To = RedactedRecipient;
        ModelJson = "{}";
        LastError = null;   // 发送方的错误原文可能带收件地址
    }

    /// <summary>
    /// 记一次失败。未到上限:Failed + 指数退避(baseDelay × 2^(attempts-1));
    /// 到达上限(含)即 Dead,不再排期。
    /// </summary>
    public void RecordFailure(string error, DateTimeOffset now, int maxAttempts, TimeSpan baseDelay)
    {
        Attempts++;
        LastError = error.Length > MaxLastErrorLength ? error[..MaxLastErrorLength] : error;
        if (Attempts >= maxAttempts)
        {
            Status = EmailOutboxStatus.Dead;
            NextAttemptAt = null;
            RedactIfFinalNotice();
            return;
        }
        Status = EmailOutboxStatus.Failed;
        NextAttemptAt = now + TimeSpan.FromTicks(baseDelay.Ticks * (1L << (Attempts - 1)));
    }
}
