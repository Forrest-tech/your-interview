using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Interviews.Infrastructure.Persistence;

namespace YourInterview.Services.Interviews.Application;

// ============================================================================
//  S24:某投递的历史面试题(供模拟面试出题的上下文)。
//  范围:该投递自己的 Playbook 条目 + 同一公司下的其他条目(同公司其他岗位的题)。
//  归属:只看当前用户名下的条目(UserId 谓词);没有条目 → 空列表(200),不泄露存在性。
// ============================================================================

public sealed record PastQuestionDto(string Text, string? Stage, string Scope, string CompanyName,
    string Role, DateOnly Date);

public sealed record ApplicationPastQuestionsDto(IReadOnlyList<PastQuestionDto> Questions);

public sealed record GetApplicationPastQuestionsQuery(Guid UserId, Guid JobApplicationId)
    : IRequest<Result<ApplicationPastQuestionsDto>>;

public sealed class GetApplicationPastQuestionsQueryHandler(InterviewsDbContext db)
    : IRequestHandler<GetApplicationPastQuestionsQuery, Result<ApplicationPastQuestionsDto>>
{
    /// <summary>返回题目上限(给 AI 的上下文预算之内,避免一次塞太多)。</summary>
    public const int MaxQuestions = 40;
    private const int MaxEntries = 50;

    public async Task<Result<ApplicationPastQuestionsDto>> Handle(GetApplicationPastQuestionsQuery r, CancellationToken ct)
    {
        var anchor = await db.Entries.AsNoTracking()
            .Where(x => x.UserId == r.UserId && !x.IsDeleted && x.JobApplicationId == r.JobApplicationId)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new { x.CompanyId })
            .FirstOrDefaultAsync(ct);
        if (anchor is null)
            return Result.Success(new ApplicationPastQuestionsDto([]));

        var entries = await db.Entries.AsNoTracking()
            .Include(x => x.Questions)
            .Include(x => x.Rounds)
            .Where(x => x.UserId == r.UserId && !x.IsDeleted && x.CompanyId == anchor.CompanyId)
            .OrderByDescending(x => x.CreatedAt)
            .Take(MaxEntries)
            .ToListAsync(ct);

        var items = new List<PastQuestionDto>();
        foreach (var e in entries.OrderBy(e => e.JobApplicationId == r.JobApplicationId ? 0 : 1))
        {
            var scope = e.JobApplicationId == r.JobApplicationId ? "application" : "company";
            foreach (var q in e.Questions.OrderBy(q => q.Sequence))
            {
                if (string.IsNullOrWhiteSpace(q.QuestionText)) continue;
                var stage = q.RoundId is { } rid ? e.Rounds.FirstOrDefault(x => x.Id == rid)?.Stage : null;
                items.Add(new PastQuestionDto(q.QuestionText.Trim(), stage, scope, e.CompanyName, e.Role,
                    DateOnly.FromDateTime(e.CreatedAt.UtcDateTime)));
            }
        }
        return Result.Success(new ApplicationPastQuestionsDto(items.Take(MaxQuestions).ToList()));
    }
}
