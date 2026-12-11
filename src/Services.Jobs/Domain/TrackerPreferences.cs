using YourInterview.BuildingBlocks.Domain;

namespace YourInterview.Services.Jobs.Domain;

/// <summary>
/// Tracker 收藏(COD-10a/票14)—— 用户对某条投递的收藏标记。
///
/// 为什么独立成表而不是给 JobApplication 加 IsFavorite 列:
///   收藏是「用户 ↔ 投递」的关系数据,不是投递自身的属性;独立表让收藏的
///   增删不触碰投递聚合(不 bump 投递的 UpdatedAt、不参与投递的并发令牌),
///   也为后续 Playbook/Tech Stack 两面(COD-10 的 15/16 票)留同一口径:
///   收藏 = (UserId, 目标 Id) 一行,API 形状一致。
///
/// 归属(票03 口径):带 UserId,查询恒带归属谓词;(UserId, ApplicationId) 唯一。
/// </summary>
public sealed class ApplicationFavorite : AuditableAggregateRoot
{
    private ApplicationFavorite() { }

    public ApplicationFavorite(Guid userId, Guid applicationId)
    {
        UserId = userId;
        ApplicationId = applicationId;
    }

    public Guid UserId { get; private set; }
    public Guid ApplicationId { get; private set; }

    /// <summary>S30 备份恢复:按备份 Id 重建收藏(归属 = 当前用户)。</summary>
    internal static ApplicationFavorite Rehydrate(Guid id, Guid userId, Guid applicationId, DateTimeOffset? createdAt)
    {
        var f = new ApplicationFavorite(userId, applicationId) { Id = id };
        if (createdAt is { } c) f.CreatedAt = c;
        return f;
    }

    /// <summary>S30 备份恢复:软删的收藏恢复(收藏没有可编辑内容)。</summary>
    internal void ApplyBackup()
    {
        if (IsDeleted) Restore();
    }
}

/// <summary>
/// 按投递自备问题(COD-10a/票14)—— 用户为某条投递准备的自定义面试问题。
///
/// 此前只存浏览器 localStorage(yi-tracker-questions-{id}),换设备/清缓存即丢,
/// 且与 Playbook 轮次问题、Tech Stack 完全不通。本实体是 Jobs/Tracker 面的
/// 落点;与 Playbook/Tech Stack 的互通不在本票,但 DTO 形状(id/applicationId/
/// text/sortOrder)与后续两面保持一致口径。
///
/// 归属(票03 口径):带 UserId(写入时从所属投递盖章,与沟通记录同口径),
/// 查询恒带归属谓词。
/// </summary>
public sealed class ApplicationQuestion : AuditableAggregateRoot
{
    private ApplicationQuestion() { }

    public ApplicationQuestion(Guid userId, Guid applicationId, string text, int sortOrder)
    {
        UserId = userId;
        ApplicationId = applicationId;
        Text = text;
        SortOrder = sortOrder;
    }

    public Guid UserId { get; private set; }
    public Guid ApplicationId { get; private set; }

    /// <summary>问题正文(用户原文,Trim 后存)。</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>同一投递内的展示顺序(追加时取当前 max+1)。</summary>
    public int SortOrder { get; private set; }

    /// <summary>S30 备份恢复:按备份 Id 建空壳(归属 = 当前用户)。</summary>
    internal static ApplicationQuestion Rehydrate(Guid id, Guid userId) => new() { Id = id, UserId = userId };

    /// <summary>S30 备份恢复:整卡写入快照值(含审计时间),软删的行一并恢复。</summary>
    internal void ApplyBackup(QuestionBackup b, Guid applicationId)
    {
        ApplicationId = applicationId;
        Text = b.Text;
        SortOrder = b.SortOrder;
        if (b.CreatedAt is { } c) CreatedAt = c;
        UpdatedAt = b.UpdatedAt;
        IsDeleted = false;
    }
}

/// <summary>
/// 票73 / S16:Tracker 账号级偏好(停滞阈值、每周目标)。一人一行,主键 = UserId。
///
/// 为什么不是 AuditableAggregateRoot:主键即归属人,无需代理 Id、无软删语义;
/// 并发靠 xmin(与其它聚合同口径,UseXminAsConcurrencyToken)。
/// 默认值与合法区间是产品口径(S16 §3/§4):StaleDays 3–90 默认 14;WeeklyGoal 1–100 默认 5。
/// WeeklyGoalSet:目标是否被用户显式设定过(PUT 或导入写入即置 true)。
/// 一次性本地导入只在「未显式设定」时才填补目标,避免覆盖账号已有的选择。
/// </summary>
public sealed class TrackerPreference
{
    public const int DefaultStaleDays = 14;
    public const int MinStaleDays = 3;
    public const int MaxStaleDays = 90;
    public const int DefaultWeeklyGoal = 5;
    public const int MinWeeklyGoal = 1;
    public const int MaxWeeklyGoal = 100;

    private TrackerPreference() { }

    public TrackerPreference(Guid userId)
    {
        UserId = userId;
        StaleDays = DefaultStaleDays;
        WeeklyGoal = DefaultWeeklyGoal;
        WeeklyGoalSet = false;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public Guid UserId { get; private set; }
    public int StaleDays { get; private set; }
    public int WeeklyGoal { get; private set; }
    public bool WeeklyGoalSet { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Update(int staleDays, int weeklyGoal)
    {
        StaleDays = staleDays;
        WeeklyGoal = weeklyGoal;
        WeeklyGoalSet = true;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// S30 备份恢复:整体写入备份里的偏好(备份即用户此前的显式选择,覆盖当前值)。
    /// 值不变时不改 UpdatedAt —— 重复恢复不产生写入(幂等)。
    /// </summary>
    public void ApplyBackup(int staleDays, int weeklyGoal, bool weeklyGoalSet)
    {
        if (StaleDays == staleDays && WeeklyGoal == weeklyGoal && WeeklyGoalSet == weeklyGoalSet) return;
        StaleDays = staleDays;
        WeeklyGoal = weeklyGoal;
        WeeklyGoalSet = weeklyGoalSet;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>导入:只填补未显式设定的目标,返回是否真的写入。</summary>
    public bool FillWeeklyGoalIfUnset(int weeklyGoal)
    {
        if (WeeklyGoalSet) return false;
        WeeklyGoal = weeklyGoal;
        WeeklyGoalSet = true;
        UpdatedAt = DateTimeOffset.UtcNow;
        return true;
    }
}

/// <summary>
/// 票73 / S16:幽灵跟进横幅的「不再提示」(按投递)。复合主键 (UserId, ApplicationId),
/// 投递删除时级联清除。只存两个 id 与时间,不存任何投递内容。
/// </summary>
public sealed class GhostingDismissal
{
    private GhostingDismissal() { }

    public GhostingDismissal(Guid userId, Guid applicationId)
    {
        UserId = userId;
        ApplicationId = applicationId;
        DismissedAt = DateTimeOffset.UtcNow;
    }

    public Guid UserId { get; private set; }
    public Guid ApplicationId { get; private set; }
    public DateTimeOffset DismissedAt { get; private set; }
}
