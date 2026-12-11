using Microsoft.Extensions.Configuration;

namespace YourInterview.BuildingBlocks.Email;

/// <summary>
/// 邮件配置(配置节 Email)。
///   · Provider:Log(默认,只写日志与出站表,绝不真发)或 Ses(Amazon SES 真发)。
///     默认取 Log 是刻意的:漏配时宁可不发,也不误发真邮件。
///   · FromAddress:发件地址,Ses 必填。
///   · ConfigurationSet:可选,挂 SES 配置集以接收退信/投诉事件。
/// 区域读 AWS_REGION(环境变量),凭据走 AWS 默认凭据链(AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY)。
/// </summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public string Provider { get; set; } = "Log";
    public string? FromAddress { get; set; }
    public string? ConfigurationSet { get; set; }

    public bool IsSes => string.Equals(Provider, "Ses", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fake = 内存记录发信器(测试与本地 mock 栈),须显式配置,从不真发。</summary>
    public bool IsFake => string.Equals(Provider, "Fake", StringComparison.OrdinalIgnoreCase);

    /// <summary>区域:配置键 AWS_REGION(环境变量直读),其次 AWS:Region。</summary>
    public static string? ResolveRegion(IConfiguration configuration)
        => configuration["AWS_REGION"] ?? configuration["AWS:Region"];
}
