using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Domain.JsonFields;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.Services.Interviews.Infrastructure.Services;
using YourInterview.Services.Interviews.Infrastructure.Storage;
using YourInterview.SharedContracts.Ai;
using YourInterview.Services.Interviews.Localization;

namespace YourInterview.Services.Interviews.Application;

// ============================ Playbook 重做(A1–A7):Handler ============================

/// <summary>A1:设置题目掌握度。</summary>
public sealed class UpdateQuestionMasteryCommandHandler(InterviewsDbContext db)
    : IRequestHandler<UpdateQuestionMasteryCommand, Result>
{
    public async Task<Result> Handle(UpdateQuestionMasteryCommand request, CancellationToken ct)
    {
        var e = await db.Entries.Include(x => x.Questions)
            .FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());

        // 票101:钉版对象是题目行本身。
        if (request.Version is { } qv)
        {
            var q = e.Questions.FirstOrDefault(x => x.Id == request.QuestionId);
            if (q is not null) ConcurrencyPin.Pin(db, q, qv);
        }

        try
        {
            e.SetQuestionMastery(request.QuestionId, request.Mastery);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(InterviewsErrors.NotFoundFrom(ex));
        }
    }
}

/// <summary>A3 最新快照全文:按 CreatedAt desc 取第一条。</summary>
public sealed class GetLatestSnapshotQueryHandler(InterviewsDbContext db)
    : IRequestHandler<GetLatestSnapshotQuery, Result<AnalysisSnapshotDto?>>
{
    public async Task<Result<AnalysisSnapshotDto?>> Handle(
        GetLatestSnapshotQuery request, CancellationToken ct)
    {
        var exists = await db.Entries.AnyAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (!exists)
            return Result.Failure<AnalysisSnapshotDto?>(InterviewsErrors.EntryNotFound());

        // 票19:Json 字段存版本信封,EF 投影直读列会漏出信封形 —— 先加载实体再经属性 getter 映射
        var snap = await db.AnalysisSnapshots.AsNoTracking()
            .Where(x => x.InterviewEntryId == request.EntryId)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);
        var s = snap is null ? null : new AnalysisSnapshotDto(
            snap.Id, snap.CreatedAt, snap.OverallScore, snap.DimensionsJson, snap.SummaryBulletsJson);
        return Result.Success(s);
    }
}

/// <summary>
/// A5:全局技术覆盖图谱 —— 按 Category 聚合全部问答。
/// askedCount=被问次数,stuckCount=卡壳数,masteredCount=已掌握数(Mastery==2),
/// interviews=出过该类题的公司名(去重,按字母序)。
/// </summary>
public sealed class GetCoverageQueryHandler(InterviewsDbContext db)
    : IRequestHandler<GetCoverageQuery, Result<IReadOnlyList<CoverageCategoryDto>>>
{
    public async Task<Result<IReadOnlyList<CoverageCategoryDto>>> Handle(
        GetCoverageQuery request, CancellationToken ct)
    {
        var rows = await db.Entries.AsNoTracking()
            .Where(e => e.UserId == request.UserId)
            .SelectMany(e => e.Questions, (e, q) => new
            {
                Category = q.Category.ToString(),
                q.GotStuck,
                q.Mastery,
                e.CompanyName
            })
            .ToListAsync(ct);

        var list = rows
            .GroupBy(x => x.Category)
            .Select(g => new CoverageCategoryDto(
                g.Key,
                g.Count(),
                g.Count(x => x.GotStuck),
                g.Count(x => x.Mastery == 2),
                g.Select(x => x.CompanyName).Distinct().OrderBy(c => c).ToList()))
            .OrderByDescending(x => x.AskedCount)
            .ToList();
        return Result.Success<IReadOnlyList<CoverageCategoryDto>>(list);
    }
}

/// <summary>A7:整体替换某轮次的邮件时间线(写入 InterviewRound.EmailsJson)。</summary>
public sealed class UpdateRoundEmailsCommandHandler(InterviewsDbContext db)
    : IRequestHandler<UpdateRoundEmailsCommand, Result>
{

    public async Task<Result> Handle(UpdateRoundEmailsCommand request, CancellationToken ct)
    {
        var e = await db.Entries.Include(x => x.Rounds)
            .FirstOrDefaultAsync(x => x.Id == request.EntryId && x.UserId == request.UserId, ct);
        if (e is null) return Result.Failure(InterviewsErrors.EntryNotFound());

        // 票101:钉版对象是轮次行本身。
        if (request.Version is { } rv)
        {
            var r0 = e.Rounds.FirstOrDefault(x => x.Id == request.RoundId);
            if (r0 is not null) ConcurrencyPin.Pin(db, r0, rv);
        }

        try
        {
            var json = JsonFieldAdapter.Serialize(request.Emails);
            e.SetRoundEmails(request.RoundId, json);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(InterviewsErrors.NotFoundFrom(ex));
        }
    }
}

