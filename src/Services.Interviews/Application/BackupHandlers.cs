using YourInterview.Services.Interviews.Localization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;

namespace YourInterview.Services.Interviews.Application;

// ============================================================================
// S30(part A):Tracker 备份的 Interviews 段。
//
// GET  /api/interviews/backup          STAR 故事、历史复盘归档、历史粘贴材料归档。
// POST /api/interviews/backup/restore  同形状写回当前用户,按 Id 幂等 upsert。
//
// Id 可空:旧备份文件(localStorage 时代的 pb.* 段)没有后端 Id,前端映射后只带
// 自然键 —— 故事按 (用户, clientId)、归档按 (用户, entryKey) 合并。
// 归属口径同 Jobs 备份:任何 Id 已属于其他用户 → 整份 409 拒绝、一行不写;
// 恢复只改本用户的行、从不删除;备份值覆盖现值(恢复 = 放回备份时的样子)。
// ============================================================================

public sealed record StarStoryBackup(
    Guid? Id, string ClientId, string Title, string? Situation, string? Task,
    string? Action, string? Result, string? Tags, int? SortOrder,
    DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);

public sealed record LegacyDebriefBackup(Guid? Id, string EntryKey, string PayloadJson, DateTimeOffset? CreatedAt);

public sealed record LegacyPastedBackup(Guid? Id, string EntryKey, string Content, DateTimeOffset? CreatedAt);

public sealed record InterviewsBackupDto(
    int FormatVersion,
    DateTimeOffset ExportedAt,
    IReadOnlyList<StarStoryBackup> StarStories,
    IReadOnlyList<LegacyDebriefBackup> LegacyDebriefs,
    IReadOnlyList<LegacyPastedBackup> LegacyPasted);

/// <summary>恢复对账:新建行数 / 改动行数(重复恢复同一份文件两者都为 0)。</summary>
public sealed record InterviewsBackupRestoreResultDto(int Created, int Updated);

public static class InterviewsBackupLimits
{
    public const int FormatVersion = 1;
}

public sealed record GetInterviewsBackupQuery(Guid UserId) : IRequest<Result<InterviewsBackupDto>>;

public sealed record RestoreInterviewsBackupCommand(Guid UserId, InterviewsBackupDto Backup)
    : IRequest<Result<InterviewsBackupRestoreResultDto>>;

// ============================ 校验(上限沿用既有导入口径) ============================

public sealed class RestoreInterviewsBackupCommandValidator : AbstractValidator<RestoreInterviewsBackupCommand>
{
    public RestoreInterviewsBackupCommandValidator()
    {
        RuleFor(x => x.Backup).NotNull().WithMessage(_ => InterviewsMessages.Get("interviews.backup.empty"));
        When(x => x.Backup is not null, () =>
        {
            RuleFor(x => x.Backup.FormatVersion).Equal(InterviewsBackupLimits.FormatVersion)
                .WithMessage(_ => InterviewsMessages.Get("interviews.backup.formatVersion"));
            RuleFor(x => x.Backup.StarStories)
                .Must(l => l is null || l.Count <= StarStoryLimits.ImportBatchMax)
                .WithMessage("备份中的故事过多");
            RuleFor(x => x.Backup.LegacyDebriefs)
                .Must(l => l is null || l.Count <= LegacyImportLimits.BatchMax)
                .WithMessage("备份中的复盘过多");
            RuleFor(x => x.Backup.LegacyPasted)
                .Must(l => l is null || l.Count <= LegacyImportLimits.BatchMax)
                .WithMessage("备份中的粘贴材料过多");
            RuleForEach(x => x.Backup.StarStories).ChildRules(s =>
            {
                s.RuleFor(x => x.ClientId).NotEmpty().WithMessage("故事 id 必填")
                    .MaximumLength(StarStoryLimits.ClientIdMax).WithMessage("故事 id 长度不能超过 {MaxLength} 个字符");
                s.RuleFor(x => x.Title).NotEmpty().WithMessage("故事标题必填")
                    .MaximumLength(StarStoryLimits.TitleMax).WithMessage("故事标题长度不能超过 {MaxLength} 个字符");
                s.RuleFor(x => x.Situation).MaximumLength(StarStoryLimits.FieldMax);
                s.RuleFor(x => x.Task).MaximumLength(StarStoryLimits.FieldMax);
                s.RuleFor(x => x.Action).MaximumLength(StarStoryLimits.FieldMax);
                s.RuleFor(x => x.Result).MaximumLength(StarStoryLimits.FieldMax);
                s.RuleFor(x => x.Tags).MaximumLength(StarStoryLimits.TagsMax);
            });
            RuleForEach(x => x.Backup.LegacyDebriefs).ChildRules(d =>
            {
                d.RuleFor(x => x.EntryKey).NotEmpty().WithMessage("复盘必须带归档键")
                    .MaximumLength(LegacyImportLimits.EntryKeyMax).WithMessage("归档键长度不能超过 {MaxLength} 个字符");
                d.RuleFor(x => x.PayloadJson).NotEmpty().MaximumLength(LegacyImportLimits.PayloadMax)
                    .WithMessage("复盘内容过长");
            });
            RuleForEach(x => x.Backup.LegacyPasted).ChildRules(p =>
            {
                p.RuleFor(x => x.EntryKey).NotEmpty().WithMessage("粘贴材料必须带归档键")
                    .MaximumLength(LegacyImportLimits.EntryKeyMax).WithMessage("归档键长度不能超过 {MaxLength} 个字符");
                p.RuleFor(x => x.Content).NotEmpty().MaximumLength(LegacyImportLimits.ContentMax)
                    .WithMessage("粘贴材料过长");
            });
        });
    }
}

// ============================ 导出 ============================

public sealed class GetInterviewsBackupQueryHandler(InterviewsDbContext db)
    : IRequestHandler<GetInterviewsBackupQuery, Result<InterviewsBackupDto>>
{
    public async Task<Result<InterviewsBackupDto>> Handle(GetInterviewsBackupQuery request, CancellationToken ct)
    {
        var me = request.UserId;
        var stories = await db.StarStories.AsNoTracking()
            .Where(s => s.UserId == me)
            .OrderBy(s => s.SortOrder).ThenBy(s => s.CreatedAt).ThenBy(s => s.Id)
            .Select(s => new StarStoryBackup(s.Id, s.ClientId, s.Title, s.Situation, s.Task, s.Action,
                s.Result, s.Tags, s.SortOrder, s.CreatedAt, s.UpdatedAt))
            .ToListAsync(ct);
        var debriefs = await db.LegacyDebriefs.AsNoTracking()
            .Where(d => d.UserId == me)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id)
            .Select(d => new LegacyDebriefBackup(d.Id, d.EntryKey, d.PayloadJson, d.CreatedAt))
            .ToListAsync(ct);
        var pasted = await db.LegacyPastedMaterials.AsNoTracking()
            .Where(p => p.UserId == me)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => new LegacyPastedBackup(p.Id, p.EntryKey, p.Content, p.CreatedAt))
            .ToListAsync(ct);
        return Result.Success(new InterviewsBackupDto(
            InterviewsBackupLimits.FormatVersion, DateTimeOffset.UtcNow, stories, debriefs, pasted));
    }
}

// ============================ 恢复 ============================

public sealed class RestoreInterviewsBackupCommandHandler(InterviewsDbContext db)
    : IRequestHandler<RestoreInterviewsBackupCommand, Result<InterviewsBackupRestoreResultDto>>
{
    public async Task<Result<InterviewsBackupRestoreResultDto>> Handle(
        RestoreInterviewsBackupCommand request, CancellationToken ct)
    {
        var me = request.UserId;
        var stories = request.Backup.StarStories ?? [];
        var debriefs = (request.Backup.LegacyDebriefs ?? [])
            .Select(d => d with { EntryKey = LegacyEntryKeyRules.Normalize(d.EntryKey) }).ToList();
        var pasted = (request.Backup.LegacyPasted ?? [])
            .Select(p => p with { EntryKey = LegacyEntryKeyRules.Normalize(p.EntryKey) }).ToList();

        // 段内重复(同 Id 或同自然键出现两次):无法判断以哪条为准 → 拒绝。
        if (HasDuplicates(stories.Where(s => s.Id is not null).Select(s => s.Id!.Value))
            || HasDuplicates(stories.Select(s => s.ClientId), StringComparer.Ordinal)
            || HasDuplicates(debriefs.Where(d => d.Id is not null).Select(d => d.Id!.Value))
            || HasDuplicates(debriefs.Select(d => d.EntryKey), StringComparer.Ordinal)
            || HasDuplicates(pasted.Where(p => p.Id is not null).Select(p => p.Id!.Value))
            || HasDuplicates(pasted.Select(p => p.EntryKey), StringComparer.Ordinal))
            return Fail(InterviewsErrors.Validation("Backup.DuplicateKeys", "interviews.backup.duplicateKeys"));

        // ---- 1) 归属闸 ----
        var storyIds = stories.Where(s => s.Id is not null).Select(s => s.Id!.Value).ToArray();
        var debriefIds = debriefs.Where(d => d.Id is not null).Select(d => d.Id!.Value).ToArray();
        var pastedIds = pasted.Where(p => p.Id is not null).Select(p => p.Id!.Value).ToArray();
        var foreign =
            await db.StarStories.IgnoreQueryFilters().CountAsync(x => storyIds.Contains(x.Id) && x.UserId != me, ct)
            + await db.LegacyDebriefs.IgnoreQueryFilters().CountAsync(x => debriefIds.Contains(x.Id) && x.UserId != me, ct)
            + await db.LegacyPastedMaterials.IgnoreQueryFilters().CountAsync(x => pastedIds.Contains(x.Id) && x.UserId != me, ct);
        if (foreign > 0)
            return Fail(InterviewsErrors.Conflict("Backup.ForeignIds", "interviews.backup.foreignIds", foreign));

        // ---- 2) STAR 故事:按 Id → 按 clientId → 新建 ----
        var myStories = await db.StarStories.IgnoreQueryFilters().Where(x => x.UserId == me).ToListAsync(ct);
        var storyById = myStories.ToDictionary(x => x.Id);
        var storyByClient = myStories.ToDictionary(x => x.ClientId, StringComparer.Ordinal);
        var nextOrder = myStories.Count == 0 ? 0 : myStories.Max(x => x.SortOrder);
        foreach (var s in stories)
        {
            StarStory? row = null;
            if (s.Id is { } id) storyById.TryGetValue(id, out row);
            row ??= storyByClient.GetValueOrDefault(s.ClientId);
            if (row is null)
            {
                row = StarStory.Rehydrate(s.Id ?? Guid.NewGuid(), me, s.ClientId);
                db.StarStories.Add(row);
                storyByClient[s.ClientId] = row;
            }
            else if (row.ClientId != s.ClientId)
            {
                if (storyByClient.ContainsKey(s.ClientId))
                    return Fail(InterviewsErrors.Conflict("Backup.StoryKeyTaken", "interviews.backup.storyKeyTaken"));
                storyByClient.Remove(row.ClientId);
                row.SetClientId(s.ClientId);
                storyByClient[s.ClientId] = row;
            }
            var isNew = db.Entry(row).State == EntityState.Added;
            var order = s.SortOrder ?? (isNew ? ++nextOrder : row.SortOrder);
            row.ApplyBackup(s.Title, s.Situation, s.Task, s.Action, s.Result, s.Tags, order,
                s.CreatedAt, s.UpdatedAt);
        }

        // ---- 3) 历史复盘 / 粘贴材料归档:按 Id → 按 entryKey → 新建 ----
        var myDebriefs = await db.LegacyDebriefs.IgnoreQueryFilters().Where(x => x.UserId == me).ToListAsync(ct);
        var debriefById = myDebriefs.ToDictionary(x => x.Id);
        var debriefByKey = myDebriefs.ToDictionary(x => x.EntryKey, StringComparer.Ordinal);
        foreach (var d in debriefs)
        {
            LegacyDebrief? row = null;
            if (d.Id is { } id) debriefById.TryGetValue(id, out row);
            row ??= debriefByKey.GetValueOrDefault(d.EntryKey);
            if (row is null)
            {
                row = LegacyDebrief.Rehydrate(d.Id ?? Guid.NewGuid(), me, d.EntryKey, d.PayloadJson);
                db.LegacyDebriefs.Add(row);
            }
            else if (row.EntryKey != d.EntryKey)
            {
                if (debriefByKey.ContainsKey(d.EntryKey))
                    return Fail(InterviewsErrors.Conflict("Backup.ArchiveKeyTaken", "interviews.backup.debriefKeyTaken"));
                debriefByKey.Remove(row.EntryKey);
            }
            row.ApplyBackup(d.EntryKey, d.PayloadJson, d.CreatedAt);
            debriefByKey[d.EntryKey] = row;
        }

        var myPasted = await db.LegacyPastedMaterials.IgnoreQueryFilters().Where(x => x.UserId == me).ToListAsync(ct);
        var pastedById = myPasted.ToDictionary(x => x.Id);
        var pastedByKey = myPasted.ToDictionary(x => x.EntryKey, StringComparer.Ordinal);
        foreach (var p in pasted)
        {
            LegacyPastedMaterial? row = null;
            if (p.Id is { } id) pastedById.TryGetValue(id, out row);
            row ??= pastedByKey.GetValueOrDefault(p.EntryKey);
            if (row is null)
            {
                row = LegacyPastedMaterial.Rehydrate(p.Id ?? Guid.NewGuid(), me, p.EntryKey, p.Content);
                db.LegacyPastedMaterials.Add(row);
            }
            else if (row.EntryKey != p.EntryKey)
            {
                if (pastedByKey.ContainsKey(p.EntryKey))
                    return Fail(InterviewsErrors.Conflict("Backup.ArchiveKeyTaken", "interviews.backup.pastedKeyTaken"));
                pastedByKey.Remove(row.EntryKey);
            }
            row.ApplyBackup(p.EntryKey, p.Content, p.CreatedAt);
            pastedByKey[p.EntryKey] = row;
        }

        // ---- 4) 一次落库(单事务) ----
        db.ChangeTracker.DetectChanges();
        var created = db.ChangeTracker.Entries().Count(e => e.State == EntityState.Added);
        var updated = db.ChangeTracker.Entries().Count(e => e.State == EntityState.Modified);
        try
        {
            if (created + updated > 0) await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DbUpdateException || TransientConcurrency.IsTransient(ex))
        {
            db.ChangeTracker.Clear();
            var state = (ex.InnerException as PostgresException)?.SqlState;
            return Fail(state == "22001"
                ? InterviewsErrors.Validation("Backup.FieldTooLong", "interviews.backup.fieldTooLong")
                : InterviewsErrors.Conflict("Backup.SaveConflict", "interviews.backup.saveConflict"));
        }
        return Result.Success(new InterviewsBackupRestoreResultDto(created, updated));
    }

    private static Result<InterviewsBackupRestoreResultDto> Fail(Error e)
        => Result.Failure<InterviewsBackupRestoreResultDto>(e);

    private static bool HasDuplicates<T>(IEnumerable<T> keys, IEqualityComparer<T>? cmp = null)
    {
        var seen = new HashSet<T>(cmp);
        foreach (var k in keys) if (!seen.Add(k)) return true;
        return false;
    }
}
