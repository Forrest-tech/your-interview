using Microsoft.EntityFrameworkCore;
using System.Runtime.CompilerServices;

namespace YourInterview.Services.Interviews.Infrastructure.Persistence;

/// <summary>
/// S10 数据对账(迁移第 1 步 S10_ReconcileRounds):把 Jobs 投影的面试轮次
/// (jobs.interview_rounds,同一数据库)补写进 Interviews 的轮次表(interviews.rounds),
/// 使 Interviews 成为轮次唯一归属。
///
/// 规则:
/// - 只补"缺失"的轮次:某 Jobs 轮次所属投递恰有一个未删除的 Interviews 条目,
///   且该条目下没有同序号轮次时才插入。
/// - 无条目的投递:跳过并计数(建条目属于 S11 的职责,本步不建)。
///   【决策 Forrest】保持跳过、本步不补建条目:这批轮次待 S11 建好条目后再由对账补写,
///   本步不为此放宽规则。日志里的 "跳过(无条目)" 即这批待 S11 处理的轮次数。
/// - 多个条目的投递:有歧义,跳过并计数,不猜。
/// - 字段映射:Stage(截断到 50)、ScheduledDate、Interviewer→Interviewers、Format、Notes、Feedback;
///   Outcome 的 Failed → Rejected,其余同名直通。
/// - 幂等:唯一索引 (InterviewEntryId, Order) + ON CONFLICT DO NOTHING + NOT EXISTS 三重保证,
///   重复执行不产生新行。
/// - 开关:配置 Migrations:ReconcileJobsRounds=true 时在启动迁移后执行,默认关闭。
/// </summary>
public static class JobsRoundsReconciler
{
    public const string ConfigKey = "Migrations:ReconcileJobsRounds";

    public sealed record ReconcileSummary(
        bool JobsTableFound, long MissingCandidates, long SkippedNoEntry, long SkippedAmbiguous, int Inserted);

    public static async Task<ReconcileSummary> RunAsync(InterviewsDbContext db, ILogger logger,
        CancellationToken ct = default)
    {
        var tableFound = await db.Database
            .SqlQuery<bool>($"SELECT to_regclass('jobs.interview_rounds') IS NOT NULL AS \"Value\"")
            .SingleAsync(ct);
        if (!tableFound)
        {
            logger.LogInformation("S10 对账:未找到 jobs.interview_rounds(Jobs 迁移未执行或已删表),跳过");
            return new ReconcileSummary(false, 0, 0, 0, 0);
        }

        // 缺失轮次(与 Interviews 侧任一未删条目对得上 order 的不算缺失)
        const string missingCte = @"
WITH missing AS (
  SELECT jr.*,
         (SELECT COUNT(*) FROM interviews.entries e
           WHERE e.""JobApplicationId"" = jr.""ApplicationId"" AND NOT e.""IsDeleted"") AS entry_count
  FROM jobs.interview_rounds jr
  WHERE NOT EXISTS (
    SELECT 1 FROM interviews.rounds r
    JOIN interviews.entries e ON e.""Id"" = r.""InterviewEntryId""
    WHERE e.""JobApplicationId"" = jr.""ApplicationId"" AND NOT e.""IsDeleted""
      AND r.""Order"" = jr.""Order""))";

        var missing = await db.Database
            .SqlQuery<long>(Raw(missingCte + " SELECT COUNT(*) AS \"Value\" FROM missing"))
            .SingleAsync(ct);
        var noEntry = await db.Database
            .SqlQuery<long>(Raw(missingCte + " SELECT COUNT(*) AS \"Value\" FROM missing WHERE entry_count = 0"))
            .SingleAsync(ct);
        var ambiguous = await db.Database
            .SqlQuery<long>(Raw(missingCte + " SELECT COUNT(*) AS \"Value\" FROM missing WHERE entry_count > 1"))
            .SingleAsync(ct);

        const string insertSql = @"
INSERT INTO interviews.rounds
  (""Id"", ""InterviewEntryId"", ""Order"", ""Stage"", ""ScheduledDate"", ""Interviewers"", ""Format"", ""Notes"", ""Feedback"", ""Outcome"")
SELECT gen_random_uuid(), e.""Id"", jr.""Order"", LEFT(jr.""Stage"", 50), jr.""ScheduledDate"", jr.""Interviewer"",
       jr.""Format"", jr.""Notes"", jr.""Feedback"",
       CASE WHEN jr.""Outcome"" = 'Failed' THEN 'Rejected' ELSE jr.""Outcome"" END
FROM jobs.interview_rounds jr
JOIN interviews.entries e ON e.""JobApplicationId"" = jr.""ApplicationId"" AND NOT e.""IsDeleted""
WHERE (SELECT COUNT(*) FROM interviews.entries e2
        WHERE e2.""JobApplicationId"" = jr.""ApplicationId"" AND NOT e2.""IsDeleted"") = 1
  AND NOT EXISTS (SELECT 1 FROM interviews.rounds r
        WHERE r.""InterviewEntryId"" = e.""Id"" AND r.""Order"" = jr.""Order"")
ON CONFLICT DO NOTHING";

        var inserted = await db.Database.ExecuteSqlRawAsync(insertSql, ct);

        var summary = new ReconcileSummary(true, missing, noEntry, ambiguous, inserted);
        logger.LogInformation(
            "S10 对账完成:缺失候选 {Missing},插入 {Inserted},跳过(无条目,待 S11 建条目后再补写){NoEntry},跳过(多条目歧义,不猜){Ambiguous}",
            missing, inserted, noEntry, ambiguous);
        return summary;
    }

    // 仅含本类内的常量 SQL 文本(无用户输入、无占位参数),以零参 FormattableString 交给 EF 当原始 SQL 执行。
    private static FormattableString Raw(string sql) => FormattableStringFactory.Create(sql);
}
