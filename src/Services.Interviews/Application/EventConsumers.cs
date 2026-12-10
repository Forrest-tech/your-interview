using MassTransit;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Interviews.Application;

/// <summary>
/// 邀请登记 → 自动建 Playbook 条目草稿(M1.4),S11 起改为「每申请一条」。
///
/// Tracker 里"要面试了"的那一刻,实战机经就该有一个等着装录音的条目:
/// 公司、岗位、轮次、时间、形式都从 Tracker 带过来 ——
/// 用户面试完直接传录音开转写,不用再手建条目、手填信息。
///
/// S11 规则(与 InterviewInviteRecorded 的 RoundNo 约定一致):
///   1. 条目按 (UserId, JobApplicationId) 查找 —— 同一申请永远只留一条;历史重复时取最新建的一条(与单条反查口径一致)。
///      没有才新建;新建时 RoundNo=0 不建轮次,RoundNo≥1 建第 RoundNo 轮。
///   2. RoundNo ≥ 1 时,若条目上没有序号为 RoundNo 的轮次则补建这一轮(轮次序号 = RoundNo);
///      已存在则不重复建 —— 重放事件、两次推进不会产生重复轮次。
///   3. 草稿期只补空字段、不覆盖用户已填内容;已推进的条目(转写/分析中或已完成)
///      仍可接收新一轮(轮次是结构化事实),但不改它的基本信息。
/// </summary>
public sealed class InterviewInviteRecordedConsumer(
    InterviewsDbContext db,
    ILogger<InterviewInviteRecordedConsumer> logger) : IConsumer<InterviewInviteRecorded>
{
    public Task Consume(ConsumeContext<InterviewInviteRecorded> context)
        => ApplyAsync(db, logger, context.Message, context.CancellationToken);

    /// <summary>
    /// 消费逻辑本体(静态,便于不借助 MassTransit ConsumeContext 直接测试)。
    /// Notes:智能粘贴一键关联的邀请备注,写入对应轮次的 Notes(空白视为无)。
    /// </summary>
    public static async Task ApplyAsync(InterviewsDbContext db, ILogger logger,
        InterviewInviteRecorded e, CancellationToken ct)
    {
        var notes = string.IsNullOrWhiteSpace(e.Notes) ? null : e.Notes.Trim();
        var stage = string.IsNullOrWhiteSpace(e.Stage) ? null : e.Stage.Trim();

        // COD-01:消费者无 HTTP 上下文 —— IgnoreQueryFilters 后以事件 UserId 显式收口归属
        var entry = await db.Entries.IgnoreQueryFilters().Include(x => x.Rounds)
            .Where(x => x.JobApplicationId == e.ApplicationId && x.UserId == e.UserId && !x.IsDeleted)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (entry is null)
        {
            entry = new InterviewEntry(e.CompanyId, e.CompanyName, e.Role, e.ApplicationId, userId: e.UserId);
            entry.UpdateBasicInfo(e.CompanyName, e.Role, null, null, e.JdSummary,
                Math.Max(1, e.RoundNo), e.InterviewDate, e.Format, e.Interviewers, null, null, null);
            db.Entries.Add(entry);
            logger.LogInformation("邀请登记自动建稿:{Company} · {Role} 第 {Round} 轮(申请 {AppId})",
                e.CompanyName, e.Role, e.RoundNo, e.ApplicationId);
        }
        else if (entry.Status == InterviewStatus.Draft)
        {
            // 草稿期的重复邀请:补空不覆盖(用户填过的内容保留)
            entry.UpdateBasicInfo(entry.CompanyName, entry.Role, entry.CompanyProfile,
                entry.JdText,
                entry.JdSummary ?? e.JdSummary,
                entry.RoundNo,
                entry.InterviewDate ?? e.InterviewDate,
                entry.InterviewFormat ?? e.Format,
                entry.Interviewers ?? e.Interviewers,
                entry.Location, entry.Result, entry.Notes);
            logger.LogInformation("邀请登记补全草稿:{Company} 第 {Round} 轮(申请 {AppId})",
                entry.CompanyName, e.RoundNo, e.ApplicationId);
        }
        else
        {
            logger.LogInformation("申请 {AppId} 条目已推进到 {Status},仅处理轮次(第 {Round} 轮)",
                e.ApplicationId, entry.Status, e.RoundNo);
        }

        // S11:RoundNo=0 只保证条目存在,不建轮次。RoundNo≥1 按序号幂等补建这一轮。
        if (e.RoundNo > 0)
        {
            var target = entry.Rounds.FirstOrDefault(r => r.Order == e.RoundNo);
            if (target is null)
            {
                var round = entry.AddRound(stage ?? "Technical", e.RoundNo);
                entry.UpdateRound(round.Id, round.Stage,
                    e.InterviewDate, e.Interviewers, e.Format, null, round.Outcome, notes, null);
                logger.LogInformation("申请 {AppId} 条目补建第 {Round} 轮", e.ApplicationId, e.RoundNo);
            }
            else if (notes is not null && target.Notes is null)
            {
                // 已有备注不覆盖(用户手填过的 Notes 保留),仅补空
                entry.UpdateRound(target.Id, target.Stage, target.ScheduledDate, target.Interviewers,
                    target.Format, target.Location, target.Outcome, notes, target.Feedback);
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
