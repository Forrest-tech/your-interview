using YourInterview.Services.Analytics.Domain;

namespace YourInterview.Services.Analytics.Application;

/// <summary>
/// 求职漏斗阶段规则(S22)。纯函数,无 DB / 时钟依赖,单测直接覆盖。
///
/// 阶段顺序即漏斗顺序:Applied → Screen → Interview → Offer → Accepted。
/// 隐含规则:到达某阶段即视为到达它之前的全部漏斗阶段(例:Interview 隐含 Applied 与 Screen)。
/// 这样漏斗单调不增,"转化率"才有意义。注意:状态机允许 Applied → Interview 直接跳过 Screen,
/// 因此 Screen 的 reached 会包含"跳过筛选直接面试"的投递(见 S22 报告的假设记录)。
/// </summary>
public static class FunnelStages
{
    public const string Applied = "Applied";
    public const string Screen = "Screen";
    public const string Interview = "Interview";
    public const string Offer = "Offer";
    public const string Accepted = "Accepted";

    /// <summary>漏斗阶段的固定顺序(下发给前端的顺序也按此)。</summary>
    public static readonly IReadOnlyList<string> Ordered = [Applied, Screen, Interview, Offer, Accepted];

    /// <summary>
    /// Jobs 状态字符串 → 漏斗阶段。不认识的状态(Saved / Rejected / Ghosted 等)返回 null:
    /// 它们不是漏斗阶段,不计入"曾到达"。与 JobApplicationStatusChangedConsumer 的别名口径一致。
    /// </summary>
    public static string? FromStatus(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "applied" => Applied,
        "screen" or "screening" => Screen,
        "interview" or "interviewing" or "onsite" => Interview,
        "offer" or "offered" => Offer,
        "accepted" => Accepted,
        _ => null
    };

    /// <summary>到达 <paramref name="stage"/> 时应记为"已到达"的全部阶段(自身 + 之前的全部漏斗阶段)。</summary>
    public static IReadOnlyList<string> ReachedBy(string stage)
    {
        var idx = Ordered.ToList().IndexOf(stage);
        return idx < 0 ? [] : Ordered.Take(idx + 1).ToList();
    }
}

/// <summary>
/// 由历史状态流转推导"曾到达"行(S22 重建用)。与增量消费者使用同一套 FunnelStages 规则,
/// 因此"重建结果 = 实时消费结果"(只比较集合,时间取历史中最早一条)。
/// </summary>
public static class StageReachedDerivation
{
    /// <summary>
    /// 输入:某用户全部投递的状态历史(可乱序)。输出:每个 (投递, 阶段) 一行,FirstReachedAt = 最早时间。
    /// </summary>
    public static IReadOnlyList<StageReached> Derive(Guid userId,
        IEnumerable<(Guid ApplicationId, string Status, DateTimeOffset ChangedAt)> history)
    {
        var first = new Dictionary<(Guid App, string Stage), DateTimeOffset>();
        foreach (var (appId, status, at) in history)
        {
            var stage = FunnelStages.FromStatus(status);
            if (stage is null) continue;

            foreach (var reached in FunnelStages.ReachedBy(stage))
            {
                var key = (appId, reached);
                if (!first.TryGetValue(key, out var existing) || at < existing)
                    first[key] = at;
            }
        }

        return first
            .OrderBy(kv => kv.Key.App).ThenBy(kv => kv.Key.Stage, StringComparer.Ordinal)
            .Select(kv => new StageReached(userId, kv.Key.App, kv.Key.Stage, kv.Value))
            .ToList();
    }
}

/// <summary>投递状态历史的一行(Jobs internal 端点的返回形状,Analytics 侧镜像)。</summary>
public sealed record JobStatusHistoryRow(Guid ApplicationId, string Status, DateTimeOffset ChangedAt);

/// <summary>漏斗转化率的纯计算(S22):分母为 0 或缺失返回 null;保留 1 位小数。</summary>
public static class FunnelMath
{
    public static double? ConversionPercent(int reached, int? previousReached)
        => previousReached is null or <= 0
            ? null
            : Math.Round(reached / (double)previousReached.Value * 100, 1, MidpointRounding.AwayFromZero);
}

/// <summary>分类主题键(S22 掌握度聚合):与 Knowledge 的分类判重键同一规则(trim + 小写)。</summary>
public static class TopicKey
{
    public static string Normalize(string? topic) => (topic ?? string.Empty).Trim().ToLowerInvariant();
}
