using YourInterview.Services.Jobs.Localization;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.Services.Jobs.Infrastructure.Services;

namespace YourInterview.Services.Jobs.Application;

// ============================================================================
//  S24:GET applications/{id}/interview-context —— 模拟面试的"投递上下文"取数。
//  只读 + 外链抓取缓存(application_context_cache,24 小时)。归属:他人投递 → NotFound。
// ============================================================================

public sealed record InterviewContextCompanyDto(string Name, string? Profile);

public sealed record InterviewContextLinkDto(string Url, string? Title, string? Text, string Status,
    DateTimeOffset FetchedAt);

public sealed record InterviewContextDto(
    InterviewContextCompanyDto Company,
    string Role,
    string? JdText,
    string? JdSourceUrl,
    string? ResumeText,
    string ResumeKind,
    IReadOnlyList<InterviewContextLinkDto> Links,
    DateTimeOffset? LinksFetchedAt);

public sealed record GetInterviewContextQuery(Guid UserId, Guid ApplicationId, bool Refresh = false,
    bool IncludeLinks = true)
    : IRequest<Result<InterviewContextDto>>;

public sealed class GetInterviewContextQueryHandler(JobsDbContext db, ISender sender,
    IInterviewLinkFetcher fetcher, TimeProvider clock)
    : IRequestHandler<GetInterviewContextQuery, Result<InterviewContextDto>>
{
    public async Task<Result<InterviewContextDto>> Handle(GetInterviewContextQuery r, CancellationToken ct)
    {
        var app = await db.Applications.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == r.ApplicationId && x.UserId == r.UserId, ct);
        if (app is null) return Result.Failure<InterviewContextDto>(JobsMessages.ApplicationNotFound());

        var company = await db.Companies.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == app.CompanyId && c.UserId == r.UserId, ct);

        var resume = await sender.Send(new GetEffectiveResumeQuery(r.UserId, r.ApplicationId), ct);
        var resumeText = resume.IsSuccess
            ? resume.Value.File?.TextContent ?? resume.Value.TextContent : null;
        var resumeKind = resume.IsSuccess ? resume.Value.Kind : "none";

        var candidates = InterviewContextRules.CollectCandidates(app.JdSourceUrl, company?.Website, app.JdText);
        var now = clock.GetUtcNow();
        var cache = await db.ApplicationContextCaches
            .FirstOrDefaultAsync(c => c.ApplicationId == app.Id && c.UserId == r.UserId, ct);

        // 缓存命中条件:未 refresh、未过期、候选 URL 集合与缓存一致(JD 改了链接则重抓)。
        List<InterviewContextLinkDto>? links = null;
        if (!r.IncludeLinks)
            links = [];
        else if (!r.Refresh && cache is not null && cache.IsFresh(now))
        {
            var cached = JsonSerializer.Deserialize<List<InterviewContextLinkDto>>(cache.LinksJson) ?? [];
            if (cached.Select(l => l.Url).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(candidates))
                links = cached;
        }

        if (links is null)
        {
            var fetched = await Task.WhenAll(candidates.Select(u => fetcher.FetchAsync(u, ct)));
            links = fetched.Select(f => new InterviewContextLinkDto(f.Url, f.Title, f.Text, f.Status, f.FetchedAt))
                .ToList();
            var json = JsonSerializer.Serialize(links);
            if (cache is null)
                db.ApplicationContextCaches.Add(new ApplicationContextCache(app.Id, r.UserId, json, now));
            else
                cache.Replace(json, now);
            await db.SaveChangesAsync(ct);
        }

        return Result.Success(new InterviewContextDto(
            new InterviewContextCompanyDto(company?.Name ?? "—", company?.Profile),
            app.Role, app.JdText, app.JdSourceUrl, resumeText, resumeKind,
            links,
            links.Count == 0 ? null : links.Max(l => l.FetchedAt)));
    }
}
