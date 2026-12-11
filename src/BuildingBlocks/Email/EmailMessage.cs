namespace YourInterview.BuildingBlocks.Email;

/// <summary>一封已渲染完成的邮件(主题 + HTML + 纯文本两部分,二者必须同时发送)。</summary>
public sealed record EmailMessage(string To, string Subject, string HtmlBody, string TextBody);

/// <summary>发信抽象。返回提供方的消息 id(Log 发信器返回本地编号)。</summary>
public interface IEmailSender
{
    Task<string?> SendAsync(EmailMessage message, CancellationToken ct);
}
