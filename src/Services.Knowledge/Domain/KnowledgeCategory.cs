using YourInterview.BuildingBlocks.Domain;

namespace YourInterview.Services.Knowledge.Domain;

/// <summary>
/// 知识点分类实体(module-review S19)。每个分类一行,名字在用户内大小写不敏感唯一
/// (<see cref="NormalizedName"/> 唯一索引,未软删)。卡片通过 <c>CategoryId</c> 指向它;
/// <c>KnowledgeItem.Topic</c> 保留为分类名的非规范化副本(见 <see cref="Normalize"/>)。
/// </summary>
public sealed class KnowledgeCategory : AuditableAggregateRoot
{
    /// <summary>未分类的兜底名,与 KnowledgeItem.SetTopic(null) 的落值一致。</summary>
    public const string UncategorizedName = "Uncategorized";

    private KnowledgeCategory() { }

    public KnowledgeCategory(Guid userId, string name, int sortOrder)
    {
        UserId = userId;
        SetName(name);
        SortOrder = sortOrder;
    }

    public Guid UserId { get; private set; }

    /// <summary>分类名(Trim 后的用户原文,大小写即显示形态)。</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>判重键 = <see cref="Normalize"/>(Name)。写入时同步维护。</summary>
    public string NormalizedName { get; private set; } = string.Empty;

    public int SortOrder { get; private set; }

    /// <summary>改名(含仅改大小写)。调用方负责同步卡片的 Topic 副本。</summary>
    public void Rename(string name) => SetName(name);

    public void SetSortOrder(int sortOrder)
    {
        SortOrder = sortOrder;
        Touch();
    }

    private void SetName(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) throw new ArgumentException("分类名不能为空", nameof(name));
        Name = trimmed;
        NormalizedName = Normalize(trimmed);
        Touch();
    }

    /// <summary>判重口径:Trim + 大小写不敏感(与既有 ToLower 比对、前端查重同口径)。</summary>
    public static string Normalize(string name) => name.Trim().ToLowerInvariant();
}
