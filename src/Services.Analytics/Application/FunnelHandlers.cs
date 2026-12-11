using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Analytics.Infrastructure.Persistence;

using Msg = YourInterview.Services.Analytics.Localization.AnalyticsMessages;

namespace YourInterview.Services.Analytics.Application;

// =====================================================================================
//  求职漏斗(S22)
//
//  GET /api/analytics/funnel?from&to 返回每个阶段三个数,口径必须在界面上分开标注:
//   · reached    —— 曾到达(distinct 投递数,来自 application_stage_reached,只增不减)。
//                  from/to 作用于"首次到达时间"。
//   · current    —— 当前处于该阶段的投递数(来自 Jobs stats.byStatus,不含归档)。
//                  是时点值,不受 from/to 影响。Jobs 不可达时为 null(而不是 0)。
//   · conversionFromPrevious —— reached[i] / reached[i-1] × 100(首阶段为 null;分母 0 为 null)。
// =====================================================================================

/// <summary>某阶段的漏斗三个数。</summary>
public sealed record FunnelStageDto(string Stage, int Reached, int? Current,
    double? ConversionFromPrevious);

/// <summary>漏斗整体。CurrentAvailable=false 表示 Jobs 不可达,current 全部为 null。</summary>
public sealed record FunnelDto(string? From, string? To, bool CurrentAvailable,
    IReadOnlyList<FunnelStageDto> Stages);

/// <summary>
/// 当前在各阶段的投递数(来自 Jobs stats)。返回 null = Jobs 不可达或响应不可解析,
/// 调用方据此把 current 置为 null,绝不当作 0 展示。
/// </summary>
public interface IJobsStageCounts
{
    Task<IReadOnlyDictionary<string, int>?> GetCurrentByStatusAsync(CancellationToken ct);
}

public sealed record GetFunnelQuery(Guid UserId, DateOnly? From = null, DateOnly? To = null)
    : IRequest<Result<FunnelDto>>;

public sealed class GetFunnelQueryValidator : AbstractValidator<GetFunnelQuery>
{
    public GetFunnelQueryValidator()
    {
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.From <= x.To)
            .WithMessage(_ => Msg.Get("analytics.funnel.fromAfterTo"));
    }
}

public sealed class GetFunnelQueryHandler(AnalyticsDbContext db, IJobsStageCounts currentCounts)
    : IRequestHandler<GetFunnelQuery, Result<FunnelDto>>
{
    public async Task<Result<FunnelDto>> Handle(GetFunnelQuery r, CancellationToken ct)
    {
        var q = db.StageReachedRows.AsNoTracking().Where(x => x.UserId == r.UserId);
        if (r.From is { } from)
        {
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            q = q.Where(x => x.FirstReachedAt >= start);
        }
        if (r.To is { } to)
        {
            // to 为含当日的闭区间:上界取次日零点(开区间)
            var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            q = q.Where(x => x.FirstReachedAt < end);
        }

        var reachedByStage = (await q.Select(x => x.Stage).ToListAsync(ct))
            .GroupBy(s => s)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var byStatus = await currentCounts.GetCurrentByStatusAsync(ct);

        var stages = new List<FunnelStageDto>();
        int? prevReached = null;
        foreach (var stage in FunnelStages.Ordered)
        {
            var reached = reachedByStage.GetValueOrDefault(stage);
            int? current = byStatus is null ? null : byStatus.GetValueOrDefault(stage);
            stages.Add(new FunnelStageDto(stage, reached, current,
                prevReached is null ? null : FunnelMath.ConversionPercent(reached, prevReached)));
            prevReached = reached;
        }

        return Result.Success(new FunnelDto(
            r.From?.ToString("yyyy-MM-dd"), r.To?.ToString("yyyy-MM-dd"),
            byStatus is not null, stages));
    }
}
