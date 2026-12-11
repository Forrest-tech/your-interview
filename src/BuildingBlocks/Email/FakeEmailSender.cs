namespace YourInterview.BuildingBlocks.Email;

/// <summary>
/// 内存发信器(Email:Provider=Fake,测试与本地 mock 栈专用)。绝不对外发送。
/// 把每封"已发出"的邮件记在内存里,测试可读取主题、正文与验证/重置链接中的令牌;
/// FailNext 可模拟提供方故障,用于验证出站表的退避重试。
/// 必须显式配置 Email:Provider=Fake 才会启用;默认 Provider 仍为 Log,真发只能显式设 Ses。
/// </summary>
public sealed class FakeEmailSender : IEmailSender
{
    private readonly object _gate = new();
    private readonly List<EmailMessage> _sent = [];
    private int _failuresRemaining;

    /// <summary>已记录的邮件(按发出顺序)。</summary>
    public IReadOnlyList<EmailMessage> Sent
    {
        get { lock (_gate) return _sent.ToArray(); }
    }

    /// <summary>接下来 count 次 SendAsync 抛出异常(模拟提供方不可用)。</summary>
    public void FailNext(int count)
    {
        lock (_gate) _failuresRemaining = count;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _sent.Clear();
            _failuresRemaining = 0;
        }
    }

    public Task<string?> SendAsync(EmailMessage message, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_failuresRemaining > 0)
            {
                _failuresRemaining--;
                throw new InvalidOperationException("fake transport: simulated provider failure");
            }

            _sent.Add(message);
            return Task.FromResult<string?>("fake-" + Guid.NewGuid().ToString("N"));
        }
    }
}
