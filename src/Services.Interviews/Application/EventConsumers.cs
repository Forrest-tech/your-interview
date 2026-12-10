using MassTransit;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Interviews.Application;

/// <summary>
/// 邀请登记 → 自动建 Playbook 条目草稿(M1.4)。
///
/// Tracker 里"要面试了"的那一刻,实战机经就该有一个等着装录音的条目:
/// 公司、岗位、轮次、时间、形式都从 Tracker 带过来 ——
/// 用户面试完直接传录音开转写,不用再手建条目、手填信息。
///
/// 幂等键 = (申请 Id, 轮次号):消息至少一次投递、状态来回切换、
/// 先切状态后补轮次 —— 同一轮永远只留一个条目;
/// 已有草稿时只补空字段(用户填过的内容不覆盖);
/// 条目已推进(转写中/已完成)则重放事件不动它。
/// </summary>
public sealed class InterviewInviteRecordedConsumer(
    InterviewsDbContext db,
    ILogger<InterviewInviteRecordedConsumer> logger) : IConsumer<InterviewInviteRecorded>
{
    public Task Consume(ConsumeContext<InterviewInviteRecorded> context)
        => ApplyAsync(db, logger, context.Message, context.CancellationToken);

    /// <summary>
    /// 消费逻辑本体(静态,便于不借助 MassTransit ConsumeContext 直接测试)。
    /// Notes:智能粘贴一键关联的邀请备注,写入新建/补全的轮次 Notes(空白视为无)。
    /// </summary>
    public static async Task ApplyAsync(InterviewsDbContext db, ILogger logger,
        InterviewInviteRecorded e, CancellationToken ct)
    {
        var notes = string.IsNullOrWhiteSpace(e.Notes) ? null : e.Notes.Trim();

        // COD-01:消费者无 HTTP 上下文 —— IgnoreQueryFilters 后以事件 UserId 显式收口归属
        var entry = await db.Entries.IgnoreQueryFilters().Include(x => x.Rounds).FirstOrDefaultAsync(x =>
            x.JobApplicationId == e.ApplicationId && x.RoundNo == e.RoundNo
            && x.UserId == e.UserId && !x.IsDeleted,
            ct);

        if (entry is null)
        {
            entry = new InterviewEntry(e.CompanyId, e.CompanyName, e.Role, e.ApplicationId, userId: e.UserId);
            entry.UpdateBasicInfo(e.CompanyName, e.Role, null, null, e.JdSummary,
                e.RoundNo, e.InterviewDate, e.Format, e.Interviewers, null, null, null);
            // ★ F-03 修复:必须落一个真实 Round 实体 —— 只有 RoundNo 没有轮次实体时,
            //   前端只能合成占位轮次,用户往里存邮件/转写会直接 404(幽灵轮次陷阱)。
            var round = entry.AddRound();
            entry.UpdateRound(round.Id, round.Stage, e.InterviewDate, e.Interviewers,
                e.Format, null, round.Outcome, notes, null);
            db.Entries.Add(entry);
            logger.LogInformation("邀请登记自动建稿:{Company} · {Role} 第 {Round} 轮(申请 {AppId})",
                e.CompanyName, e.Role, e.RoundNo, e.ApplicationId);
        }
        else if (entry.Status == InterviewStatus.Draft)
        {
            // 草稿期的重复邀请(比如先切状态建的裸草稿、后补的轮次细节):补空不覆盖
            entry.UpdateBasicInfo(entry.CompanyName, entry.Role, entry.CompanyProfile,
                entry.JdText,
                entry.JdSummary ?? e.JdSummary,
                entry.RoundNo,
                entry.InterviewDate ?? e.InterviewDate,
                entry.InterviewFormat ?? e.Format,
                entry.Interviewers ?? e.Interviewers,
                entry.Location, entry.Result, entry.Notes);
            // ★ F-03 修复:旧草稿可能只有 RoundNo 没有轮次实体(本修复前建的),补建。
            if (entry.Rounds.Count == 0)
            {
                var round = entry.AddRound();
                entry.UpdateRound(round.Id, round.Stage,
                    entry.InterviewDate ?? e.InterviewDate,
                    entry.Interviewers ?? e.Interviewers,
                    entry.InterviewFormat ?? e.Format, null, round.Outcome, notes, null);
            }
            else if (notes is not null)
            {
                // 备注写入事件所属轮次(Order == RoundNo);该轮不存在则按既有逻辑新建。
                // 已有备注不覆盖(用户手填过的 Notes 保留),仅补空。
                var target = entry.Rounds.FirstOrDefault(r => r.Order == e.RoundNo);
                if (target is null)
                {
                    target = entry.AddRound();
                    entry.UpdateRound(target.Id, target.Stage,
                        entry.InterviewDate ?? e.InterviewDate,
                        entry.Interviewers ?? e.Interviewers,
                        entry.InterviewFormat ?? e.Format, null, target.Outcome, notes, null);
                }
                else if (target.Notes is null)
                {
                    entry.UpdateRound(target.Id, target.Stage, target.ScheduledDate, target.Interviewers,
                        target.Format, target.Location, target.Outcome, notes, target.Feedback);
                }
            }
            logger.LogInformation("邀请登记补全草稿:{Company} 第 {Round} 轮(申请 {AppId})",
                entry.CompanyName, entry.RoundNo, e.ApplicationId);
        }
        else
        {
            // 已推进的条目(转写/分析中或已完成):邀请重放不影响
            logger.LogInformation("申请 {AppId} 第 {Round} 轮条目已推进到 {Status},跳过邀请处理",
                e.ApplicationId, e.RoundNo, entry.Status);
            return;
        }

        await db.SaveChangesAsync(ct);
    }
}
