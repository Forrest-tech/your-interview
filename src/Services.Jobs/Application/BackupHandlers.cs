using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;

namespace YourInterview.Services.Jobs.Application;

// ============================================================================
// S30(part A):Tracker 备份走后端。
//
// GET  /api/jobs/backup          当前用户的投递、公司、收藏、自备问题、问答库、沟通记录、偏好。
// POST /api/jobs/backup/restore  把同形状的备份写回当前用户:按 Id 幂等 upsert。
//
// 归属口径(本票取舍,理由见 PR):
//   · 备份里的 Id 若已被**其他用户**的行占用 → 整份恢复拒绝(409 ProblemDetails),
//     一行都不写。不选「换新 Id 再插入」:换 Id 会让同一份文件第二次恢复再插一遍
//     (破坏幂等),还会切断 Interviews 侧按投递 Id 的关联(条目 JobApplicationId)。
//   · 恢复只会改「当前用户自己的行」(按 Id 且 UserId == 当前用户加载出来的行),
//     新行一律盖当前用户的章;主键唯一约束兜底,并发下也写不进别人的行。
//   · 恢复从不删除:备份之后新建的数据原样保留。
//   · 恢复不发领域事件:状态直接落位(不重放邀请/流转事件)。
// ============================================================================

public sealed record JobsBackupDto(
    int FormatVersion,
    DateTimeOffset ExportedAt,
    IReadOnlyList<CompanyBackup> Companies,
    IReadOnlyList<ApplicationBackup> Applications,
    IReadOnlyList<FavoriteBackup> Favorites,
    IReadOnlyList<QuestionBackup> Questions,
    IReadOnlyList<AnswerTemplateBackup> AnswerTemplates,
    IReadOnlyList<CommunicationBackup> Communications,
    PreferencesBackup? Preferences);

/// <summary>恢复对账:新建行数 / 改动行数(重复恢复同一份文件两者都为 0)。</summary>
public sealed record BackupRestoreResultDto(int Created, int Updated);

public static class JobsBackupLimits
{
    public const int FormatVersion = 1;
    /// <summary>单段条数上限(防滥用;真实账号远低于此)。</summary>
    public const int SectionMax = 20000;
}

public sealed record GetJobsBackupQuery(Guid UserId) : IRequest<Result<JobsBackupDto>>;

public sealed record RestoreJobsBackupCommand(Guid UserId, JobsBackupDto Backup)
    : IRequest<Result<BackupRestoreResultDto>>;

// ============================ 校验 ============================

public sealed class RestoreJobsBackupCommandValidator : AbstractValidator<RestoreJobsBackupCommand>
{
    public RestoreJobsBackupCommandValidator()
    {
        RuleFor(x => x.Backup).NotNull().WithMessage("备份内容不能为空");
        When(x => x.Backup is not null, () =>
        {
            RuleFor(x => x.Backup.FormatVersion).Equal(JobsBackupLimits.FormatVersion)
                .WithMessage("不支持的备份格式版本");
            RuleFor(x => x.Backup.Companies).Must(l => l is null || l.Count <= JobsBackupLimits.SectionMax)
                .WithMessage("备份中的公司过多");
            RuleFor(x => x.Backup.Applications).Must(l => l is null || l.Count <= JobsBackupLimits.SectionMax)
                .WithMessage("备份中的投递过多");
            RuleFor(x => x.Backup.Favorites).Must(l => l is null || l.Count <= JobsBackupLimits.SectionMax)
                .WithMessage("备份中的收藏过多");
            RuleFor(x => x.Backup.Questions).Must(l => l is null || l.Count <= JobsBackupLimits.SectionMax)
                .WithMessage("备份中的自备问题过多");
            RuleFor(x => x.Backup.AnswerTemplates).Must(l => l is null || l.Count <= JobsBackupLimits.SectionMax)
                .WithMessage("备份中的问答模板过多");
            RuleFor(x => x.Backup.Communications).Must(l => l is null || l.Count <= JobsBackupLimits.SectionMax)
                .WithMessage("备份中的沟通记录过多");

            RuleForEach(x => x.Backup.Companies).ChildRules(c =>
            {
                c.RuleFor(x => x.Id).NotEmpty().WithMessage("备份中的公司缺少 id");
                c.RuleFor(x => x.Name).NotEmpty().WithMessage("备份中的公司缺少名称");
            });
            RuleForEach(x => x.Backup.Applications).ChildRules(a =>
            {
                a.RuleFor(x => x.Id).NotEmpty().WithMessage("备份中的投递缺少 id");
                a.RuleFor(x => x.CompanyId).NotEmpty().WithMessage("备份中的投递缺少公司 id");
                a.RuleFor(x => x.Role).NotEmpty().WithMessage("备份中的投递缺少岗位");
                a.RuleFor(x => x.Status).Must(s => JobsBackupRules.TryParseStatus(s, out _))
                    .WithMessage("备份中的投递状态无法识别");
                a.RuleFor(x => x.Priority).Must(p => p is null || JobsBackupRules.TryParsePriority(p, out _))
                    .WithMessage("备份中的投递优先级无法识别");
                a.RuleForEach(x => x.History).ChildRules(h =>
                {
                    h.RuleFor(x => x.Id).NotEmpty().WithMessage("备份中的流转历史缺少 id");
                    h.RuleFor(x => x.Status).Must(s => JobsBackupRules.TryParseStatus(s, out _))
                        .WithMessage("备份中的流转历史状态无法识别");
                });
            });
            RuleForEach(x => x.Backup.Favorites).ChildRules(f =>
            {
                f.RuleFor(x => x.Id).NotEmpty().WithMessage("备份中的收藏缺少 id");
                f.RuleFor(x => x.ApplicationId).NotEmpty().WithMessage("备份中的收藏缺少投递 id");
            });
            RuleForEach(x => x.Backup.Questions).ChildRules(q =>
            {
                q.RuleFor(x => x.Id).NotEmpty().WithMessage("备份中的自备问题缺少 id");
                q.RuleFor(x => x.ApplicationId).NotEmpty().WithMessage("备份中的自备问题缺少投递 id");
                q.RuleFor(x => x.Text).NotEmpty().WithMessage("备份中的自备问题缺少正文");
            });
            RuleForEach(x => x.Backup.AnswerTemplates).ChildRules(t =>
            {
                t.RuleFor(x => x.Id).NotEmpty().WithMessage("备份中的问答模板缺少 id");
                t.RuleFor(x => x.Category).NotEmpty().WithMessage("备份中的问答模板缺少分类");
                t.RuleFor(x => x.Question).NotEmpty().WithMessage("备份中的问答模板缺少问题");
                t.RuleFor(x => x.Answer).NotNull().WithMessage("备份中的问答模板缺少回答");
            });
            RuleForEach(x => x.Backup.Communications).ChildRules(m =>
            {
                m.RuleFor(x => x.Id).NotEmpty().WithMessage("备份中的沟通记录缺少 id");
                m.RuleFor(x => x.ApplicationId).NotEmpty().WithMessage("备份中的沟通记录缺少投递 id");
                m.RuleFor(x => x.Type).NotEmpty().WithMessage("备份中的沟通记录缺少类型");
                m.RuleFor(x => x.Content).NotNull().WithMessage("备份中的沟通记录缺少正文");
            });
            When(x => x.Backup.Preferences is not null, () =>
            {
                RuleFor(x => x.Backup.Preferences!.StaleDays)
                    .InclusiveBetween(TrackerPreference.MinStaleDays, TrackerPreference.MaxStaleDays)
                    .WithMessage("备份中的停滞阈值超出范围");
                RuleFor(x => x.Backup.Preferences!.WeeklyGoal)
                    .InclusiveBetween(TrackerPreference.MinWeeklyGoal, TrackerPreference.MaxWeeklyGoal)
                    .WithMessage("备份中的每周目标超出范围");
            });
        });
    }
}

public static class JobsBackupRules
{
    /// <summary>状态名解析:大小写不敏感,只认枚举名(拒绝 "3" 这类数字串)。</summary>
    public static bool TryParseStatus(string? s, out ApplicationStatus status)
    {
        status = default;
        return !string.IsNullOrWhiteSpace(s) && !char.IsDigit(s.Trim()[0])
            && Enum.TryParse(s.Trim(), ignoreCase: true, out status) && Enum.IsDefined(status);
    }

    public static bool TryParsePriority(string? s, out Priority priority)
    {
        priority = default;
        return !string.IsNullOrWhiteSpace(s) && !char.IsDigit(s.Trim()[0])
            && Enum.TryParse(s.Trim(), ignoreCase: true, out priority) && Enum.IsDefined(priority);
    }

    /// <summary>段内同一 Id 出现两次:文件被拼接/手改过,无法判断以哪条为准 → 拒绝。</summary>
    public static bool HasDuplicates(IEnumerable<Guid> ids)
    {
        var seen = new HashSet<Guid>();
        foreach (var id in ids) if (!seen.Add(id)) return true;
        return false;
    }
}

// ============================ 导出 ============================

public sealed class GetJobsBackupQueryHandler(JobsDbContext db)
    : IRequestHandler<GetJobsBackupQuery, Result<JobsBackupDto>>
{
    public async Task<Result<JobsBackupDto>> Handle(GetJobsBackupQuery request, CancellationToken ct)
    {
        var me = request.UserId;

        var companies = await db.Companies.AsNoTracking()
            .Where(c => c.UserId == me)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .ToListAsync(ct);

        var apps = await db.Applications.AsNoTracking()
            .Where(a => a.UserId == me)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .ToListAsync(ct);
        var appIds = apps.Select(a => a.Id).ToArray();

        var history = (await db.StatusChanges.AsNoTracking()
                .Where(h => appIds.Contains(h.ApplicationId))
                .ToListAsync(ct))
            .GroupBy(h => h.ApplicationId)
            .ToDictionary(g => g.Key, g => g.OrderBy(h => h.ChangedAt).ThenBy(h => h.Id).ToList());

        var favorites = await db.Favorites.AsNoTracking()
            .Where(f => f.UserId == me && appIds.Contains(f.ApplicationId))
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.Id)
            .Select(f => new FavoriteBackup(f.Id, f.ApplicationId, f.CreatedAt))
            .ToListAsync(ct);

        var questions = await db.ApplicationQuestions.AsNoTracking()
            .Where(q => q.UserId == me && appIds.Contains(q.ApplicationId))
            .OrderBy(q => q.ApplicationId).ThenBy(q => q.SortOrder).ThenBy(q => q.Id)
            .Select(q => new QuestionBackup(q.Id, q.ApplicationId, q.Text, q.SortOrder, q.CreatedAt, q.UpdatedAt))
            .ToListAsync(ct);

        // 问答库的全局过滤器只滤软删(不带归属),这里显式按 UserId 收口。
        var templates = await db.AnswerTemplates.AsNoTracking()
            .Where(t => t.UserId == me)
            .OrderBy(t => t.Category).ThenBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new AnswerTemplateBackup(t.Id, t.Category, t.Question, t.Answer, t.SortOrder,
                t.CreatedAt, t.UpdatedAt))
            .ToListAsync(ct);

        var communications = await db.Communications.AsNoTracking()
            .Where(m => m.UserId == me && appIds.Contains(m.ApplicationId))
            .OrderBy(m => m.OccurredAt).ThenBy(m => m.Id)
            .Select(m => new CommunicationBackup(m.Id, m.ApplicationId, m.Type, m.Subject, m.Content,
                m.ContactName, m.ContactEmail, m.OccurredAt, m.MetaJson, m.HandlingStatus,
                m.CreatedAt, m.UpdatedAt))
            .ToListAsync(ct);

        var pref = await db.TrackerPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == me, ct);
        var dismissed = await db.GhostingDismissals.AsNoTracking()
            .Where(d => d.UserId == me && appIds.Contains(d.ApplicationId))
            .OrderBy(d => d.ApplicationId)
            .Select(d => d.ApplicationId)
            .ToListAsync(ct);
        PreferencesBackup? prefs = pref is null && dismissed.Count == 0
            ? null
            : new PreferencesBackup(
                pref?.StaleDays ?? TrackerPreference.DefaultStaleDays,
                pref?.WeeklyGoal ?? TrackerPreference.DefaultWeeklyGoal,
                pref?.WeeklyGoalSet ?? false,
                dismissed);

        return Result.Success(new JobsBackupDto(
            JobsBackupLimits.FormatVersion,
            DateTimeOffset.UtcNow,
            companies.Select(c => new CompanyBackup(c.Id, c.Name, c.Website, c.Industry, c.Location,
                c.LogoUrl, c.Notes, c.IsBlacklisted, c.EmployeeCount, c.CompanyType, c.Profile,
                c.ProfileSourcesJson, c.CreatedAt, c.UpdatedAt)).ToList(),
            apps.Select(a => ToBackup(a, history.GetValueOrDefault(a.Id))).ToList(),
            favorites, questions, templates, communications, prefs));
    }

    private static ApplicationBackup ToBackup(JobApplication a, List<ApplicationStatusChange>? history)
        => new(a.Id, a.CompanyId, a.Role, a.IsArchived, a.Location, a.Link, a.Salary, a.WorkMode,
            a.Source, a.JdSummary, a.JdText, a.JdSourceUrl, a.CompanyDescription, a.WorkAuthorization,
            a.JobType, a.Requirements, a.Benefits, a.SectionsJson, a.Status.ToString(), a.Priority.ToString(),
            a.AppliedDate, a.Deadline, a.NextFollowUpAt, a.ResumeScore, a.PassRateEstimate,
            a.MatchKeywords, a.Notes, a.PosterName, a.NeedsConnectFirst, a.OutreachMessage,
            a.OutreachSentAt, a.RejectionReason, a.InvitationRoundCount, a.CreatedAt, a.UpdatedAt,
            (history ?? []).Select(h => new StatusChangeBackup(h.Id, h.Status.ToString(), h.Note, h.ChangedAt))
                .ToList());
}

// ============================ 恢复 ============================

public sealed class RestoreJobsBackupCommandHandler(JobsDbContext db)
    : IRequestHandler<RestoreJobsBackupCommand, Result<BackupRestoreResultDto>>
{
    public async Task<Result<BackupRestoreResultDto>> Handle(RestoreJobsBackupCommand request, CancellationToken ct)
    {
        var me = request.UserId;
        var b = request.Backup;
        var companies = b.Companies ?? [];
        var apps = b.Applications ?? [];
        var favorites = b.Favorites ?? [];
        var questions = b.Questions ?? [];
        var templates = b.AnswerTemplates ?? [];
        var comms = b.Communications ?? [];
        var history = apps.SelectMany(a => a.History ?? []).ToList();
        var dismissed = (b.Preferences?.GhostingDismissed ?? []).Distinct().ToList();

        if (JobsBackupRules.HasDuplicates(companies.Select(x => x.Id))
            || JobsBackupRules.HasDuplicates(apps.Select(x => x.Id))
            || JobsBackupRules.HasDuplicates(history.Select(x => x.Id))
            || JobsBackupRules.HasDuplicates(favorites.Select(x => x.Id))
            || JobsBackupRules.HasDuplicates(questions.Select(x => x.Id))
            || JobsBackupRules.HasDuplicates(templates.Select(x => x.Id))
            || JobsBackupRules.HasDuplicates(comms.Select(x => x.Id)))
            return Result.Failure<BackupRestoreResultDto>(Error.Validation(
                "Backup.DuplicateIds", "备份文件中有重复的记录 id,无法判断以哪条为准"));

        // ---- 1) 归属闸:任何 Id 已属于其他用户 → 整份拒绝,一行都不写 ----
        var companyIds = companies.Select(x => x.Id).ToArray();
        var appIds = apps.Select(x => x.Id).ToArray();
        var historyIds = history.Select(x => x.Id).ToArray();
        var favoriteIds = favorites.Select(x => x.Id).ToArray();
        var questionIds = questions.Select(x => x.Id).ToArray();
        var templateIds = templates.Select(x => x.Id).ToArray();
        var commIds = comms.Select(x => x.Id).ToArray();

        var foreign =
            await db.Companies.IgnoreQueryFilters().CountAsync(x => companyIds.Contains(x.Id) && x.UserId != me, ct)
            + await db.Applications.IgnoreQueryFilters().CountAsync(x => appIds.Contains(x.Id) && x.UserId != me, ct)
            + await db.StatusChanges
                .Where(h => historyIds.Contains(h.Id))
                .Join(db.Applications.IgnoreQueryFilters(), h => h.ApplicationId, a => a.Id, (h, a) => a.UserId)
                .CountAsync(u => u != me, ct)
            + await db.Favorites.IgnoreQueryFilters().CountAsync(x => favoriteIds.Contains(x.Id) && x.UserId != me, ct)
            + await db.ApplicationQuestions.IgnoreQueryFilters().CountAsync(x => questionIds.Contains(x.Id) && x.UserId != me, ct)
            + await db.AnswerTemplates.IgnoreQueryFilters().CountAsync(x => templateIds.Contains(x.Id) && x.UserId != me, ct)
            + await db.Communications.IgnoreQueryFilters().CountAsync(x => commIds.Contains(x.Id) && x.UserId != me, ct);
        if (foreign > 0)
            return Result.Failure<BackupRestoreResultDto>(Error.Conflict(
                "Backup.ForeignIds",
                $"备份中有 {foreign} 条记录属于其他账号,已拒绝恢复(未写入任何数据)。只能恢复本账号导出的备份。"));

        // ---- 2) 公司:按 Id → 按同名(公司名按用户唯一)→ 新建 ----
        var myCompanies = await db.Companies.IgnoreQueryFilters().Where(x => x.UserId == me).ToListAsync(ct);
        var companyById = myCompanies.ToDictionary(x => x.Id);
        var companyByName = new Dictionary<string, Company>(StringComparer.Ordinal);
        foreach (var c in myCompanies) companyByName.TryAdd(c.Name, c);
        var companyMap = new Dictionary<Guid, Guid>();
        foreach (var c in companies)
        {
            if (!companyById.TryGetValue(c.Id, out var row) && !companyByName.TryGetValue(c.Name, out row))
            {
                row = Company.Rehydrate(c.Id, me);
                db.Companies.Add(row);
                companyById[c.Id] = row;
            }
            if (companyByName.TryGetValue(c.Name, out var holder) && !ReferenceEquals(holder, row))
                return Result.Failure<BackupRestoreResultDto>(Error.Conflict(
                    "Backup.CompanyNameTaken", $"公司「{c.Name}」已存在另一条记录,无法按备份改名"));
            if (row.Name.Length > 0 && row.Name != c.Name) companyByName.Remove(row.Name);
            row.ApplyBackup(c);
            companyByName[c.Name] = row;
            companyMap[c.Id] = row.Id;
        }

        // ---- 3) 投递 + 流转历史 ----
        var myApps = (await db.Applications.IgnoreQueryFilters()
                .Where(x => x.UserId == me && appIds.Contains(x.Id)).ToListAsync(ct))
            .ToDictionary(x => x.Id);
        var existingHistoryIds = (await db.StatusChanges
                .Where(h => historyIds.Contains(h.Id)).Select(h => h.Id).ToListAsync(ct))
            .ToHashSet();
        foreach (var a in apps)
        {
            Guid companyId;
            if (companyMap.TryGetValue(a.CompanyId, out var mapped)) companyId = mapped;
            else if (companyById.ContainsKey(a.CompanyId)) companyId = a.CompanyId;
            else
                return Result.Failure<BackupRestoreResultDto>(Error.Validation(
                    "Backup.MissingCompany", $"投递「{a.Role}」引用的公司不在备份里,也不在本账号中"));

            JobsBackupRules.TryParseStatus(a.Status, out var status);
            var priority = Priority.Medium;
            if (a.Priority is not null) JobsBackupRules.TryParsePriority(a.Priority, out priority);

            if (!myApps.TryGetValue(a.Id, out var row))
            {
                row = JobApplication.Rehydrate(a.Id, me);
                db.Applications.Add(row);
                myApps[a.Id] = row;
            }
            row.ApplyBackup(a, companyId, status, priority);

            foreach (var h in a.History ?? [])
            {
                if (existingHistoryIds.Contains(h.Id)) continue; // 历史只追加,不改写
                JobsBackupRules.TryParseStatus(h.Status, out var hs);
                db.StatusChanges.Add(ApplicationStatusChange.Rehydrate(h.Id, row.Id, hs, h.Note, h.ChangedAt));
            }
        }

        // 子数据引用的投递:须在本次备份里,或已是本账号的投递(含软删)。
        var referencedAppIds = favorites.Select(x => x.ApplicationId)
            .Concat(questions.Select(x => x.ApplicationId))
            .Concat(comms.Select(x => x.ApplicationId))
            .Concat(dismissed)
            .Where(id => !myApps.ContainsKey(id))
            .Distinct().ToArray();
        var otherOwnedAppIds = (await db.Applications.IgnoreQueryFilters()
                .Where(x => x.UserId == me && referencedAppIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct))
            .ToHashSet();
        bool AppKnown(Guid id) => myApps.ContainsKey(id) || otherOwnedAppIds.Contains(id);
        var unknown = referencedAppIds.Count(id => !otherOwnedAppIds.Contains(id));
        if (unknown > 0)
            return Result.Failure<BackupRestoreResultDto>(Error.Validation(
                "Backup.MissingApplication",
                $"备份中有 {unknown} 个投递引用既不在备份里,也不在本账号中"));

        // ---- 4) 收藏:按 Id → 按 (用户, 投递) 自然键 → 新建 ----
        var favAppIds = favorites.Select(x => x.ApplicationId).ToArray();
        var myFavorites = await db.Favorites.IgnoreQueryFilters()
            .Where(x => x.UserId == me && (favoriteIds.Contains(x.Id) || favAppIds.Contains(x.ApplicationId)))
            .ToListAsync(ct);
        var favById = myFavorites.ToDictionary(x => x.Id);
        var favByApp = myFavorites.GroupBy(x => x.ApplicationId).ToDictionary(g => g.Key, g => g.First());
        foreach (var f in favorites)
        {
            if (!AppKnown(f.ApplicationId)) continue;
            if (favById.TryGetValue(f.Id, out var row) || favByApp.TryGetValue(f.ApplicationId, out row))
            {
                row.ApplyBackup();
                continue;
            }
            row = ApplicationFavorite.Rehydrate(f.Id, me, f.ApplicationId, f.CreatedAt);
            db.Favorites.Add(row);
            favByApp[f.ApplicationId] = row;
        }

        // ---- 5) 自备问题 / 问答库 / 沟通记录:按 Id upsert ----
        var myQuestions = (await db.ApplicationQuestions.IgnoreQueryFilters()
            .Where(x => x.UserId == me && questionIds.Contains(x.Id)).ToListAsync(ct)).ToDictionary(x => x.Id);
        foreach (var q in questions)
        {
            if (!myQuestions.TryGetValue(q.Id, out var row))
            {
                row = ApplicationQuestion.Rehydrate(q.Id, me);
                db.ApplicationQuestions.Add(row);
            }
            row.ApplyBackup(q, q.ApplicationId);
        }

        var myTemplates = (await db.AnswerTemplates.IgnoreQueryFilters()
            .Where(x => x.UserId == me && templateIds.Contains(x.Id)).ToListAsync(ct)).ToDictionary(x => x.Id);
        foreach (var t in templates)
        {
            if (!myTemplates.TryGetValue(t.Id, out var row))
            {
                row = ApplicationAnswerTemplate.Rehydrate(t.Id, me);
                db.AnswerTemplates.Add(row);
            }
            row.ApplyBackup(t);
        }

        var myComms = (await db.Communications.IgnoreQueryFilters()
            .Where(x => x.UserId == me && commIds.Contains(x.Id)).ToListAsync(ct)).ToDictionary(x => x.Id);
        foreach (var m in comms)
        {
            if (!myComms.TryGetValue(m.Id, out var row))
            {
                row = ApplicationCommunication.Rehydrate(m.Id, me);
                db.Communications.Add(row);
            }
            row.ApplyBackup(m, m.ApplicationId);
        }

        // ---- 6) 偏好 + 「不再提示」 ----
        if (b.Preferences is { } p)
        {
            var pref = await db.TrackerPreferences.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.UserId == me, ct);
            if (pref is null)
            {
                pref = new TrackerPreference(me);
                db.TrackerPreferences.Add(pref);
            }
            pref.ApplyBackup(p.StaleDays, p.WeeklyGoal, p.WeeklyGoalSet);

            var existingDismissed = (await db.GhostingDismissals.IgnoreQueryFilters()
                    .Where(x => x.UserId == me && dismissed.Contains(x.ApplicationId))
                    .Select(x => x.ApplicationId).ToListAsync(ct))
                .ToHashSet();
            foreach (var appId in dismissed.Where(id => !existingDismissed.Contains(id)))
                db.GhostingDismissals.Add(new GhostingDismissal(me, appId));
        }

        // ---- 7) 一次落库(单事务):对账 = 新建行 / 实际改动行 ----
        db.ChangeTracker.DetectChanges();
        var created = db.ChangeTracker.Entries().Count(e => e.State == EntityState.Added);
        var updated = db.ChangeTracker.Entries().Count(e => e.State == EntityState.Modified);
        try
        {
            if (created + updated > 0) await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            db.ChangeTracker.Clear();
            return Result.Failure<BackupRestoreResultDto>(BackupSaveErrors.Map(ex));
        }
        return Result.Success(new BackupRestoreResultDto(created, updated));
    }
}

internal static class BackupSaveErrors
{
    /// <summary>落库失败映射为 ProblemDetails 可读错误(超长 400 / 唯一键或并发 409),不回原始异常。</summary>
    public static Error Map(DbUpdateException ex)
    {
        var state = (ex.InnerException as PostgresException)?.SqlState;
        return state switch
        {
            "22001" => Error.Validation("Backup.FieldTooLong", "备份中有字段超过长度上限,恢复已取消(未写入任何数据)"),
            "23503" => Error.Validation("Backup.BrokenReference", "备份中有记录引用了不存在的数据,恢复已取消(未写入任何数据)"),
            _ => Error.Conflict("Backup.SaveConflict", "恢复与现有数据或并发操作冲突,未写入任何数据,请重试"),
        };
    }
}
