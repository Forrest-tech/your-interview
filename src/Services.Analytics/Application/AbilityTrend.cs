using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Analytics.Domain;
using YourInterview.Services.Analytics.Infrastructure.Persistence;

using Msg = YourInterview.Services.Analytics.Localization.AnalyticsMessages;

namespace YourInterview.Services.Analytics.Application;

// =====================================================================================
//  FUN-08(票36):能力趋势接口 —— GET /api/analytics/ability/trend?days=&source=
//
//  数据源 = 本服务 AbilitySnapshots 历史(CQRS 读模型)。S21 起按来源分开:
//  source 缺省时取主来源(interview → mock → practice → knowledge 中第一个在窗口内有数据的来源),
//  不再把不同来源的分数混在同一条折线上。
// =====================================================================================

/// <summary>趋势接口响应。Source 为实际使用的来源(窗口内无数据时为 null,Series 为空)。</summary>
public sealed record AbilityTrendDto(int Days, string? Source, IReadOnlyList<DimensionTrendDto> Series);

/// <summary>
/// 趋势聚合纯逻辑(单测直接覆盖,含 boundary)。
///
/// 口径:
///  - 先按 source 过滤(给定时),再按 (Dimension, Date) 分组,每日取 Max(Score)(同日同来源多条只留当日最高)。
///  - 窗口 = 结束日往前 days 个日历日,含首尾;结束日由调用方按 UTC 今日给出(时区日界)。
///  - 缺日不补造:无快照的日不产点(REQ-08 无数据不造假信号)。
///  - series 只含窗口内有点的维度(按六维 canonical 顺序);全空 → 空 series。
///  - DimensionTrendDto 的 Latest/Earliest/Delta:Delta = 点数 > 1 时末点 − 首点,否则 0。
/// </summary>
public static class AbilityTrendAggregation
{
    /// <summary>窗口首日:结束日往前 days 个日历日(含首尾),即 end − (days−1)。days &lt; 1 按 1 处理。</summary>
    public static DateOnly WindowStart(DateOnly endDate, int days)
        => endDate.AddDays(-(Math.Max(days, 1) - 1));

    /// <summary>窗口内的主来源(见 AbilityRadarBuilder.PrimarySource);无数据 → null。</summary>
    public static string? ResolveSource(IEnumerable<AbilitySnapshot> snapshots, DateOnly endDate, int days)
    {
        var start = WindowStart(endDate, days);
        return AbilityRadarBuilder.PrimarySource(
            snapshots.Where(s => s.Date >= start && s.Date <= endDate));
    }

    public static IReadOnlyList<DimensionTrendDto> Build(
        IEnumerable<AbilitySnapshot> snapshots, DateOnly endDate, int days, string? source = null)
    {
        var start = WindowStart(endDate, days);
        var inWindow = snapshots
            .Where(s => s.Date >= start && s.Date <= endDate
                        && (source is null || s.Source == source))
            .ToList();

        var series = new List<DimensionTrendDto>();
        foreach (var dimension in AbilitySources.Dimensions)
        {
            var points = inWindow
                .Where(s => s.Dimension == dimension)
                .GroupBy(s => s.Date)
                .OrderBy(g => g.Key)
                .Select(g => new TrendPointDto(g.Key.ToString("yyyy-MM-dd"), g.Max(x => x.Score)))
                .ToList();

            if (points.Count == 0)
                continue;

            series.Add(new DimensionTrendDto(dimension, points,
                points[^1].Value, points[0].Value,
                points.Count > 1 ? points[^1].Value - points[0].Value : 0));
        }

        return series;
    }
}

public sealed record GetAbilityTrendQuery(Guid UserId, int Days = 30, string? Source = null)
    : IRequest<Result<AbilityTrendDto>>;

public sealed class GetAbilityTrendQueryValidator : AbstractValidator<GetAbilityTrendQuery>
{
    public GetAbilityTrendQueryValidator()
    {
        // 与 GetDashboardQuery.TrendDays 同口径:7–365,默认 30
        RuleFor(x => x.Days).InclusiveBetween(7, 365);
        RuleFor(x => x.Source).Must(s => s is null || AbilitySources.All.Contains(s))
            .WithMessage(_ => Msg.Get("analytics.ability.unknownSource"));
    }
}

public sealed class GetAbilityTrendQueryHandler(AnalyticsDbContext db)
    : IRequestHandler<GetAbilityTrendQuery, Result<AbilityTrendDto>>
{
    public async Task<Result<AbilityTrendDto>> Handle(GetAbilityTrendQuery r, CancellationToken ct)
    {
        // 时区日界:与 RecordAbilityCommandHandler / GetDashboardQueryHandler 一致,按 UTC 今日划界
        var end = DateOnly.FromDateTime(DateTime.UtcNow);
        var start = AbilityTrendAggregation.WindowStart(end, r.Days);

        var snapshots = await db.AbilitySnapshots.AsNoTracking()
            .Where(x => x.UserId == r.UserId && x.Date >= start && x.Date <= end)
            .OrderBy(x => x.Date)
            .ToListAsync(ct);

        var source = r.Source ?? AbilityTrendAggregation.ResolveSource(snapshots, end, r.Days);
        return Result.Success(new AbilityTrendDto(r.Days, source,
            AbilityTrendAggregation.Build(snapshots, end, r.Days, source)));
    }
}
