using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Jobs.Application;

/// <summary>
/// S11 回填:为已处于面试阶段的历史投递补发 InterviewInviteRecorded(RoundNo=0)。
/// Jobs 不知道哪些投递已有 Playbook 条目,所以对全部符合条件的投递都发;
/// Interviews 消费者按 (UserId, JobApplicationId) 幂等,已有条目的投递不会重复建条目。
/// 符合条件:当前状态为 Interview / Offer / Accepted(即"面试中及之后"的在途状态)。
/// 只读 Jobs,不改任何投递数据。
/// </summary>
public sealed record RepublishInterviewInvitesCommand : IRequest<Result<RepublishInterviewInvitesResultDto>>;

public sealed record RepublishInterviewInvitesResultDto(int Eligible, int Published);

public sealed class RepublishInterviewInvitesCommandHandler(
    JobsDbContext db,
    IPublishEndpoint publishEndpoint)
    : IRequestHandler<RepublishInterviewInvitesCommand, Result<RepublishInterviewInvitesResultDto>>
{
    private static readonly ApplicationStatus[] EligibleStatuses =
        [ApplicationStatus.Interview, ApplicationStatus.Offer, ApplicationStatus.Accepted];

    public async Task<Result<RepublishInterviewInvitesResultDto>> Handle(
        RepublishInterviewInvitesCommand request, CancellationToken ct)
    {
        // 管理员维护操作:跨用户,必须显式去掉按用户的全局过滤器(归属由每条投递自带的 UserId 决定)
        var apps = await db.Applications.IgnoreQueryFilters().AsNoTracking()
            .Where(a => !a.IsDeleted && EligibleStatuses.Contains(a.Status))
            .Select(a => new { a.Id, a.UserId, a.CompanyId, a.Role, a.JdSummary })
            .ToListAsync(ct);

        var companyIds = apps.Select(a => a.CompanyId).Distinct().ToList();
        var companyNames = await db.Companies.IgnoreQueryFilters().AsNoTracking()
            .Where(c => companyIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        foreach (var a in apps)
        {
            await publishEndpoint.Publish(new InterviewInviteRecorded(
                a.Id, a.UserId, a.CompanyId,
                companyNames.GetValueOrDefault(a.CompanyId) ?? "未知公司",
                a.Role, a.JdSummary,
                RoundNo: 0, Stage: null, InterviewDate: null, Format: null, Interviewers: null,
                Notes: null), ct);
        }

        return Result.Success(new RepublishInterviewInvitesResultDto(apps.Count, apps.Count));
    }
}
