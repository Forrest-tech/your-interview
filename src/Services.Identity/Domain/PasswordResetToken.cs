using YourInterview.BuildingBlocks.Domain;

namespace YourInterview.Services.Identity.Domain;

/// <summary>
/// 忘记密码令牌(S06)。与 <see cref="EmailVerificationToken"/> 同一套约定:只存 SHA-256 哈希,
/// 原值只出现在重置链接里;一次性(UsedAt 置位即作废);过期即作废。
/// 时效 30 分钟(比验证令牌短:它能直接改密码)。
/// </summary>
public sealed class PasswordResetToken : Entity
{
    private PasswordResetToken() { }

    public PasswordResetToken(Guid userId, string tokenHash, DateTimeOffset expiresAt, DateTimeOffset createdAt, string? requestedIp)
    {
        UserId = userId;
        TokenHash = tokenHash;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
        RequestedIp = requestedIp;
    }

    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? UsedAt { get; private set; }
    public string? RequestedIp { get; private set; }

    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;

    /// <summary>作废:未用过的令牌置为已用(旧重置链接因此失效)。已用的不改。</summary>
    public void Invalidate(DateTimeOffset now)
    {
        UsedAt ??= now;
    }
}
