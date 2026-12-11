using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Analytics.Domain;
using YourInterview.Services.Analytics.Infrastructure.Persistence;

using Msg = YourInterview.Services.Analytics.Localization.AnalyticsMessages;

namespace YourInterview.Services.Analytics.Application;

// =====================================================================================
//  票34(REQ-18):投影对账与重建
//
//  Analytics 是事件驱动的复制式投影,真源在 Knowledge(条目/掌握度)与 Jobs(状态)。
//  事件覆盖不到的路径(条目新建/删除、复习内直接改级、历史事件丢失)必然产生分叉,
//  本文件提供两个可重演手段:
//   · ReconcileProjectionQuery —— 只读对账:经 Knowledge 既有 API 拉真源,与投影逐项
//     比对,输出差异清单(不写库)。
//   · RebuildProjectionCommand —— 以真源全量重建 Mastery 投影(分布 + 单条目台账 +
//     knowledge 来源 technicalDepth),重复执行结果不变(幂等)。
//
//  对账范围口径:
//   · MasteryBreakdown / AbilitySnapshot(knowledge 来源):真源 = Knowledge 当前条目
//     全集的 (Topic, Mastery) 分布,逐项可比。
//   · PipelineSnapshot:按 analytics-spec 落字口径,它是「状态流转事件逐日增量
//     (累计到达)」,与 Jobs 当前状态计数天然不同口径 —— 不在本对账的可比范围,
//     报告中单列说明,禁止把口径差误判为分叉。
// =====================================================================================

/// <summary>Knowledge 真源的一条条目(对账/重建的最小输入)。</summary>
public sealed record KnowledgeItemTruth(Guid Id, string Topic, string Mastery);

/// <summary>
/// Knowledge 真源读取口。返回 null = 真源不可达/不完整,调用方必须中止且不写库
/// (拿不到真源时「对齐」无从谈起,宁可报失败也不许用半截数据覆写投影)。
/// </summary>
public interface IKnowledgeTruthSource
{
    Task<IReadOnlyList<KnowledgeItemTruth>?> GetItemsAsync(CancellationToken ct);
}

/// <summary>
/// Jobs 投递状态历史的读取口(S22 漏斗重建的真源)。null = 不可达/不完整,调用方必须中止且不写库。
/// 归属由 ownerUserId 显式给出,实现走服务账号令牌(Service 角色)。
/// </summary>
public interface IJobsStatusHistorySource
{
    Task<IReadOnlyList<JobStatusHistoryRow>?> GetStatusHistoryAsync(Guid ownerUserId, CancellationToken ct);
}

/// <summary>按主题聚合后的分布计数(投影侧与真源侧共用同一形状,才能逐项比)。</summary>
public sealed record TopicMasteryCounts(string Topic, int Total, int Mastered, int Learning, int Fresh);

/// <summary>一项投影与真源的差异。Scope=mastery(按 Topic 的计数)/ ability(technicalDepth 分)。</summary>
public sealed record ProjectionDifferenceDto(string Scope, string Key, string Field,
    int Projected, int Truth);

public sealed record ReconcileReportDto(
    bool IsConsistent,
    int TruthItemCount,
    int ProjectedTopicCount,
    IReadOnlyList<ProjectionDifferenceDto> Differences,
    string PipelineNote);

public sealed record RebuildResultDto(
    int TopicsRebuilt,
    int ItemsCounted,
    int? TechnicalDepthScore,
    IReadOnlyList<ProjectionDifferenceDto> DifferencesBefore,
    bool ProjectionMatchesTruthAfter,
    int StageReachedRows = 0);

/// <summary>对账/重建共用的纯逻辑:真源聚合、投影聚合、逐项 diff(可独立单测)。</summary>
public static class MasteryReconciliation
{
    /// <summary>S29:对账报告里的用户可见说明,按请求语言渲染(每次读取)。</summary>
    public static string PipelineNote => Msg.Get("analytics.reconcile.pipelineNote");

    /// <summary>真源条目全集 → 按主题分布(桶口径走 MasteryLevelMapping,与消费者同一映射)。</summary>
    public static IReadOnlyList<TopicMasteryCounts> AggregateTruth(
        IEnumerable<KnowledgeItemTruth> items)
        => items.GroupBy(x => TopicKey.Normalize(x.Topic))
            .Select(g =>
            {
                var buckets = g.Select(x => MasteryLevelMapping.ClassifyName(x.Mastery).Bucket).ToList();
                return new TopicMasteryCounts(g.First().Topic, buckets.Count,
                    buckets.Count(b => b == MasteryBucket.Mastered),
                    buckets.Count(b => b == MasteryBucket.Learning),
                    buckets.Count(b => b == MasteryBucket.Fresh));
            })
            .OrderBy(x => x.Topic, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// 投影行 → 仪表盘可见口径的按主题分布:GetDashboardQueryHandler 对每个主题跨日期
    /// 取 Max —— 对账必须按读口径比,否则对完账页面上仍是旧数。
    /// </summary>
    public static IReadOnlyList<TopicMasteryCounts> AggregateProjected(
        IEnumerable<MasteryBreakdown> rows)
        => LatestPerCategory(rows);

    /// <summary>
    /// S22:按分类(主题小写去空白)取**最新一行**的计数,再求和(不再跨日 Max)。
    /// 旧口径 Max 跨全部日期:计数从 5 降到 3 时仪表盘仍显示 5 —— 已废除。
    /// 同一分类可能存在大小写不同的原始主题名:每个原始名各取最新一行,再求和。
    /// 每日行是"截至当日的当前分布"(消费者结转),故最新行即当前状态。
    /// </summary>
    public static IReadOnlyList<TopicMasteryCounts> LatestPerCategory(IEnumerable<MasteryBreakdown> rows)
        => rows.GroupBy(x => TopicKey.Normalize(x.Topic))
            .Select(cat =>
            {
                var latestPerVariant = cat.GroupBy(x => x.Topic)
                    .Select(v => v.OrderByDescending(x => x.Date)
                        .ThenByDescending(x => x.RecordedAt).First())
                    .ToList();
                var mostRecent = latestPerVariant
                    .OrderByDescending(x => x.Date).ThenByDescending(x => x.RecordedAt).First();
                return new TopicMasteryCounts(mostRecent.Topic,
                    latestPerVariant.Sum(x => x.Total), latestPerVariant.Sum(x => x.Mastered),
                    latestPerVariant.Sum(x => x.Learning), latestPerVariant.Sum(x => x.Fresh));
            })
            .OrderBy(x => x.Topic, StringComparer.Ordinal)
            .ToList();

    /// <summary>S22:投递的"曾到达"集合逐项比对(按 阶段 计数 + 集合差异)。</summary>
    public static IReadOnlyList<ProjectionDifferenceDto> DiffStages(
        IEnumerable<StageReached> projected, IEnumerable<StageReached> truth)
    {
        var p = projected.ToList();
        var t = truth.ToList();
        var pSet = p.Select(x => (x.ApplicationId, x.Stage)).ToHashSet();
        var tSet = t.Select(x => (x.ApplicationId, x.Stage)).ToHashSet();
        var diffs = new List<ProjectionDifferenceDto>();
        foreach (var stage in FunnelStages.Ordered)
        {
            var onlyProj = pSet.Where(k => k.Stage == stage && !tSet.Contains(k)).Count();
            var onlyTruth = tSet.Where(k => k.Stage == stage && !pSet.Contains(k)).Count();
            if (onlyProj == 0 && onlyTruth == 0) continue;
            diffs.Add(new ProjectionDifferenceDto("stage", stage, "Reached",
                p.Count(x => x.Stage == stage), t.Count(x => x.Stage == stage)));
        }
        return diffs;
    }

    /// <summary>逐项 diff:任一侧独有主题按对方 0 计;四计数任一不等即一条差异。</summary>
    public static IReadOnlyList<ProjectionDifferenceDto> DiffMastery(
        IReadOnlyList<TopicMasteryCounts> projected, IReadOnlyList<TopicMasteryCounts> truth)
    {
        var diffs = new List<ProjectionDifferenceDto>();
        var p = projected.ToDictionary(x => TopicKey.Normalize(x.Topic));
        var t = truth.ToDictionary(x => TopicKey.Normalize(x.Topic));

        foreach (var topic in p.Keys.Union(t.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            var pv = p.GetValueOrDefault(topic);
            var tv = t.GetValueOrDefault(topic);
            // 差异输出用可读的原始主题名(真源优先),比对键为归一化键
            var label = tv?.Topic ?? pv?.Topic ?? topic;
            Add("Total", pv?.Total ?? 0, tv?.Total ?? 0);
            Add("Mastered", pv?.Mastered ?? 0, tv?.Mastered ?? 0);
            Add("Learning", pv?.Learning ?? 0, tv?.Learning ?? 0);
            Add("Fresh", pv?.Fresh ?? 0, tv?.Fresh ?? 0);
            continue;

            void Add(string field, int projectedValue, int truthValue)
            {
                if (projectedValue != truthValue)
                    diffs.Add(new ProjectionDifferenceDto("mastery", label, field,
                        projectedValue, truthValue));
            }
        }

        return diffs;
    }
}

// =====================================================================================
//  对账(只读)
// =====================================================================================

public sealed record ReconcileProjectionQuery(Guid UserId) : IRequest<Result<ReconcileReportDto>>;

public sealed class ReconcileProjectionQueryHandler(
    AnalyticsDbContext db, IKnowledgeTruthSource truthSource, IJobsStatusHistorySource historySource)
    : IRequestHandler<ReconcileProjectionQuery, Result<ReconcileReportDto>>
{
    public async Task<Result<ReconcileReportDto>> Handle(ReconcileProjectionQuery r,
        CancellationToken ct)
    {
        var items = await truthSource.GetItemsAsync(ct);
        if (items is null)
            return Result.Failure<ReconcileReportDto>(Msg.Failure(
                "Server.Unexpected", ErrorType.Unexpected, "analytics.reconcile.knowledgeUnavailable"));

        // S22:漏斗"曾到达"的真源是 Jobs 投递历史;拿不到则整体中止,不做半截对账
        var history = await historySource.GetStatusHistoryAsync(r.UserId, ct);
        if (history is null)
            return Result.Failure<ReconcileReportDto>(Msg.Failure(
                "Server.Unexpected", ErrorType.Unexpected, "analytics.reconcile.jobsUnavailable"));

        var truthStages = StageReachedDerivation.Derive(r.UserId,
            history.Select(h => (h.ApplicationId, h.Status, h.ChangedAt)));
        var (report, _) = await BuildReportAsync(r.UserId, items, truthStages, ct);
        return Result.Success(report);
    }

    /// <summary>对账核心(与重建共用):投影聚合 vs 真源聚合 + technicalDepth 分 + 漏斗曾到达集合比对。</summary>
    internal async Task<(ReconcileReportDto Report, IReadOnlyList<TopicMasteryCounts> Truth)>
        BuildReportAsync(Guid userId, IReadOnlyList<KnowledgeItemTruth> items,
            IReadOnlyList<StageReached> truthStages, CancellationToken ct)
    {
        var truth = MasteryReconciliation.AggregateTruth(items);
        var rows = await db.MasteryBreakdowns.AsNoTracking()
            .Where(x => x.UserId == userId).ToListAsync(ct);
        var projected = MasteryReconciliation.AggregateProjected(rows);

        var diffs = MasteryReconciliation.DiffMastery(projected, truth).ToList();

        // technicalDepth(knowledge 来源):投影取最新一日的值,真源取全集映射分均值
        var truthScore = MasteryLevelMapping.AverageScore(items.Select(x => x.Mastery));
        var projectedScore = await db.AbilitySnapshots.AsNoTracking()
            .Where(x => x.UserId == userId && x.Dimension == "technicalDepth" && x.Source == "knowledge")
            .OrderByDescending(x => x.Date)
            .Select(x => (int?)x.Score)
            .FirstOrDefaultAsync(ct);
        if ((projectedScore ?? 0) != (truthScore ?? 0))
            diffs.Add(new ProjectionDifferenceDto("ability", "technicalDepth", "Score",
                projectedScore ?? 0, truthScore ?? 0));

        // S22:漏斗"曾到达"(application_stage_reached)与 Jobs 历史派生的集合逐项比对
        var projectedStages = await db.StageReachedRows.AsNoTracking()
            .Where(x => x.UserId == userId).ToListAsync(ct);
        diffs.AddRange(MasteryReconciliation.DiffStages(projectedStages, truthStages));

        var report = new ReconcileReportDto(
            diffs.Count == 0, items.Count, projected.Count, diffs,
            MasteryReconciliation.PipelineNote);
        return (report, truth);
    }
}

// =====================================================================================
//  重建(以真源全量覆写 Mastery 投影,幂等)
// =====================================================================================

public sealed record RebuildProjectionCommand(Guid UserId) : IRequest<Result<RebuildResultDto>>;

public sealed class RebuildProjectionCommandHandler(
    AnalyticsDbContext db, IKnowledgeTruthSource truthSource, IJobsStatusHistorySource historySource)
    : IRequestHandler<RebuildProjectionCommand, Result<RebuildResultDto>>
{
    public async Task<Result<RebuildResultDto>> Handle(RebuildProjectionCommand r,
        CancellationToken ct)
    {
        var items = await truthSource.GetItemsAsync(ct);
        if (items is null)
            return Result.Failure<RebuildResultDto>(Msg.Failure(
                "Server.Unexpected", ErrorType.Unexpected, "analytics.rebuild.knowledgeUnavailable"));

        // S22:拿不到 Jobs 历史则整体中止(不写库),绝不用半截历史覆写漏斗读模型
        var history = await historySource.GetStatusHistoryAsync(r.UserId, ct);
        if (history is null)
            return Result.Failure<RebuildResultDto>(Msg.Failure(
                "Server.Unexpected", ErrorType.Unexpected, "analytics.rebuild.jobsUnavailable"));
        var truthStages = StageReachedDerivation.Derive(r.UserId,
            history.Select(h => (h.ApplicationId, h.Status, h.ChangedAt)));

        var reconcile = new ReconcileProjectionQueryHandler(db, truthSource, historySource);
        var (before, truth) = await reconcile.BuildReportAsync(r.UserId, items, truthStages, ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        // 分布行全量覆写:历史每日行是分叉期产物且真源无从还原逐日分布,保留只会让
        // 仪表盘的跨日 Max 聚合继续读到旧错数 —— 重建语义即「以当前真源重建投影」,
        // 与 ResetReadModel 的清零重建一脉。覆写后只有当日行,值 = 真源分布。
        var oldRows = await db.MasteryBreakdowns.Where(x => x.UserId == r.UserId).ToListAsync(ct);
        db.MasteryBreakdowns.RemoveRange(oldRows);
        foreach (var t in truth)
            db.MasteryBreakdowns.Add(new MasteryBreakdown(
                r.UserId, today, t.Topic, t.Total, t.Mastered, t.Learning, t.Fresh));

        // 单条目台账全量覆写:后续事件据此迁移,台账与分布必须同一口径同时换代
        var oldStates = await db.MasteryItemStates.Where(x => x.UserId == r.UserId).ToListAsync(ct);
        db.MasteryItemStates.RemoveRange(oldStates);
        foreach (var item in items)
            db.MasteryItemStates.Add(new MasteryItemState(r.UserId, item.Id, item.Topic,
                MasteryLevelMapping.ClassifyName(item.Mastery).Bucket.ToString()));

        // knowledge 来源 technicalDepth:整个序列以当日真源均值覆写(单行)。
        // 只覆写当日行不够:真源为空时昨日残留行会成为雷达的「最新值」继续冒充;
        // 分叉期的历史行与 MasteryBreakdown 历史行同理,属不可信产物,不保留。
        var truthScore = MasteryLevelMapping.AverageScore(items.Select(x => x.Mastery));
        var oldAbility = await db.AbilitySnapshots.Where(x =>
            x.UserId == r.UserId && x.Dimension == "technicalDepth" && x.Source == "knowledge")
            .ToListAsync(ct);
        db.AbilitySnapshots.RemoveRange(oldAbility);
        if (truthScore is not null)
            db.AbilitySnapshots.Add(new AbilitySnapshot(
                r.UserId, today, "technicalDepth", truthScore.Value, "knowledge"));

        // S22:"曾到达"行全量覆写 —— 与 Jobs 历史派生结果逐行相同(即重建 = 实时消费的结果)
        var oldStages = await db.StageReachedRows.Where(x => x.UserId == r.UserId).ToListAsync(ct);
        db.StageReachedRows.RemoveRange(oldStages);
        db.StageReachedRows.AddRange(truthStages);

        await db.SaveChangesAsync(ct);

        var (after, _) = await reconcile.BuildReportAsync(r.UserId, items, truthStages, ct);
        return Result.Success(new RebuildResultDto(
            truth.Count, items.Count, truthScore, before.Differences, after.IsConsistent,
            truthStages.Count));
    }
}
