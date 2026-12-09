using YourInterview.BuildingBlocks.Domain;

namespace YourInterview.Services.Knowledge.Domain;

/// <summary>
/// 技术栈 —— 技术知识点聚合根。
///
/// 业务定位(为什么这样建模):
/// 这是 Forrest 的「个人长期技术知识库」的服务化形态。它的价值不在于"我把答案存在哪",
/// 而在于三件事同时被记录:
///   1. 知识点本身(Question + ConceptExplanation + BetterAnswer + 常见坑 + 追问);
///   2. 我对它的掌握程度(Mastery 状态机 + ReviewCount);
///   3. 什么时候该再复习一次(NextReviewAt,由 SM-2 简化算法算出)。
/// 前两点是"资产",第三点是"让它不被遗忘"的机制 —— 缺了第三点,知识库就退化成一份死的文档。
///
/// 来源(Source)是另一个关键维度:
///   - Personal       :我自己主动录入的技术问题
///   - FromInterview  :实战机经里出现过、而我当时没答好的问题(会由 Interviews 服务分析结果自动汇入)
///   - AiGenerated    :AI 实战模拟中生成/暴露出来的问题
///   - Imported       :批量粘贴/文件导入
/// 为什么区分来源:因为"我没答好的题"复习优先级天然应该高于"随手收藏的概念",
/// 后端可以在复习计划里据此加权(见 GetDueKnowledgeQuery)。
/// </summary>
public sealed class KnowledgeItem : AuditableAggregateRoot
{
    private readonly List<KnowledgeReviewLog> _reviewLogs = new();
    private readonly List<KnowledgeRelation> _relations = new();

    private KnowledgeItem() { }

    public KnowledgeItem(
        string title,
        string topic,
        string question,
        KnowledgeSource source = KnowledgeSource.Personal,
        string? subTopic = null,
        int difficulty = 3,
        int importance = 3,
        Guid userId = default)
    {
        UserId = userId;
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("知识点标题不能为空", nameof(title));
        if (string.IsNullOrWhiteSpace(topic)) throw new ArgumentException("知识点分类不能为空", nameof(topic));

        Title = title.Trim();
        Topic = topic.Trim();
        SubTopic = string.IsNullOrWhiteSpace(subTopic) ? null : subTopic.Trim();
        Question = question;
        Source = source;
        Difficulty = Clamp(difficulty);
        Importance = Clamp(importance);

        // 新建即入学:Mastery=New,首次复习安排在明天 —— 让"今天录进去的题"自动进入复习队列,
        // 而不是躺在库里等着被想起来(人一定会忘,系统不能忘)。
        Mastery = MasteryLevel.New;
        NextReviewAt = DateTimeOffset.UtcNow.AddDays(1);

        // 票91:新建也要让 Analytics 台账感知 —— 此前只有 PromoteMastery 发事件,
        // 条目新建(Mastery=New)不发 → 投影 Total 恒少于真源。构造即 Raise 创建事件,
        // 由 KnowledgeItemLifecyclePublisher 在 SaveChanges 后回查本体发 KnowledgeLevelChanged。
        // EF 物化走私有无参构造,不经过这里,读路径不会误发。
        RaiseDomainEvent(new KnowledgeItemCreatedDomainEvent(Id));
    }

    // ---------- 基本信息 ----------

    /// <summary>归属用户(COD-01/票03):知识条目按用户隔离,复习日志/关联经本聚合根归属。</summary>
    public Guid UserId { get; private set; }

    public string Title { get; private set; } = string.Empty;
    /// <summary>分类,如 C# / Angular / SQL / 微服务 / 系统设计 / 行为题。前端左侧目录树按它分组。</summary>
    public string Topic { get; private set; } = string.Empty;
    /// <summary>所属分类(S19):指向 knowledge_categories。写入路径必须经 <see cref="AssignCategory"/> 设置。</summary>
    public Guid CategoryId { get; private set; }
    public string? SubTopic { get; private set; }
    /// <summary>面试原题原文(英文就保留英文,中文就保留中文)。</summary>
    public string Question { get; private set; } = string.Empty;
    public KnowledgeSource Source { get; private set; }

    /// <summary>来源实战机经条目(Interviews 服务的 InterviewEntryId),可空。</summary>
    public Guid? SourceInterviewEntryId { get; private set; }
    public string? SourceCompanyName { get; private set; }
    public DateOnly? SourceDate { get; private set; }

    /// <summary>
    /// 来源轮次号(第几轮被问到的)。
    /// 需求 6.4.4 要求「可反查来源公司/轮次」—— 只存公司名不够,
    /// "一面被问住的题"和"终面被问住的题"含金量完全不同,轮次是判断优先级的关键维度。
    /// </summary>
    public int? SourceRoundNo { get; private set; }

    /// <summary>来源轮次类型(Screen / Technical / SystemDesign / Behavioral / Final)。</summary>
    public string? SourceRoundStage { get; private set; }

    /// <summary>
    /// 来源投递记录(Jobs 服务的 JobApplicationId)。
    /// 有了它才能从技术栈直接跳回"我当时投的哪个岗位" —— 反查链路的最后一环。
    /// </summary>
    public Guid? SourceJobApplicationId { get; private set; }

    /// <summary>
    /// 多来源(JSON 数组)。一道题可能被多家公司问到,单来源字段只保留首个(兼容老数据),
    /// 完整列表存这里。每条: {companyName, roundNo, roundStage, date, interviewEntryId, jobApplicationId}。
    /// </summary>
    public string? SourcesJson { get; private set; }

    /// <summary>
    /// 导入幂等键。由导入方为每条候选题生成的稳定键(如 "entry:{guid}:q:3"),
    /// 重复导入同一批候选时靠它识别"这条已经进来过了"。
    /// 为什么不用 title+topic 凑:题目在导入前可被用户原地改过标题,
    /// 改了标题就不该当成新题再插一条 —— 键必须来自源头,不能来自内容。
    /// </summary>
    public string? ImportKey { get; private set; }

    public void SetImportKey(string? key)
    {
        ImportKey = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
        Touch();
    }

    public int Difficulty { get; private set; }
    public int Importance { get; private set; }
    /// <summary>标签,JSON 数组字符串(如 ["async","deadlock"])。用 JSON 而不是关联表:标签是查询用的小集合,不值得一次 join。</summary>
    public string? TagsJson { get; private set; }

    // ---------- 掌握度 + 间隔重复 ----------

    public MasteryLevel Mastery { get; private set; }
    public int ReviewCount { get; private set; }
    public DateTimeOffset? LastReviewedAt { get; private set; }
    /// <summary>下次该复习的时间。SM-2 简化版算出来,GET /api/knowledge?dueOnly=true 按它筛。</summary>
    public DateTimeOffset? NextReviewAt { get; private set; }
    /// <summary>SM-2 的易度因子 EF(Easiness Factor)。初始 2.5,答得好往上走、答得差往下掉,决定间隔增长速度。</summary>
    public double EasinessFactor { get; private set; } = 2.5;
    /// <summary>SM-2 的连续答对次数 n。n=0 表示刚答错/初学,间隔回到 1 天重新爬。</summary>
    public int RepetitionStreak { get; private set; }

    // ---------- 内容 ----------

    /// <summary>概念讲解(长文本,中文为主,术语保留英文原文)。</summary>
    public string? ConceptExplanation { get; private set; }
    /// <summary>我当时的回答原文 —— 保留原始版本,才能对比出进步。</summary>
    public string? MyAnswer { get; private set; }
    /// <summary>更好的答案 / 北美推荐答案(英文可背版)。</summary>
    public string? BetterAnswer { get; private set; }
    /// <summary>要点(JSON 字符串数组)。</summary>
    public string? KeyPointsJson { get; private set; }
    /// <summary>常见坑与混淆(JSON 字符串数组)。</summary>
    public string? CommonMistakesJson { get; private set; }
    /// <summary>可能的追问(JSON 字符串数组)。面试真正拉开差距的是"能不能接住第二问"。</summary>
    public string? FollowUpsJson { get; private set; }
    /// <summary>出处(JSON 数组对象:[{"url":"...","title":"MS Learn ..."}])。可溯源才叫知识,不可溯源只是记忆。</summary>
    public string? ReferencesJson { get; private set; }

    public IReadOnlyCollection<KnowledgeReviewLog> ReviewLogs => _reviewLogs.AsReadOnly();
    public IReadOnlyCollection<KnowledgeRelation> Relations => _relations.AsReadOnly();

    // ---------- 领域行为 ----------

    /// <summary>归入分类(S19):同时同步 Topic 副本为分类的显示名。</summary>
    public void AssignCategory(Guid categoryId, string categoryName)
    {
        if (categoryId == Guid.Empty) throw new ArgumentException("分类 ID 不能为空", nameof(categoryId));
        CategoryId = categoryId;
        Topic = categoryName;
        Touch();
    }

    /// <summary>仅改分类(分类管理用)。null/空 → "Uncategorized"。</summary>
    public void SetTopic(string? topic)
    {
        Topic = string.IsNullOrWhiteSpace(topic) ? "Uncategorized" : topic.Trim();
        Touch();
    }

    /// <summary>只更新我的回答(Playbook Q&A 页签用)。</summary>
    public void SetMyAnswer(string? myAnswer)
    {
        MyAnswer = string.IsNullOrWhiteSpace(myAnswer) ? null : myAnswer;
        Touch();
    }

    /// <summary>只更新推荐答案(AI Practice From Tech 编辑写回用)。</summary>
    public void SetBetterAnswer(string? betterAnswer)
    {
        BetterAnswer = string.IsNullOrWhiteSpace(betterAnswer) ? null : betterAnswer;
        Touch();
    }

    /// <summary>只更新题目(AI Practice From Tech 重命名写回用)。</summary>
    public void SetQuestion(string? question)
    {
        Question = string.IsNullOrWhiteSpace(question) ? "" : question;
        Touch();
    }

    /// <summary>只更新标题(左侧列表名,AI Practice From Tech 重命名写回用)。</summary>
    public void SetTitle(string? title)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "" : title;
        Touch();
    }

    public void UpdateDetails(string title, string topic, string? subTopic, string question,
        int difficulty, int importance, string? tagsJson, string? conceptExplanation,
        string? myAnswer, string? betterAnswer, string? keyPointsJson, string? commonMistakesJson,
        string? followUpsJson, string? sourcesJson = null)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("知识点标题不能为空", nameof(title));
        Title = title.Trim();
        Topic = topic.Trim();
        SubTopic = string.IsNullOrWhiteSpace(subTopic) ? null : subTopic.Trim();
        Question = question;
        Difficulty = Clamp(difficulty);
        Importance = Clamp(importance);
        TagsJson = tagsJson;
        ConceptExplanation = conceptExplanation;
        MyAnswer = myAnswer;
        BetterAnswer = betterAnswer;
        KeyPointsJson = keyPointsJson;
        CommonMistakesJson = commonMistakesJson;
        FollowUpsJson = followUpsJson;
        if (sourcesJson is not null) SourcesJson = sourcesJson;
        Touch();
    }

    /// <summary>设置多来源(JSON 数组)。传 null 则清空。同步更新单来源字段为首个来源(兼容老读法)。</summary>
    public void SetSources(string? sourcesJson)
    {
        SourcesJson = sourcesJson;
        Touch();
    }

    /// <summary>
    /// 调整掌握度。掌握度不是"随便改个状态",而是有方向的:
    /// 提升到 Mastered 会 RaiseDomainEvent → 由 Publisher 转成 KnowledgeLevelChanged 集成事件,
    /// 让 Analytics 服务刷新能力雷达图。
    /// 「晋升记录本身也是数据」:前端据此画"我什么时候征服了这道题"的时间线。
    /// </summary>
    public void PromoteMastery(MasteryLevel level)
    {
        var previous = Mastery;
        if (previous == level) return;
        Mastery = level;

        // 掌握度提升意味着"记得牢了" → 让间隔重复跟着放宽;下调则收紧,尽快重刷。
        if (level is MasteryLevel.Familiar or MasteryLevel.Mastered)
        {
            EasinessFactor = Math.Min(3.0, Math.Round(EasinessFactor + 0.1, 2));
        }
        else if (level is MasteryLevel.NeedsReview or MasteryLevel.New)
        {
            EasinessFactor = Math.Max(1.3, Math.Round(EasinessFactor - 0.2, 2));
            RepetitionStreak = 0;
        }

        RaiseDomainEvent(new KnowledgeMasteryChangedDomainEvent(Id, (int)previous, (int)level));
        Touch();
    }

    /// <summary>
    /// 记录一次复习 —— 本聚合最核心的方法:写入复习流水 + 用 SM-2 简化版重算下次复习时间。
    ///
    /// 算法(简化版 SM-2,SuperMemo 2):
    ///   q 由复习结果映射:Again=1 / Hard=3 / Good=4 / Easy=5
    ///   EF' = EF + (0.1 - (5-q)*(0.08 + (5-q)*0.02))   下限 1.3
    ///   q < 3  → n = 0,间隔 = 1 天(答错,重新开始爬)
    ///   q >= 3 → n += 1
    ///            n = 1 → 1 天
    ///            n = 2 → 6 天
    ///            n > 2 → round(上次间隔 * EF')
    /// 为什么用 SM-2 而不是"固定 3 天后复习":遗忘曲线是个指数衰减,固定间隔要么太密(浪费时间)
    /// 要么太疏(该忘的忘了)。SM-2 让"记得牢的题"间隔指数式拉长、"记不住的题"立刻回到 1 天。
    ///
    /// 注意 NextReviewAt 用「上次复习时间 + 间隔」而不是「现在 + 间隔」——
    /// 这样补录/迟到的复习不会把整条曲线往后顺延(你已经欠了 5 天,应该今天补,而不是从今天重新算 1 天)。
    /// </summary>
    public KnowledgeReviewLog RecordReview(ReviewResult result, int? confidenceBefore = null,
        int? confidenceAfter = null, string? note = null, int? durationSeconds = null,
        DateTimeOffset? reviewedAt = null)
    {
        // 票91:复习内改级(Mastered→NeedsReview / Learning→Familiar)此前直接改字段不发事件,
        // Analytics 台账无从迁移。先记改级前等级,方法末尾真变级时才 Raise(未变级不发,防重复)。
        var masteryBefore = Mastery;
        var at = reviewedAt ?? DateTimeOffset.UtcNow;
        var log = new KnowledgeReviewLog(Id, result, confidenceBefore, confidenceAfter, note, durationSeconds, at);
        _reviewLogs.Add(log);

        ReviewCount++;
        LastReviewedAt = at;

        var q = result switch
        {
            ReviewResult.Again => 1,
            ReviewResult.Hard => 3,
            ReviewResult.Good => 4,
            ReviewResult.Easy => 5,
            _ => 3
        };

        // EF 下限 1.3:再差也不能低于它,否则间隔会退化到"天天复习同一题",反而打击坚持度。
        EasinessFactor = Math.Max(1.3, Math.Round(
            EasinessFactor + (0.1 - (5 - q) * (0.08 + (5 - q) * 0.02)), 2));

        var previousIntervalDays = LastIntervalDays ?? 0;

        if (q < 3)
        {
            RepetitionStreak = 0;
            NextReviewAt = at.AddDays(1);
            LastIntervalDays = 1;
            // 答错 → 掌握度不该还挂在 Mastered 上;降到 NeedsReview,让它在列表里被标红催复习。
            if (Mastery == MasteryLevel.Mastered) Mastery = MasteryLevel.NeedsReview;
        }
        else
        {
            RepetitionStreak++;
            var intervalDays = RepetitionStreak switch
            {
                1 => 1,
                2 => 6,
                _ => (int)Math.Round(Math.Max(previousIntervalDays, 1) * EasinessFactor)
            };
            intervalDays = Math.Min(intervalDays, 365); // 封顶一年,避免"答得太好"直接排到三年后
            NextReviewAt = at.AddDays(intervalDays);
            LastIntervalDays = intervalDays;

            // 连续答对 3 次以上且从没晋升过 → 自动升到 Familiar(减少手工维护负担)
            if (RepetitionStreak >= 3 && Mastery == MasteryLevel.Learning)
                Mastery = MasteryLevel.Familiar;
        }

        // 票91:复习导致真变级 → 汇入既有掌握度变化领域事件(发布器转 KnowledgeLevelChanged,
        // 消费侧按台账迁移桶);等级没变则不发,避免每次复习都惊扰投影。
        if (Mastery != masteryBefore)
            RaiseDomainEvent(new KnowledgeMasteryChangedDomainEvent(Id, (int)masteryBefore, (int)Mastery));

        Touch();
        return log;
    }

    /// <summary>
    /// 软删除(票91 覆盖基类同名方法):删除前等级/主题要随删除事件带给 Analytics,
    /// 消费侧台账才能把这条移出分布。事件只在「未删→已删」的真迁移时 Raise 一次,
    /// 重复删除不重复发(防消费侧双减)。删除本身不改 Mastery,发布器回查即得原等级。
    /// </summary>
    public new void MarkDeleted()
    {
        var wasDeleted = IsDeleted;
        base.MarkDeleted();
        if (!wasDeleted)
            RaiseDomainEvent(new KnowledgeItemDeletedDomainEvent(Id, (int)Mastery));
    }

    /// <summary>
    /// 恢复(票91 覆盖基类同名方法):删除的逆操作 —— 条目回到真源集合,
    /// 须以创建事件让台账重新计入(消费侧对无台账条目即 Total+1)。
    /// 只在「已删→恢复」真迁移时 Raise;对未删条目调用是 no-op,不发。
    /// </summary>
    public new void Restore()
    {
        var wasDeleted = IsDeleted;
        base.Restore();
        if (wasDeleted)
            RaiseDomainEvent(new KnowledgeItemCreatedDomainEvent(Id));
    }

    /// <summary>当前所处间隔(天),SM-2 的"上一次间隔"输入。不落库到公开字段之外,仅供算法自身使用。</summary>
    public int? LastIntervalDays { get; private set; }

    /// <summary>加知识关联(知识图谱)。重复关联同一类型会被忽略,避免前端重复点击造出脏边。</summary>
    public KnowledgeRelation AttachRelation(Guid relatedItemId, KnowledgeRelationType relationType, string? note = null)
    {
        if (relatedItemId == Id) throw new InvalidOperationException("知识点不能关联自己");
        var existing = _relations.FirstOrDefault(r => r.RelatedItemId == relatedItemId && r.RelationType == relationType);
        if (existing is not null) return existing;

        var relation = new KnowledgeRelation(Id, relatedItemId, relationType, note);
        _relations.Add(relation);
        Touch();
        return relation;
    }

    /// <summary>
    /// 关联到实战机经条目:把"这题是我在哪一场、哪家公司、第几轮被问住的"钉死,
    /// 复习时能回忆现场,也能反查回去。
    /// roundNo/roundStage/applicationId 可后补 —— 先导入题目、后补轮次信息是常见路径,
    /// 所以它们只在传入非空值时覆盖已有值,不会被空值抹掉。
    /// </summary>
    public void LinkToInterview(Guid entryId, string? companyName = null, DateOnly? date = null,
        int? roundNo = null, string? roundStage = null, Guid? applicationId = null)
    {
        SourceInterviewEntryId = entryId;
        if (!string.IsNullOrWhiteSpace(companyName)) SourceCompanyName = companyName;
        if (date is not null) SourceDate = date;
        if (roundNo is not null) SourceRoundNo = roundNo;
        if (!string.IsNullOrWhiteSpace(roundStage)) SourceRoundStage = roundStage;
        if (applicationId is not null) SourceJobApplicationId = applicationId;
        Source = KnowledgeSource.FromInterview;
        Touch();
    }

    /// <summary>追加一条出处引用(MS Learn / RFC / 官方文档)。去重:同 URL 只留一条。</summary>
    public void AddReference(string url, string? title = null, string? kind = null)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("引用地址不能为空", nameof(url));

        var list = KnowledgeJson.ParseReferenceList(ReferencesJson).ToList();
        if (list.Any(r => string.Equals(r.Url, url.Trim(), StringComparison.OrdinalIgnoreCase))) return;

        list.Add(new KnowledgeReference(url.Trim(), title, kind));
        ReferencesJson = KnowledgeJson.Serialize(list);
        Touch();
    }

    private static int Clamp(int value) => Math.Clamp(value, 1, 5);
}

/// <summary>
/// 复习流水。独立实体而不是塞进聚合根的字符串:
/// 因为要按时间画进步曲线、要统计"这次比上次自信了多少",这些都需要结构化行。
/// </summary>
public sealed class KnowledgeReviewLog : Entity
{
    private KnowledgeReviewLog() { }

    internal KnowledgeReviewLog(Guid itemId, ReviewResult result, int? confidenceBefore,
        int? confidenceAfter, string? note, int? durationSeconds, DateTimeOffset reviewedAt)
    {
        ItemId = itemId;
        Result = result;
        ConfidenceBefore = confidenceBefore;
        ConfidenceAfter = confidenceAfter;
        Note = note;
        DurationSeconds = durationSeconds;
        ReviewedAt = reviewedAt;
    }

    public Guid ItemId { get; private set; }
    public DateTimeOffset ReviewedAt { get; private set; }
    public ReviewResult Result { get; private set; }
    /// <summary>复习前的自信度(1-5),和 After 对比能看出"我以为我会了,其实没有"。</summary>
    public int? ConfidenceBefore { get; private set; }
    public int? ConfidenceAfter { get; private set; }
    public string? Note { get; private set; }
    public int? DurationSeconds { get; private set; }
}

/// <summary>知识点之间的关系 —— 支撑知识图谱(前端可画"学 A 之前先学 B")。</summary>
public sealed class KnowledgeRelation : Entity
{
    private KnowledgeRelation() { }

    internal KnowledgeRelation(Guid itemId, Guid relatedItemId, KnowledgeRelationType relationType, string? note)
    {
        ItemId = itemId;
        RelatedItemId = relatedItemId;
        RelationType = relationType;
        Note = note;
    }

    public Guid ItemId { get; private set; }
    public Guid RelatedItemId { get; private set; }
    public KnowledgeRelationType RelationType { get; private set; }
    public string? Note { get; private set; }
}

public enum MasteryLevel
{
    /// <summary>未学 —— 知道有这题,但没真正学过。</summary>
    New = 0,
    /// <summary>在学 —— 看过了,讲不利索。</summary>
    Learning = 1,
    /// <summary>熟悉 —— 能讲清楚,但还需要偶尔复习。</summary>
    Familiar = 2,
    /// <summary>已掌握 —— 能主动讲、能接追问。</summary>
    Mastered = 3,
    /// <summary>需重刷 —— 复习时答错了,降级回来。</summary>
    NeedsReview = 4
}

public enum KnowledgeSource
{
    /// <summary>我自己提供的技术问题。</summary>
    Personal = 0,
    /// <summary>实战机经里出现过的题(尤其是我没答好的)。</summary>
    FromInterview = 1,
    /// <summary>AI 实战模拟中生成或暴露出来的题。</summary>
    AiGenerated = 2,
    /// <summary>批量导入。</summary>
    Imported = 3
}

public enum ReviewResult
{
    Again = 0,
    Hard = 1,
    Good = 2,
    Easy = 3
}

public enum KnowledgeRelationType
{
    /// <summary>前置知识:学 B 之前得先会 A。</summary>
    Prerequisite = 0,
    /// <summary>对比关系:常被放在一起问、容易混(如四个 map 操作符)。</summary>
    Compare = 1,
    /// <summary>延伸:同一主线上的深入(如 EF Core → N+1 诊断)。</summary>
    Extends = 2
}

/// <summary>
/// 领域事件:掌握度变化。
/// 领域事件 = 服务内部同步语义;集成事件(KnowledgeLevelChanged)才是跨服务契约。
/// 这里刻意只带"变了什么",不带业务含义,翻译成本交给 Publisher。
/// </summary>
public sealed record KnowledgeMasteryChangedDomainEvent(
    Guid KnowledgeItemId,
    int PreviousLevel,
    int NewLevel) : DomainEventBase;

/// <summary>
/// 领域事件:条目进入真源集合(新建,或删除后恢复)(票91)。
/// 发布器回查本体后发 KnowledgeLevelChanged(以保存后的最终等级为准)——
/// 导入路径「先建后 PromoteMastery」的两条事件在消费侧台账上同桶汇合,不重复计 Total。
/// </summary>
public sealed record KnowledgeItemCreatedDomainEvent(
    Guid KnowledgeItemId) : DomainEventBase;

/// <summary>
/// 领域事件:条目被软删除(票91)。PreviousLevel = 删除前 Mastery 枚举 int,
/// 与 KnowledgeLevelChanged 的 Level 同语义(字符串由发布器回查本体补齐)。
/// </summary>
public sealed record KnowledgeItemDeletedDomainEvent(
    Guid KnowledgeItemId,
    int PreviousLevel) : DomainEventBase;
