using YourInterview.Services.Analytics.Domain;

namespace YourInterview.Services.Analytics.Application;

/// <summary>
/// 能力来源与维度的稳定口径(S21)。
/// 维度 key 是英文稳定标识,中文/英文/法文显示名由前端 i18n(dim.* / analytics.source.*)翻译,
/// 后端不再下发任何中文名。
/// </summary>
public static class AbilitySources
{
    public const string Interview = "interview";
    public const string Mock = "mock";
    public const string Practice = "practice";
    public const string Knowledge = "knowledge";

    /// <summary>雷达的来源顺序(也是"加权回落"的优先级:interview → mock → practice → knowledge)。</summary>
    public static readonly IReadOnlyList<string> All = [Interview, Mock, Practice, Knowledge];

    /// <summary>六维 canonical 顺序。</summary>
    public static readonly IReadOnlyList<string> Dimensions =
        ["pronunciation", "fluency", "sentenceIntegrity", "structure", "technicalDepth", "relevance"];

    /// <summary>
    /// 口语维度:只有语音作答(voice)或练习录音才有发音/流利度测量。
    /// 文本作答的模拟题不产出这两维(见 MockAnswerScoredConsumer)。
    /// </summary>
    public static readonly IReadOnlySet<string> SpeakingDimensions =
        new HashSet<string>(StringComparer.Ordinal) { "pronunciation", "fluency" };
}

/// <summary>雷达的一个轴:某来源下某维度的最新值。HasData=false 表示该来源从未测过此维(前端显示 "no data",不是 0)。</summary>
public sealed record RadarPointDto(string Dimension, int? Current, int? Previous, int? Best,
    int ChangeFromPrevious, bool HasData);

/// <summary>一个来源的完整雷达(固定六轴,无数据的轴 HasData=false)。</summary>
public sealed record RadarSourceDto(string Source, IReadOnlyList<RadarPointDto> Points);

/// <summary>雷达响应:每个来源一个 radar。</summary>
public sealed record RadarDto(IReadOnlyList<RadarSourceDto> Sources);

/// <summary>
/// 雷达纯逻辑(单测直接覆盖):按 (来源, 维度) 取最新一条快照。
/// 排序口径 = Date 升序,同日以 RecordedAt 为准,最后一条即 current;倒数第二条为 previous;
/// best 取该来源该维的历史最高。不同来源永不混算。
/// </summary>
public static class AbilityRadarBuilder
{
    public static RadarDto Build(IEnumerable<AbilitySnapshot> snapshots, string? onlySource = null)
    {
        var rows = snapshots
            .Where(s => AbilitySources.All.Contains(s.Source)
                        && AbilitySources.Dimensions.Contains(s.Dimension)
                        && (onlySource is null || s.Source == onlySource))
            .GroupBy(s => (s.Source, s.Dimension))
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Date).ThenBy(x => x.RecordedAt).ToList());

        var sources = new List<RadarSourceDto>();
        foreach (var source in AbilitySources.All)
        {
            if (onlySource is not null && source != onlySource) continue;

            var points = new List<RadarPointDto>();
            foreach (var dim in AbilitySources.Dimensions)
            {
                if (!rows.TryGetValue((source, dim), out var series) || series.Count == 0)
                {
                    points.Add(new RadarPointDto(dim, null, null, null, 0, false));
                    continue;
                }

                var current = series[^1].Score;
                int? previous = series.Count > 1 ? series[^2].Score : null;
                points.Add(new RadarPointDto(dim, current, previous, series.Max(s => s.Score),
                    previous is null ? 0 : current - previous.Value, true));
            }

            sources.Add(new RadarSourceDto(source, points));
        }

        return new RadarDto(sources);
    }

    /// <summary>
    /// 主来源:按 interview → mock → practice → knowledge 取第一个在给定快照中有任一数据的来源;
    /// 全部无数据时返回 null。用于仪表盘"最弱项"与洞察、趋势的默认来源。
    /// </summary>
    public static string? PrimarySource(IEnumerable<AbilitySnapshot> snapshots)
    {
        var present = snapshots.Select(s => s.Source).ToHashSet(StringComparer.Ordinal);
        return AbilitySources.All.FirstOrDefault(present.Contains);
    }
}
