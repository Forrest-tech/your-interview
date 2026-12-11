namespace YourInterview.SharedContracts.Events;

/// <summary>
/// S08 账号删除:宽限期结束(或管理员触发后到期)→ Identity 广播,各服务清理该用户的行与文件。
/// 所有服务都消费。幂等:重复投递时,已清空的服务回 0/0 并再次确认。
/// </summary>
public sealed record UserDataPurgeRequested(Guid UserId, DateTimeOffset RequestedAt) : IntegrationEvent;

/// <summary>
/// S08:某服务完成该用户数据清理后回报 Identity。Identity 收齐全部服务的确认后才硬删用户行。
/// Service 取值:jobs / interviews / knowledge / assessment / analytics / aigateway / worker。
/// </summary>
public sealed record UserDataPurged(Guid UserId, string Service, int RowsDeleted, int FilesDeleted) : IntegrationEvent;

/// <summary>
/// S08:Interviews 在回报前发布,携带该用户全部面试条目 Id,供 Analysis.Worker 清理其工作目录(scratch)。
/// EntryIds 可为空列表(用户无面试条目时仍发布,Worker 据此确认)。
/// </summary>
public sealed record InterviewEntriesPurged(Guid UserId, IReadOnlyList<Guid> EntryIds) : IntegrationEvent;

/// <summary>S08 删除相关的服务名常量,供各服务与 Identity 对齐 user_purge_status 的主键。</summary>
public static class PurgeServices
{
    public const string Jobs = "jobs";
    public const string Interviews = "interviews";
    public const string Knowledge = "knowledge";
    public const string Assessment = "assessment";
    public const string Analytics = "analytics";
    public const string AiGateway = "aigateway";
    public const string Worker = "worker";

    /// <summary>必须全部确认后 Identity 才硬删用户行。</summary>
    public static readonly IReadOnlyList<string> All =
        [Jobs, Interviews, Knowledge, Assessment, Analytics, AiGateway, Worker];
}
