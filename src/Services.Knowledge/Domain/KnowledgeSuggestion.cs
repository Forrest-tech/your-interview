using System.Linq.Expressions;

namespace YourInterview.Services.Knowledge.Domain;

/// <summary>
/// 知识点建议状态(S20):Pending → Accepted / Dismissed。
/// 建议只来自「逐题 AI 复盘判为弱的技术题」(见 WeakQuestionsIdentified),用户确认后才变成正式知识点。
/// </summary>
public enum KnowledgeSuggestionStatus
{
    Pending,
    Accepted,
    Dismissed
}

/// <summary>
/// 待确认的知识点建议(S20)。一行 = 一道弱技术题在某一轮的一次建议。
/// 幂等:(UserId, Fingerprint, SourceRoundId) 唯一,同一轮的同一道题不会重复出现。
/// 不存候选人原话、主题正文或 Gmail 消息 id;SourceJson / ScoresJson 仅为展示所需的最小字段。
/// </summary>
public sealed class KnowledgeSuggestion
{
    private KnowledgeSuggestion() { }

    public KnowledgeSuggestion(Guid userId, string fingerprint, Guid sourceRoundId, string questionText,
        string? suggestedAnswer, string categoryName, string sourceJson, string scoresJson,
        Guid? matchedItemId, DateTimeOffset now)
    {
        if (userId == Guid.Empty) throw new ArgumentException("用户 ID 不能为空", nameof(userId));
        if (string.IsNullOrWhiteSpace(questionText)) throw new ArgumentException("题目不能为空", nameof(questionText));

        Id = Guid.NewGuid();
        UserId = userId;
        Fingerprint = fingerprint;
        SourceRoundId = sourceRoundId;
        QuestionText = questionText.Trim();
        SuggestedAnswer = string.IsNullOrWhiteSpace(suggestedAnswer) ? null : suggestedAnswer.Trim();
        CategoryName = string.IsNullOrWhiteSpace(categoryName) ? "Uncategorized" : categoryName.Trim();
        SourceJson = sourceJson;
        ScoresJson = scoresJson;
        MatchedItemId = matchedItemId;
        Status = KnowledgeSuggestionStatus.Pending;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }

    /// <summary>标题指纹(题面归一化:去大小写与标点空白)。与 Knowledge 判重口径同源。</summary>
    public string Fingerprint { get; private set; } = string.Empty;
    public Guid SourceRoundId { get; private set; }
    public string QuestionText { get; private set; } = string.Empty;
    public string? SuggestedAnswer { get; private set; }

    /// <summary>默认归入的分类名:匹配到的既有卡片的分类,否则 Uncategorized。</summary>
    public string CategoryName { get; private set; } = "Uncategorized";
    public string SourceJson { get; private set; } = "{}";
    public string ScoresJson { get; private set; } = "{}";
    public KnowledgeSuggestionStatus Status { get; private set; }

    /// <summary>
    /// 命中的既有卡片 id(建议时匹配到的卡片);接受后改为最终落点的卡片 id。
    /// </summary>
    public Guid? MatchedItemId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    public bool IsPending => Status == KnowledgeSuggestionStatus.Pending;

    /// <summary>可查询形式(进 Where 用)。</summary>
    public static readonly Expression<Func<KnowledgeSuggestion, bool>> PendingFilter =
        s => s.Status == KnowledgeSuggestionStatus.Pending;

    public void MarkAccepted(Guid itemId, DateTimeOffset now)
    {
        Status = KnowledgeSuggestionStatus.Accepted;
        MatchedItemId = itemId;
        DecidedAt = now;
    }

    public void MarkDismissed(DateTimeOffset now)
    {
        Status = KnowledgeSuggestionStatus.Dismissed;
        DecidedAt = now;
    }
}
