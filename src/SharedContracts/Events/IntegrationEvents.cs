namespace YourInterview.SharedContracts.Events;

/// <summary>Interview 服务:录音/文本上传完成 → 触发异步分析管线。</summary>
public sealed record InterviewRecordingUploaded(
    Guid InterviewSessionId,
    Guid CompanyId,
    Guid UserId,
    Guid AssetId,
    string FileName,
    string StoragePath,
    string ContentType,
    long SizeBytes,
    string? Language = "en-US"
) : IntegrationEvent;

/// <summary>
/// Interviews:面试条目分析结果落库(ApplyAnalysis)→ Analytics 刷新雷达(interview 来源)。
/// S21 起由 Interviews 发布(原契约无发布者、Worker 另有一条 HTTP 回写死路径,已删除)。
/// 六维均可空:未测量的维度为 null,消费端跳过而不是记 0。
/// SentenceIntegrity 由分析回写透传(手动回写未带时为 null)。
/// </summary>
public sealed record InterviewAnalysisCompleted(
    Guid InterviewEntryId,
    Guid UserId,
    int? Pronunciation,
    int? Fluency,
    int? SentenceIntegrity,
    int? Structure,
    int? TechnicalDepth,
    int? Relevance,
    DateTimeOffset AnalysedAt
) : IntegrationEvent;

/// <summary>
/// Assessment:模拟问答的一道题完成评分 → Analytics 刷新雷达(mock 来源)。
/// AnswerMode:text | voice。text(打字作答)时发音/流利度不做口语测量,
/// 消费端跳过口语维度(见 Analytics MockAnswerScoredConsumer)。
/// S21 之前的模拟评分一律以 text 发布(当时尚无语音作答路径)。
/// </summary>
public sealed record MockAnswerScored(
    Guid UserId,
    Guid SessionId,
    Guid QuestionId,
    string AnswerMode,
    int? Pronunciation,
    int? Fluency,
    int? SentenceIntegrity,
    int? Structure,
    int? TechnicalDepth,
    int? Relevance,
    DateTimeOffset ScoredAt
) : IntegrationEvent;

/// <summary>
/// Assessment:练习录音的发音评分落库 → Analytics 刷新雷达(practice 来源)。
/// Pronunciation = PronScore ?? AccuracyScore(四舍五入取整),Fluency = FluencyScore。
/// </summary>
public sealed record PracticeTakeScored(
    Guid UserId,
    Guid RecordingId,
    int? Pronunciation,
    int? Fluency,
    DateTimeOffset ScoredAt
) : IntegrationEvent;

/// <summary>Analysis.Worker:分析失败 → 记录原因,允许重试。</summary>
public sealed record InterviewAnalysisFailed(
    Guid InterviewSessionId,
    Guid AssetId,
    Guid UserId,
    string Reason
) : IntegrationEvent;

/// <summary>JobTracker:投递状态流转 → 通知 Analytics 刷新读模型。</summary>
public sealed record JobApplicationStatusChanged(
    Guid ApplicationId,
    Guid UserId,
    Guid CompanyId,
    string FromStatus,
    string ToStatus
) : IntegrationEvent;

/// <summary>
/// JobTracker:邀请登记(状态进入面试 / 新增面试轮次)→
/// Interviews 收到后自动创建 Playbook 条目草稿(M1.4)。
/// 面试一确认,用户在实战机经里就有现成的条目等着挂录音,不用再手填公司岗位。
///
/// RoundNo 约定(S11):
///   · RoundNo = 0 —— 申请被直接切到「面试中」(看板拖拽/状态菜单/回填),没有轮次细节。
///     消费者只保证该申请存在唯一条目,不建轮次。
///   · RoundNo ≥ 1 —— 登记了具体一轮(智能粘贴/新增轮次)。消费者在已有条目上补这一轮
///     (同序号已存在则不重复建),不新建第二条条目。
///   Interviews 以 (UserId, ApplicationId) 找条目,与 RoundNo 无关。
/// </summary>
public sealed record InterviewInviteRecorded(
    Guid ApplicationId,
    Guid UserId,
    Guid CompanyId,
    string CompanyName,
    string Role,
    string? JdSummary,
    int RoundNo,
    string? Stage,
    DateOnly? InterviewDate,
    string? Format,
    string? Interviewers,
    string? Notes = null // 智能粘贴一键关联的邀请备注(可选;其他生产者不传即 null)
) : IntegrationEvent;

/// <summary>
/// Interviews:轮次提醒到期(S15)→ Identity 按用户偏好发提醒邮件。
/// 由 ReminderDueDispatcher 每个提醒仅发布一次(EmailDispatchedAt 收口);
/// 消费端以 ReminderId 作幂等键(reminder:{ReminderId}),重投不重发。
/// StartsAtUtc 为开场时刻(UTC);TimeZone 为轮次时区(IANA,回落 UTC),
/// 消费端按用户偏好时区展示本地时间。
/// </summary>
public sealed record RoundReminderDue(
    Guid ReminderId,
    Guid UserId,
    Guid EntryId,
    Guid RoundId,
    string Kind,
    DateTimeOffset StartsAtUtc,
    string TimeZone,
    string Company,
    string Role,
    string Stage,
    string? MeetingLink
) : IntegrationEvent;

/// <summary>
/// 轮次结果的结构化契约(REQ-02+ARC-07,票04)。
/// 值域与 Interviews 的 InterviewRoundOutcome 逐值对齐(同名同序),
/// 两侧在各自边界做显式映射:Interviews 发布端由轮次枚举直接映射填充;
/// Jobs 消费端映射到 Jobs 的 RoundOutcome(Rejected → Failed)。
/// 禁止任何一端再用自由文本关键词猜测结果 —— 关键词回落只允许存在于
/// Jobs 侧单一 adapter,且只服务无枚举的旧事件(见 Jobs EventConsumers)。
/// </summary>
public enum InterviewOutcome
{
    Pending = 0,
    Passed = 1,
    Rejected = 2,
    Ghosted = 3,
    Cancelled = 4,
    NoShow = 5
}

/// <summary>
/// Interviews:用户在条目上登记了面试结果(通过/被拒/…)→
/// Jobs 回写对应轮次的 Outcome;被拒时申请自动转 Rejected(M1.5)。
/// Result 是用户原话(自由文本),仅作展示/日志;结构化结果走 Outcome(票04 起)。
/// Outcome 为 null = 契约升级前发出的旧事件(或发布端无结构化事实源),
/// 消费端按旧事件回落路径处理。
/// </summary>
public sealed record InterviewOutcomeRecorded(
    Guid ApplicationId,
    Guid EntryId,
    Guid UserId,
    int RoundNo,
    string Result,
    InterviewOutcome? Outcome = null
) : IntegrationEvent;

/// <summary>
/// Interviews:轮次排期落库(新建带日期/改期/清空日期/删轮次)→
/// Jobs 同步对应轮次投影的排期,并在投递尚处 Saved/Applied/Screen 且该轮
/// 未出结果时沿状态机推进到 Interview(票114 REQ-02 残余 / CONF-DASH-1:
/// interviewed 按 Jobs 投递状态计数,排期不回写则 Dashboard Upcoming
/// 有轮次而计数为 0,同屏矛盾)。
/// ScheduledDate = null 专表「排期撤销」(改期清空或删轮次):Jobs 只清
/// 投影日期,不回退投递状态(状态机无 Interview→Applied 合法路径,
/// 「曾进入面试阶段」是历史事实)。
/// 发布纪律:仅当条目已关联投递且轮次 ScheduledDate 实际变化时才发
/// (日期未变的保存不发,票91 计数纪律)。
/// </summary>
public sealed record InterviewRoundScheduled(
    Guid ApplicationId,
    Guid EntryId,
    Guid UserId,
    int RoundNo,
    string? Stage,
    DateOnly? ScheduledDate
) : IntegrationEvent;

/// <summary>Identity:新用户注册 → 初始化该用户的默认工作区(默认知识库、默认管道列)。</summary>
public sealed record UserRegistered(Guid UserId, string Email, string DisplayName) : IntegrationEvent;

/// <summary>Interviews 服务:材料转写完成 → 请求 Analysis.Worker 开跑六维分析。</summary>
public sealed record InterviewAnalysisRequested(
    Guid InterviewEntryId,
    Guid AssetId,
    Guid UserId,
    string? StoragePath,
    string? TranscriptText
) : IntegrationEvent;

/// <summary>
/// Interviews 服务:某轮的逐题 AI 复盘完成(S20 自动复盘)→ 把答得弱的技术题作为「待确认建议」交给 Knowledge。
/// 只含技术题(Technical / SystemDesign / Coding)且 relevance / depth / expression 任一低于 60 的题。
/// 分数口径为 0-100(AI 复盘原始 0-10 分 ×10)。Knowledge 按 (UserId, 指纹, RoundId) 幂等入库,不直接建卡。
/// 不含候选人原话、不含 Gmail 消息 id;SuggestedAnswer 为 AI 标准答案。
/// </summary>
public sealed record WeakQuestionsIdentified(
    Guid UserId,
    Guid EntryId,
    Guid RoundId,
    string? Company,
    int RoundNo,
    string? RoundStage,
    DateOnly? Date,
    Guid? ApplicationId,
    IReadOnlyList<WeakQuestion> Questions
) : IntegrationEvent;

/// <summary>WeakQuestionsIdentified 的单题负载。Type 为题目分类(QuestionCategory 枚举名)。</summary>
public sealed record WeakQuestion(
    string Text,
    string? SuggestedAnswer,
    int Relevance,
    int Depth,
    int Expression,
    string Type
);

/// <summary>Knowledge 服务:知识点掌握度变化(int 等级版,给 Analytics 用)。</summary>
public sealed record KnowledgeLevelChanged(
    Guid KnowledgeItemId,
    Guid UserId,
    string Topic,
    string Mastery,
    int Level
) : IntegrationEvent;

/// <summary>
/// Knowledge 服务:知识点条目被删除(票91)→ Analytics 把该条目移出掌握度分布台账。
/// 为什么不复用 KnowledgeLevelChanged:它没有「移除」语义,消费者无法区分
/// 「等级变成 X」与「条目已不存在」。本契约带足台账迁移所需信息:
/// 条目 id / 用户 / 原主题 / 原等级(Mastery 字符串 + Level 枚举 int 双载,
/// 与 KnowledgeLevelChanged 及 Analytics MasteryLevelMapping 同口径:字符串优先、int 回落)。
/// </summary>
public sealed record KnowledgeItemDeleted(
    Guid KnowledgeItemId,
    Guid UserId,
    string Topic,
    string Mastery,
    int Level
) : IntegrationEvent;
