using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Microsoft.Extensions.Options;

namespace YourInterview.BuildingBlocks.Email;

/// <summary>
/// Amazon SES 发信器(SES v2 API)。同时发 HTML 与纯文本两部分(收件箱投递要求),UTF-8。
/// 配置集存在时挂上,退信与投诉由 SES 经 SNS 回传(见 runbooks/ses-setup.md 第 5 步)。
/// </summary>
public sealed class SesEmailSender(IAmazonSimpleEmailServiceV2 ses, IOptions<EmailOptions> options) : IEmailSender
{
    public async Task<string?> SendAsync(EmailMessage message, CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.FromAddress))
            throw new InvalidOperationException("Email:FromAddress 未配置,无法通过 SES 发信");

        var request = new SendEmailRequest
        {
            FromEmailAddress = o.FromAddress,
            Destination = new Destination { ToAddresses = [message.To] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = message.Subject, Charset = "UTF-8" },
                    Body = new Body
                    {
                        Html = new Content { Data = message.HtmlBody, Charset = "UTF-8" },
                        Text = new Content { Data = message.TextBody, Charset = "UTF-8" }
                    }
                }
            },
            ConfigurationSetName = string.IsNullOrWhiteSpace(o.ConfigurationSet) ? null : o.ConfigurationSet
        };

        var response = await ses.SendEmailAsync(request, ct);
        return response.MessageId;
    }
}
