using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace YourInterview.SharedContracts.Security;

/// <summary>
/// JWT 校验参数的唯一定义（ARC-09 / 票18 口径）。
/// 原在 BuildingBlocks.Hosting.ServiceDefaults；S01 挪到这里，让网关可以只引用 SharedContracts
/// 而不拖入 EF / MediatR 等服务级依赖。BuildingBlocks 保留同名转发，调用点不变。
/// 签名密钥缺失/空白即抛（启动失败，不带病运行）。
/// </summary>
public static class JwtValidation
{
    /// <summary>Issuer 兜底（以 Jobs 旧口径为准的统一默认值）。</summary>
    public const string DefaultIssuer = "your-interview.identity";

    /// <summary>Audience 兜底（以 Jobs 旧口径为准的统一默认值）。</summary>
    public const string DefaultAudience = "your-interview.api";

    public static TokenValidationParameters Build(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var signingKey = configuration["Jwt:SigningKey"];
        if (string.IsNullOrWhiteSpace(signingKey))
            throw new InvalidOperationException(
                "缺少 Jwt:SigningKey 配置。请在本地 appsettings.Development.json 或环境变量 Jwt__SigningKey 中配置" +
                "(需与 Services.Identity 签发的密钥一致,至少 32 字符)。");

        return new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            // 注:?? 只兜底 null —— 配置为空串时原样保留(Jobs 旧口径,特征测试锁定,不顺手改)。
            ValidIssuer = configuration["Jwt:Issuer"] ?? DefaultIssuer,
            ValidAudience = configuration["Jwt:Audience"] ?? DefaultAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ClockSkew = TimeSpan.FromSeconds(30),
            RoleClaimType = ClaimTypes.Role
        };
    }
}
