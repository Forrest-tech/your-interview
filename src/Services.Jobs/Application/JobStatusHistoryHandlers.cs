using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Infrastructure.Persistence;

namespace YourInterview.Services.Jobs.Application;

// ============================ 服务间:投递状态历史(S22) ============================
//
// Analytics 的求职漏斗"曾到达"读模型(application_stage_reached)靠事件增量维护;
// 事件覆盖不到的路径(历史事件丢失、读模型被清空)要靠这里的历史全量重建。
// 只给 Service 角色(JobsInternalRead)调用;网关不对外转发 /api/jobs/internal/**。

/// <summary>一条投递状态变更记录(与 ApplicationStatusChange 一一对应)。</summary>
public sealed record StatusHistoryRowDto(Guid ApplicationId, string Status, DateTimeOffset ChangedAt);

/// <summary>
/// 查询某用户(OwnerUserId,显式传入)全部投递的状态历史,含已归档投递。
/// 注意:不依赖调用方身份 —— 服务账号的 CurrentUserId 与 OwnerUserId 不同,
/// 所以必须 IgnoreQueryFilters,再按 OwnerUserId 显式过滤(否则查到的是空集)。
/// 含归档:漏斗"曾到达"口径与归档无关,事件消费端对归档投递同样计数。
/// </summary>
public sealed record GetStatusHistoryQuery(Guid OwnerUserId)
    : IRequest<Result<IReadOnlyList<StatusHistoryRowDto>>>;

public sealed class GetStatusHistoryQueryHandler(JobsDbContext db)
    : IRequestHandler<GetStatusHistoryQuery, Result<IReadOnlyList<StatusHistoryRowDto>>>
{
    public async Task<Result<IReadOnlyList<StatusHistoryRowDto>>> Handle(GetStatusHistoryQuery r,
        CancellationToken ct)
    {
        if (r.OwnerUserId == Guid.Empty)
            return Result.Failure<IReadOnlyList<StatusHistoryRowDto>>(
                Error.Validation("Jobs.OwnerRequired", "ownerUserId 不能为空"));

        var owned = db.Applications.IgnoreQueryFilters()
            .Where(a => a.UserId == r.OwnerUserId && !a.IsDeleted)
            .Select(a => a.Id);

        var rows = await db.StatusChanges.AsNoTracking()
            .Where(h => owned.Contains(h.ApplicationId))
            .OrderBy(h => h.ChangedAt)
            .Select(h => new StatusHistoryRowDto(h.ApplicationId, h.Status.ToString(), h.ChangedAt))
            .ToListAsync(ct);

        return Result.Success<IReadOnlyList<StatusHistoryRowDto>>(rows);
    }
}
