using Microsoft.EntityFrameworkCore;

namespace YourInterview.Services.Analytics.Domain;

/// <summary>
/// Analytics 服务的读模型(CQRS 的 Q 侧)。
///
/// 设计原则:这里**不存业务事实**,只存"为了快速出图而预先算好的汇总"。
/// 业务事实的权威来源永远在各业务服务的库里。Analytics 挂了不该影响任何业务写入 ——
/// 这是把 CQRS 读模型独立成服务的全部意义。
///
/// 所以这里每张表都能从集成事件重建:删掉重放一遍事件,应得到相同结果。
/// </summary>

/// <summary>能力雷达图的一个时间点 —— 某用户某一天在某一维上的分数。</summary>
public sealed class AbilitySnapshot
{
    private AbilitySnapshot() { }

    public AbilitySnapshot(Guid userId, DateOnly date, string dimension, int score, string source)
    {
        UserId = userId;
        Date = date;
        Dimension = dimension;
        Score = Math.Clamp(score, 0, 100);
        Source = source;
        RecordedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid UserId { get; private set; }
    public DateOnly Date { get; private set; }
    /// <summary>维度 key:pronunciation / fluency / sentenceIntegrity / structure / technicalDepth / relevance。</summary>
    public string Dimension { get; private set; } = string.Empty;
    public int Score { get; private set; }
    /// <summary>数据来源:mock(AI 模拟)/ interview(真实面试)/ knowledge(技术栈)。雷达图要能按来源筛选。</summary>
    public string Source { get; private set; } = string.Empty;
    public DateTimeOffset RecordedAt { get; private set; }

    public void UpdateScore(int score)
    {
        Score = Math.Clamp(score, 0, 100);
        RecordedAt = DateTimeOffset.UtcNow;
    }
}

/// <summary>
/// 求职漏斗的每日快照 —— "投了多少 / 进面多少 / 到 offer 多少"。
/// 为什么要按天快照而不是每次查询时实时算:漏斗是趋势图,
/// 必须能回答"上个月转化率是多少",而实时算只能给出"现在是多少"。
/// </summary>
public sealed class PipelineSnapshot
{
    private PipelineSnapshot() { }

    public PipelineSnapshot(Guid userId, DateOnly date, int saved, int applied, int screening,
        int interviewing, int offered, int rejected)
    {
        UserId = userId;
        Date = date;
        Saved = saved;
        Applied = applied;
        Screening = screening;
        Interviewing = interviewing;
        Offered = offered;
        Rejected = rejected;
        RecordedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid UserId { get; private set; }
    public DateOnly Date { get; private set; }
    public int Saved { get; private set; }
    public int Applied { get; private set; }
    public int Screening { get; private set; }
    public int Interviewing { get; private set; }
    public int Offered { get; private set; }
    public int Rejected { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }

    /// <summary>投递 → 面试 的转化率。分母为 0 时返回 null(不是 0 —— 0 会被误读成"转化率是 0")。</summary>
    public double? AppliedToInterviewRate =>
        Applied <= 0 ? null : Math.Round(Interviewing / (double)Applied * 100, 1);

    public void Update(int saved, int applied, int screening, int interviewing, int offered,
        int rejected)
    {
        Saved = saved;
        Applied = applied;
        Screening = screening;
        Interviewing = interviewing;
        Offered = offered;
        Rejected = rejected;
        RecordedAt = DateTimeOffset.UtcNow;
    }
}

/// <summary>技术栈掌握度的分布快照(供环形图 / 堆叠柱状图)。</summary>
public sealed class MasteryBreakdown
{
    private MasteryBreakdown() { }

    public MasteryBreakdown(Guid userId, DateOnly date, string topic, int total, int mastered,
        int learning, int fresh)
    {
        UserId = userId;
        Date = date;
        Topic = topic;
        Total = total;
        Mastered = mastered;
        Learning = learning;
        Fresh = fresh;
        RecordedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid UserId { get; private set; }
    public DateOnly Date { get; private set; }
    public string Topic { get; private set; } = string.Empty;
    public int Total { get; private set; }
    public int Mastered { get; private set; }
    public int Learning { get; private set; }
    /// <summary>还没开始学的(New)。</summary>
    public int Fresh { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }

    /// <summary>掌握率。分母 0 时返回 null。</summary>
    public double? MasteryRate =>
        Total <= 0 ? null : Math.Round((Mastered + Learning) / (double)Total * 100, 1);

    public void Update(int total, int mastered, int learning, int fresh)
    {
        Total = total;
        Mastered = mastered;
        Learning = learning;
        Fresh = fresh;
        RecordedAt = DateTimeOffset.UtcNow;
    }
}

/// <summary>
/// 单条目掌握状态台账(票34/REQ-18)—— MasteryBreakdown 的计数依据。
///
/// 为什么需要它:MasteryBreakdown 是「按主题的分布计数」,而 KnowledgeLevelChanged
/// 事件只说「某条目变成了某等级」,不带该条目此前的等级。没有台账,消费者无法知道
/// 一次等级变化该把哪个桶 -1、哪个桶 +1,也无法区分「同一条目再变」与「新条目加入」
/// —— 旧实现因此以原值回写(CONF-AN-3),计数永不迁移。本台账按 (UserId, KnowledgeItemId)
/// 记每条目最近一次的 Topic + 桶,消费者据此做增量迁移;重建时由真源全量覆写。
/// 它仍是投影的一部分(可从真源/事件流重建),不存业务事实本体。
/// </summary>
public sealed class MasteryItemState
{
    private MasteryItemState() { }

    public MasteryItemState(Guid userId, Guid knowledgeItemId, string topic, string bucket)
    {
        UserId = userId;
        KnowledgeItemId = knowledgeItemId;
        Topic = topic;
        Bucket = bucket;
        RecordedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid UserId { get; private set; }
    public Guid KnowledgeItemId { get; private set; }
    public string Topic { get; private set; } = string.Empty;
    /// <summary>桶名:Mastered / Learning / Fresh(与 MasteryLevelMapping.MasteryBucket 对应)。</summary>
    public string Bucket { get; private set; } = string.Empty;
    public DateTimeOffset RecordedAt { get; private set; }

    public void Update(string topic, string bucket)
    {
        Topic = topic;
        Bucket = bucket;
        RecordedAt = DateTimeOffset.UtcNow;
    }
}

/// <summary>
/// 事件处理台账 —— 幂等消费的基石。
///
/// 消息投递是 at-least-once,同一个事件可能被投递多次。
/// 处理前先看 EventId 有没有记过,是唯一可靠的做法
/// (试图靠"业务上重复执行也无害"来绕开,迟早会在计数类操作上翻车)。
/// </summary>
public sealed class ProcessedEvent
{
    private ProcessedEvent() { }

    public ProcessedEvent(Guid eventId, string eventType)
    {
        EventId = eventId;
        EventType = eventType;
        ProcessedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid EventId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public DateTimeOffset ProcessedAt { get; private set; }
}

/// <summary>
/// 求职漏斗"曾到达"读模型(S22 / application_stage_reached)—— 每个(用户,投递,阶段)至多一行。
///
/// 与 PipelineSnapshot 的区别:PipelineSnapshot 记的是"当天进入某状态的次数",离开状态不扣减,
/// 所以无法回答"现在有几个在面试中";这里记的是"这个投递**是否曾经**到达过该阶段",
/// 离开阶段不删除行,所以 reached 只增不减。当前在各阶段的数量由 Jobs 的 stats 给出(current),两者分开展示。
/// 复合主键 (UserId, ApplicationId, Stage) 是幂等的数据库层保障:同一投递同一阶段只可能有一行。
/// </summary>
public sealed class StageReached
{
    private StageReached() { }

    public StageReached(Guid userId, Guid applicationId, string stage, DateTimeOffset firstReachedAt)
    {
        UserId = userId;
        ApplicationId = applicationId;
        Stage = stage;
        FirstReachedAt = firstReachedAt;
    }

    public Guid UserId { get; private set; }
    public Guid ApplicationId { get; private set; }
    /// <summary>漏斗阶段名:Applied / Screen / Interview / Offer / Accepted(见 FunnelStages)。</summary>
    public string Stage { get; private set; } = string.Empty;
    /// <summary>该投递首次到达该阶段的时间(重建时取历史中最早一条)。</summary>
    public DateTimeOffset FirstReachedAt { get; private set; }
}
