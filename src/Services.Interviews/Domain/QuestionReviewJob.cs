using System.Linq.Expressions;
using YourInterview.BuildingBlocks.Domain;

namespace YourInterview.Services.Interviews.Domain;

/// <summary>
/// 逐题自动复盘任务状态机(S20):Pending → Succeeded / Dead。
///   · Pending:分析回写后、本轮尚未复盘且用户配置了 LLM 凭据时入队;
///   · Succeeded:抽题(若无)+ 逐题复盘完成,并已发布 WeakQuestionsIdentified(或无弱题可发);
///   · Dead:失败次数耗尽(指数退避 1m→2m→4m→8m 封顶,共 MaxAttempts 次),留痕待人工/下次分析重排。
/// 不变量:同一轮次只复盘一次 —— 入队前检查该轮是否已有 Pending/Succeeded 任务。
/// </summary>
public enum QuestionReviewJobStatus
{
    Pending,
    Succeeded,
    Dead
}

public sealed class QuestionReviewJob : Entity
{
    private QuestionReviewJob() { }

    public QuestionReviewJob(Guid userId, Guid entryId, Guid roundId, DateTimeOffset now)
    {
        UserId = userId;
        EntryId = entryId;
        RoundId = roundId;
        Status = QuestionReviewJobStatus.Pending;
        Attempts = 0;
        MaxAttempts = 5;
        CreatedAt = now;
    }

    public Guid UserId { get; private set; }
    public Guid EntryId { get; private set; }
    public Guid RoundId { get; private set; }
    public QuestionReviewJobStatus Status { get; private set; }

    /// <summary>已尝试次数(成功或失败都计一次)。</summary>
    public int Attempts { get; private set; }
    public int MaxAttempts { get; private set; }

    /// <summary>下次可执行时间(退避)。为空 = 立即可执行。</summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>
    /// 执行租约(跨副本互斥):认领时写入 LockedBy / LockedUntil,执行结束(成功或失败)清空。
    /// 租约过期(LockedUntil &lt;= now)视为持有者已崩溃,可被其它副本重新认领。
    /// </summary>
    public string? LockedBy { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }

    /// <summary>可查询形式(进 Where 用);计算属性不可翻译。</summary>
    public static readonly Expression<Func<QuestionReviewJob, bool>> IsPendingFilter =
        j => j.Status == QuestionReviewJobStatus.Pending;

    /// <summary>退避时长:第 n 次失败后等待 min(2^(n-1), 8) 分钟。</summary>
    public static TimeSpan BackoffAfter(int failedAttempts)
        => TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Max(0, failedAttempts - 1)), 8));

    /// <summary>执行成功 → 关单(幂等)。</summary>
    public void MarkSucceeded(DateTimeOffset now)
    {
        if (Status != QuestionReviewJobStatus.Pending) return;
        Status = QuestionReviewJobStatus.Succeeded;
        Attempts++;
        LastError = null;
        NextAttemptAt = null;
        CompletedAt = now;
        ReleaseLease();
    }

    /// <summary>执行失败 → 记原因并退避;次数耗尽判 Dead。</summary>
    public void MarkAttemptFailed(string error, DateTimeOffset now)
    {
        if (Status != QuestionReviewJobStatus.Pending) return;
        Attempts++;
        LastError = error.Length > 2000 ? error[..2000] : error;
        if (Attempts >= MaxAttempts)
        {
            Status = QuestionReviewJobStatus.Dead;
            NextAttemptAt = null;
            CompletedAt = now;
        }
        else
        {
            NextAttemptAt = now + BackoffAfter(Attempts);
        }
        ReleaseLease();
    }

    /// <summary>释放执行租约(由终态迁移调用)。</summary>
    private void ReleaseLease()
    {
        LockedBy = null;
        LockedUntil = null;
    }
}
