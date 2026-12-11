using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Ai;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Interviews.Application;

/// <summary>
/// 弱题判定规则(S20)。纯函数,便于单测。
///   · 只有技术题计入建议(Technical / SystemDesign / HonestyBoundary);行为面试、文化、其它 → 不进 Tech Stack;
///   · 相关性 / 深度 / 表达(映射到 Structure 维度)任一低于 60 即为弱题;
///   · AI 复盘原始分为 0-10,统一 ×10 换算到 0-100 后比较。缺失的维度视为不构成弱项(100)。
/// </summary>
public static class WeakQuestionRules
{
    public const int Threshold = 60;

    public sealed record Scores(int Relevance, int Depth, int Expression, string? SuggestedAnswer);

    /// <summary>技术题 = 技术细节 / 系统设计 / 诚实边界(没做过的技术,考的是怎么答)。行为、筛选、闲聊不计入。</summary>
    public static bool IsTechnical(QuestionCategory category)
        => category is QuestionCategory.Technical or QuestionCategory.SystemDesign or QuestionCategory.HonestyBoundary;

    public static bool IsWeak(Scores s)
        => s.Relevance < Threshold || s.Depth < Threshold || s.Expression < Threshold;

    /// <summary>
    /// 从逐题复盘 JSON 读三维分数与标准答案。无复盘或 JSON 损坏 → null(不判定为弱题)。
    /// 复盘结构:{ dims: { relevance: {score}, depth: {score}, expression: {score} }, stdTechnical, stdSpoken }。
    /// </summary>
    public static Scores? ReadScores(string? reviewJson)
    {
        if (string.IsNullOrWhiteSpace(reviewJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(reviewJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("dims", out var dims) || dims.ValueKind != JsonValueKind.Object) return null;

            var relevance = ScoreOf(dims, "relevance");
            var depth = ScoreOf(dims, "depth");
            var expression = ScoreOf(dims, "expression");

            string? suggested = null;
            if (root.TryGetProperty("stdTechnical", out var st) && st.ValueKind == JsonValueKind.String)
                suggested = st.GetString();
            if (string.IsNullOrWhiteSpace(suggested) && root.TryGetProperty("stdSpoken", out var ss)
                && ss.ValueKind == JsonValueKind.String)
                suggested = ss.GetString();

            return new Scores(relevance, depth, expression, string.IsNullOrWhiteSpace(suggested) ? null : suggested);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int ScoreOf(JsonElement dims, string name)
    {
        if (!dims.TryGetProperty(name, out var dim) || dim.ValueKind != JsonValueKind.Object) return 100;
        if (!dim.TryGetProperty("score", out var score) || score.ValueKind != JsonValueKind.Number) return 100;
        var v = Math.Round(score.GetDouble() * 10, MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(v, 0, 100);
    }
}

/// <summary>分析回写后的入队与任务执行(S20)。</summary>
public static class QuestionReviewJobs
{
    /// <summary>
    /// 分析回写时调用:用户有 LLM 凭据才为每个可复盘的轮次入队(同一轮次只入队一次)。
    /// 无凭据、或凭据查询失败(服务令牌未配置等)→ 不入队;分析本身已成功,不因自动复盘失败。
    /// </summary>
    public static async Task EnqueueAfterAnalysisAsync(InterviewsDbContext db, IAiGatewayClient ai,
        InterviewEntry entry, DateTimeOffset now, CancellationToken ct)
    {
        if (entry.Rounds.Count == 0) return;
        if (!await HasLlmKeyAsync(ai, entry.UserId, ct)) return;

        foreach (var round in entry.Rounds)
        {
            var hasQuestions = entry.Questions.Any(q => q.RoundId == round.Id);
            if (!hasQuestions && string.IsNullOrWhiteSpace(GenerateRoundReviewCommandHandler.RoundTranscript(entry, round)))
                continue; // 既无题目也无转写:没有可复盘的内容

            var alreadyQueued = await db.QuestionReviewJobs.AnyAsync(j =>
                j.UserId == entry.UserId && j.RoundId == round.Id
                && (j.Status == QuestionReviewJobStatus.Pending || j.Status == QuestionReviewJobStatus.Succeeded), ct);
            if (alreadyQueued) continue;

            db.QuestionReviewJobs.Add(new QuestionReviewJob(entry.UserId, entry.Id, round.Id, now));
        }
    }

    /// <summary>是否已配置 LLM 凭据(只读 HasKey;密钥明文不落日志、不返回)。</summary>
    public static async Task<bool> HasLlmKeyAsync(IAiGatewayClient ai, Guid userId, CancellationToken ct)
    {
        try
        {
            var credential = await ai.GetCredentialAsync("llm", userId, ct);
            return credential.HasKey;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// 跨副本认领到期任务(S20 · 防重复派发)。
    /// 一个短事务内:SELECT ... FOR UPDATE SKIP LOCKED 锁住本批到期且未被租约占用的 Pending 行 →
    /// 写入 LockedBy / LockedUntil 租约 → 提交。其它副本对已锁行直接跳过,不会等待也不会拿到同一行。
    /// 事务提交后租约仍有效(复盘要多次 LLM 调用,不能把事务一直开着),因此提交后其它副本在租约到期前也不会认领。
    /// 持有者崩溃时租约过期,任务自动可被重新认领(陈旧租约回收)。
    /// </summary>
    public static async Task<List<QuestionReviewJob>> ClaimDueAsync(InterviewsDbContext db, string owner,
        DateTimeOffset now, TimeSpan lease, int batchSize, CancellationToken ct)
    {
        var leaseUntil = now + lease;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" FROM interviews.question_review_jobs
            WHERE "Status" = 'Pending'
              AND ("NextAttemptAt" IS NULL OR "NextAttemptAt" <= {now})
              AND ("LockedUntil" IS NULL OR "LockedUntil" <= {now})
            ORDER BY "CreatedAt"
            LIMIT {batchSize}
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);

        if (ids.Count == 0)
        {
            await tx.CommitAsync(ct);
            return [];
        }

        await db.QuestionReviewJobs
            .Where(j => ids.Contains(j.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.LockedBy, owner)
                .SetProperty(j => j.LockedUntil, leaseUntil), ct);

        var claimed = await db.QuestionReviewJobs
            .Where(j => ids.Contains(j.Id))
            .OrderBy(j => j.CreatedAt)
            .ToListAsync(ct);

        await tx.CommitAsync(ct);
        return claimed;
    }

    /// <summary>
    /// 执行一个复盘任务:(无题则抽题)→ 逐题复盘(purpose = question-review-auto)→ 选弱技术题 → 发布。
    /// 结果写回 job(成功关单 / 失败退避)。不抛业务异常;基础设施异常由调用方记为失败。
    /// </summary>
    public static async Task RunAsync(InterviewsDbContext db, IAiGatewayClient ai, QuestionReviewJob job,
        Func<WeakQuestionsIdentified, CancellationToken, Task> publish, DateTimeOffset now, CancellationToken ct)
    {
        var entry = await ReassignAssetCommandHandler.LoadFull(db, job.EntryId, Guid.Empty, ct, job.UserId);
        var round = entry?.Rounds.FirstOrDefault(r => r.Id == job.RoundId);
        if (entry is null || round is null)
        {
            // 条目或轮次已删除:没有可做的事,关单而不重试
            job.MarkSucceeded(now);
            return;
        }

        if (!entry.Questions.Any(q => q.RoundId == round.Id))
        {
            var extracted = await new ExtractRoundQuestionsCommandHandler(db, ai).Handle(
                new ExtractRoundQuestionsCommand(Guid.Empty, job.EntryId, job.RoundId, job.UserId), ct);
            if (extracted.IsFailure)
            {
                if (extracted.Error.Code == "Extract.NoTranscript")
                {
                    job.MarkSucceeded(now);   // 没有转写就没有可抽的题,不是故障
                    return;
                }
                job.MarkAttemptFailed($"抽题失败:{extracted.Error.Description}", now);
                return;
            }
        }

        var reviewed = await new GenerateRoundReviewCommandHandler(db, ai).Handle(
            new GenerateRoundReviewCommand(Guid.Empty, job.EntryId, job.RoundId, job.UserId, "question-review-auto"), ct);
        if (reviewed.IsFailure)
        {
            if (reviewed.Error.Code == "Review.NoQuestions")
            {
                job.MarkSucceeded(now);
                return;
            }
            job.MarkAttemptFailed($"逐题复盘失败:{reviewed.Error.Description}", now);
            return;
        }

        var weak = await db.Questions.AsNoTracking().IgnoreQueryFilters()
            .Where(q => q.InterviewEntryId == job.EntryId && q.RoundId == job.RoundId)
            .OrderBy(q => q.Sequence)
            .ToListAsync(ct);

        var suggestions = new List<WeakQuestion>();
        foreach (var q in weak)
        {
            if (!WeakQuestionRules.IsTechnical(q.Category)) continue;
            var scores = WeakQuestionRules.ReadScores(q.ReviewJson);
            if (scores is null || !WeakQuestionRules.IsWeak(scores)) continue;
            suggestions.Add(new WeakQuestion(q.QuestionText, scores.SuggestedAnswer,
                scores.Relevance, scores.Depth, scores.Expression, q.Category.ToString()));
        }

        if (suggestions.Count > 0)
        {
            await publish(new WeakQuestionsIdentified(job.UserId, job.EntryId, job.RoundId,
                entry.CompanyName, round.Order, round.Stage, round.ScheduledDate, entry.JobApplicationId,
                suggestions), ct);
        }

        job.MarkSucceeded(now);
    }
}
