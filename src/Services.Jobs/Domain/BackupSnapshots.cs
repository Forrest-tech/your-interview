namespace YourInterview.Services.Jobs.Domain;

// ============================================================================
// S30(part A):Tracker 备份的行快照。
//
// 一份快照 = 一行的全部用户数据(含 Id 与审计时间),既是 GET /api/jobs/backup 的
// 输出形状,也是 POST /api/jobs/backup/restore 的输入形状 —— 同一份文件导出即可
// 原样恢复。快照里**没有 UserId**:归属恒取当前登录用户,文件里写什么都不算数。
// Status / Priority 用枚举名字符串(与库里 HasConversion<string> 同口径),
// 恢复时大小写不敏感解析,认不出 → 400。
// ============================================================================

public sealed record CompanyBackup(
    Guid Id, string Name, string? Website, string? Industry, string? Location,
    string? LogoUrl, string? Notes, bool IsBlacklisted, int? EmployeeCount,
    string? CompanyType, string? Profile, string? ProfileSourcesJson,
    DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);

public sealed record StatusChangeBackup(Guid Id, string Status, string? Note, DateTimeOffset ChangedAt);

public sealed record ApplicationBackup(
    Guid Id, Guid CompanyId, string Role, bool IsArchived,
    string? Location, string? Link, string? Salary, string? WorkMode, string? Source,
    string? JdSummary, string? JdText, string? JdSourceUrl, string? CompanyDescription,
    string? WorkAuthorization, string? JobType, string? Requirements, string? Benefits,
    string? SectionsJson, string Status, string? Priority,
    DateOnly? AppliedDate, DateOnly? Deadline, DateTimeOffset? NextFollowUpAt,
    int? ResumeScore, string? PassRateEstimate, string? MatchKeywords, string? Notes,
    string? PosterName, bool NeedsConnectFirst, string? OutreachMessage,
    DateTimeOffset? OutreachSentAt, string? RejectionReason, int InvitationRoundCount,
    DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt,
    IReadOnlyList<StatusChangeBackup>? History);

public sealed record FavoriteBackup(Guid Id, Guid ApplicationId, DateTimeOffset? CreatedAt);

public sealed record QuestionBackup(
    Guid Id, Guid ApplicationId, string Text, int SortOrder,
    DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);

public sealed record AnswerTemplateBackup(
    Guid Id, string Category, string Question, string Answer, int SortOrder,
    DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);

public sealed record CommunicationBackup(
    Guid Id, Guid ApplicationId, string Type, string? Subject, string Content,
    string? ContactName, string? ContactEmail, DateTimeOffset OccurredAt,
    string? MetaJson, string? HandlingStatus,
    DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);

public sealed record PreferencesBackup(
    int StaleDays, int WeeklyGoal, bool WeeklyGoalSet, IReadOnlyList<Guid>? GhostingDismissed);
