using System.Globalization;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using YourInterview.Services.Knowledge.Localization;

namespace YourInterview.Services.Knowledge.Application;

// ============================================================================
//  知识点建议(S20):逐题复盘判为弱的技术题 → 待确认 → 接受(建卡 / 并入既有卡片)或忽略。
//  展示与来源标签口径与前端 formatSourceTag 一致:公司 · Round N · 阶段 · 日期(只拼非空片段)。
// ============================================================================

/// <summary>建议的来源(SourceJson / 列表 DTO 共用;字段名 camelCase)。</summary>
public sealed record KnowledgeSuggestionSourceDto(string? Company, int RoundNo, string? RoundStage,
    string? Date, Guid EntryId, Guid RoundId, Guid? ApplicationId);

public sealed record KnowledgeSuggestionScoresDto(int Relevance, int Depth, int Expression);

public sealed record KnowledgeSuggestionDto(
    Guid Id, string QuestionText, string? SuggestedAnswer, string CategoryName, string SourceTag,
    KnowledgeSuggestionSourceDto Source, KnowledgeSuggestionScoresDto Scores, string Status,
    Guid? MatchedItemId, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt);

public sealed record KnowledgeSuggestionListDto(int Count, IReadOnlyList<KnowledgeSuggestionDto> Items);

public sealed record AcceptKnowledgeSuggestionResultDto(Guid ItemId, bool Merged);

/// <summary>卡片上的多来源条目(与前端 KnowledgeSourceEntry 字段名一致)。</summary>
internal sealed record KnowledgeSourceEntryJson(string? CompanyName, int RoundNo, string? RoundStage,
    string? Date, Guid InterviewEntryId, Guid RoundId, Guid? JobApplicationId);

/// <summary>来源标签(与前端 formatSourceTag 同口径):公司 · Round N · 阶段 · 日期,只拼非空片段。</summary>
public static class SuggestionSourceTag
{
    public static string Format(string? company, int roundNo, string? stage, string? date)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(company)) parts.Add(company.Trim());
        if (roundNo > 0) parts.Add($"Round {roundNo}");
        if (!string.IsNullOrWhiteSpace(stage)) parts.Add(stage.Trim());
        if (!string.IsNullOrWhiteSpace(date)) parts.Add(date.Trim());
        return string.Join(" · ", parts);
    }
}

internal static class SuggestionJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Read<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, Options); }
        catch (JsonException) { return null; }
    }
}

public sealed record ListKnowledgeSuggestionsQuery(Guid UserId, string? Status)
    : IRequest<Result<KnowledgeSuggestionListDto>>;

public sealed class ListKnowledgeSuggestionsQueryHandler(KnowledgeDbContext db)
    : IRequestHandler<ListKnowledgeSuggestionsQuery, Result<KnowledgeSuggestionListDto>>
{
    public async Task<Result<KnowledgeSuggestionListDto>> Handle(ListKnowledgeSuggestionsQuery request, CancellationToken ct)
    {
        var status = (request.Status ?? "pending").Trim().ToLowerInvariant();
        IQueryable<KnowledgeSuggestion> q = db.Suggestions.AsNoTracking().Where(x => x.UserId == request.UserId);
        switch (status)
        {
            case "pending": q = q.Where(x => x.Status == KnowledgeSuggestionStatus.Pending); break;
            case "accepted": q = q.Where(x => x.Status == KnowledgeSuggestionStatus.Accepted); break;
            case "dismissed": q = q.Where(x => x.Status == KnowledgeSuggestionStatus.Dismissed); break;
            case "all": break;
            default:
                return Result.Failure<KnowledgeSuggestionListDto>(
                    KnowledgeErrors.Validation("Suggestion.BadStatus", "knowledge.suggestion.badStatus"));
        }

        var rows = await q.OrderByDescending(x => x.CreatedAt).Take(200).ToListAsync(ct);
        var items = rows.Select(ToDto).ToList();
        return Result.Success(new KnowledgeSuggestionListDto(items.Count, items));
    }

    internal static KnowledgeSuggestionDto ToDto(KnowledgeSuggestion s)
    {
        var source = SuggestionJson.Read<KnowledgeSuggestionSourceDto>(s.SourceJson)
            ?? new KnowledgeSuggestionSourceDto(null, 0, null, null, Guid.Empty, Guid.Empty, null);
        var scores = SuggestionJson.Read<KnowledgeSuggestionScoresDto>(s.ScoresJson)
            ?? new KnowledgeSuggestionScoresDto(0, 0, 0);
        return new KnowledgeSuggestionDto(
            s.Id, s.QuestionText, s.SuggestedAnswer, s.CategoryName,
            SuggestionSourceTag.Format(source.Company, source.RoundNo, source.RoundStage, source.Date),
            source, scores, s.Status.ToString().ToLowerInvariant(), s.MatchedItemId, s.CreatedAt, s.DecidedAt);
    }
}

/// <summary>
/// 接受建议。命中既有卡片(MatchedItemId 有效)→ 把来源并入该卡片的多来源并置待复习;
/// 否则新建卡片,分类取 CategoryId(须属于本人)或建议默认分类。
/// </summary>
public sealed record AcceptKnowledgeSuggestionCommand(Guid UserId, Guid Id, Guid? CategoryId = null, string? Answer = null)
    : IRequest<Result<AcceptKnowledgeSuggestionResultDto>>;

public sealed record DismissKnowledgeSuggestionCommand(Guid UserId, Guid Id) : IRequest<Result>;

public sealed record AcceptAllKnowledgeSuggestionsCommand(Guid UserId) : IRequest<Result<int>>;

public sealed class AcceptKnowledgeSuggestionCommandHandler(KnowledgeDbContext db, TimeProvider clock)
    : IRequestHandler<AcceptKnowledgeSuggestionCommand, Result<AcceptKnowledgeSuggestionResultDto>>
{
    public async Task<Result<AcceptKnowledgeSuggestionResultDto>> Handle(AcceptKnowledgeSuggestionCommand request, CancellationToken ct)
    {
        var s = await db.Suggestions.FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == request.UserId, ct);
        if (s is null) return Result.Failure<AcceptKnowledgeSuggestionResultDto>(KnowledgeErrors.NotFound("知识点建议", "knowledge.suggestion.notFound"));
        if (!s.IsPending)
            return Result.Failure<AcceptKnowledgeSuggestionResultDto>(
                KnowledgeErrors.Conflict("Suggestion.AlreadyDecided", "knowledge.suggestion.alreadyDecided"));

        KnowledgeCategory? explicitCategory = null;
        if (request.CategoryId is Guid cid)
        {
            explicitCategory = await db.Categories.FirstOrDefaultAsync(c => c.Id == cid && c.UserId == request.UserId, ct);
            if (explicitCategory is null) return Result.Failure<AcceptKnowledgeSuggestionResultDto>(KnowledgeErrors.CategoryNotFound());
        }

        var result = await ApplyAsync(db, request.UserId, s, explicitCategory, request.Answer, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        return Result.Success(result);
    }

    /// <summary>接受的共同实现(单条与批量共用)。调用方负责 SaveChanges。</summary>
    internal static async Task<AcceptKnowledgeSuggestionResultDto> ApplyAsync(KnowledgeDbContext db, Guid userId,
        KnowledgeSuggestion s, KnowledgeCategory? explicitCategory, string? answer, DateTimeOffset now, CancellationToken ct)
    {
        var source = SuggestionJson.Read<KnowledgeSuggestionSourceDto>(s.SourceJson)
            ?? new KnowledgeSuggestionSourceDto(null, 0, null, null, Guid.Empty, Guid.Empty, null);
        var entry = new KnowledgeSourceEntryJson(source.Company, source.RoundNo, source.RoundStage, source.Date,
            source.EntryId, source.RoundId, source.ApplicationId);

        var matched = s.MatchedItemId is Guid mid
            ? await db.Items.FirstOrDefaultAsync(x => x.Id == mid && x.UserId == userId, ct)
            : null;

        if (matched is not null)
        {
            var sources = ReadSourceList(matched.SourcesJson);
            // 老卡片只有单值来源字段、没有来源数组:先把它并进去,否则写数组后旧来源就看不到了。
            if (string.IsNullOrWhiteSpace(matched.SourcesJson)
                && (matched.SourceInterviewEntryId is not null || !string.IsNullOrWhiteSpace(matched.SourceCompanyName)))
                sources.Add(new KnowledgeSourceEntryJson(matched.SourceCompanyName, matched.SourceRoundNo ?? 0,
                    matched.SourceRoundStage, matched.SourceDate?.ToString("yyyy-MM-dd"),
                    matched.SourceInterviewEntryId ?? Guid.Empty, Guid.Empty, null));
            sources.Add(entry);
            matched.SetSources(SuggestionJson.Serialize(sources));
            matched.PromoteMastery(MasteryLevel.NeedsReview);
            s.MarkAccepted(matched.Id, now);
            return new AcceptKnowledgeSuggestionResultDto(matched.Id, Merged: true);
        }

        var title = s.QuestionText.Length > 500 ? s.QuestionText[..500] : s.QuestionText;
        var category = explicitCategory
            ?? await KnowledgeCategoryOps.ResolveAsync(db, userId, s.CategoryName, ct);
        var betterAnswer = string.IsNullOrWhiteSpace(answer) ? s.SuggestedAnswer : answer.Trim();

        var item = new KnowledgeItem(title, category.Name, s.QuestionText, KnowledgeSource.FromInterview,
            difficulty: 3, importance: 3, userId: userId);
        item.UpdateDetails(title, category.Name, null, s.QuestionText, 3, 3, null, null, null,
            betterAnswer, null, null, null, SuggestionJson.Serialize(new List<KnowledgeSourceEntryJson> { entry }));
        item.LinkToInterview(source.EntryId, source.Company, ParseDate(source.Date), source.RoundNo,
            source.RoundStage, source.ApplicationId);
        KnowledgeCategoryOps.Assign(item, category);
        db.Items.Add(item);

        s.MarkAccepted(item.Id, now);
        return new AcceptKnowledgeSuggestionResultDto(item.Id, Merged: false);
    }

    private static List<KnowledgeSourceEntryJson> ReadSourceList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<KnowledgeSourceEntryJson>>(json, SuggestionJson.Options) ?? [];
        }
        catch (JsonException)
        {
            // 老格式或损坏的来源数组:保留空列表,新来源照常写入(不丢用户的新数据)
            return [];
        }
    }

    internal static DateOnly? ParseDate(string? date)
        => DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : null;
}

public sealed class DismissKnowledgeSuggestionCommandHandler(KnowledgeDbContext db, TimeProvider clock)
    : IRequestHandler<DismissKnowledgeSuggestionCommand, Result>
{
    public async Task<Result> Handle(DismissKnowledgeSuggestionCommand request, CancellationToken ct)
    {
        var s = await db.Suggestions.FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == request.UserId, ct);
        if (s is null) return Result.Failure(KnowledgeErrors.NotFound("知识点建议", "knowledge.suggestion.notFound"));
        if (!s.IsPending) return Result.Failure(KnowledgeErrors.Conflict("Suggestion.AlreadyDecided", "knowledge.suggestion.alreadyDecided"));
        s.MarkDismissed(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class AcceptAllKnowledgeSuggestionsCommandHandler(KnowledgeDbContext db, TimeProvider clock)
    : IRequestHandler<AcceptAllKnowledgeSuggestionsCommand, Result<int>>
{
    /// <summary>单次上限:防止一次请求占满事务;剩余的再点一次即可。</summary>
    private const int MaxBatch = 200;

    public async Task<Result<int>> Handle(AcceptAllKnowledgeSuggestionsCommand request, CancellationToken ct)
    {
        var pending = await db.Suggestions
            .Where(x => x.UserId == request.UserId && x.Status == KnowledgeSuggestionStatus.Pending)
            .OrderBy(x => x.CreatedAt)
            .Take(MaxBatch)
            .ToListAsync(ct);

        var now = clock.GetUtcNow();
        foreach (var s in pending)
            await AcceptKnowledgeSuggestionCommandHandler.ApplyAsync(db, request.UserId, s, null, null, now, ct);

        await db.SaveChangesAsync(ct);
        return Result.Success(pending.Count);
    }
}
