using YourInterview.BuildingBlocks.Domain;

namespace YourInterview.Services.Identity.Domain;

/// <summary>
/// 邮箱验证令牌(S05)。只存 SHA-256 哈希,原值只出现在验证邮件链接里。
/// 24 小时过期;一次性(UsedAt 置位即作废)。重发验证邮件时旧的未用令牌会被 Invalidate
/// (同样置 UsedAt,使旧链接失效)。
/// </summary>
public sealed class EmailVerificationToken : Entity
{
    private EmailVerificationToken() { }

    public EmailVerificationToken(Guid userId, string tokenHash, DateTimeOffset expiresAt, DateTimeOffset createdAt)
    {
        UserId = userId;
        TokenHash = tokenHash;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
    }

    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? UsedAt { get; private set; }

    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;

    /// <summary>作废:未用过的令牌置为已用(旧链接因此失效)。已用的不改。</summary>
    public void Invalidate(DateTimeOffset now)
    {
        UsedAt ??= now;
    }
}
