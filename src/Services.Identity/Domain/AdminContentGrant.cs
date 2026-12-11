using YourInterview.BuildingBlocks.Domain;

namespace YourInterview.Services.Identity.Domain;

/// <summary>
/// 管理员查看用户内容的授权(module-review 2026-12 · S09)。
/// 管理员必须填写理由(10–500 字符)才能发起;授权默认 30 分钟,可提前撤销。
/// 每次签发与每次查看都写审计(audit_logs)。
/// </summary>
public sealed class AdminContentGrant : Entity
{
    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 500;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private AdminContentGrant() { }

    public AdminContentGrant(Guid adminUserId, Guid targetUserId, string reason,
        DateTimeOffset issuedAt)
    {
        AdminUserId = adminUserId;
        TargetUserId = targetUserId;
        Reason = reason;
        IssuedAt = issuedAt;
        ExpiresAt = issuedAt + Lifetime;
    }

    public Guid AdminUserId { get; private set; }
    public Guid TargetUserId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && now < ExpiresAt;

    /// <summary>撤销(幂等:已撤销的不改时间)。</summary>
    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}
