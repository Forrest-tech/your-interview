using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>
/// S30(part A)Tracker 备份走后端(真测试库 5434,真 Handler):
///  · 导出 → 清空原账号 → 恢复进新账号 → 再导出,数据逐字段一致(含 Id 与审计时间);
///  · 同一份备份恢复两次:第二次 created=0 / updated=0,行数不变;
///  · 删一条再恢复,该条回来(软删恢复,同一 Id);
///  · 他人账号的 Id → 整份 409 拒绝,一行不写,原主人数据无损;
///  · 引用他人公司/投递的备份 → 400,不写入。
/// </summary>
public sealed class S30BackupRestoreTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly Guid _a = Guid.NewGuid();
    private readonly Guid _b = Guid.NewGuid();
    private bool _available;

    public async Task InitializeAsync()
    {
        await using var db = NewDb(null);
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await PurgeAsync(_a);
        await PurgeAsync(_b);
    }

    private static JobsDbContext NewDb(Guid? currentUser)
        => new(new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options,
            currentUser is null ? null : new TestCurrentUser(currentUser.Value));

    /// <summary>物理清空某用户的 Tracker 数据(模拟「换一个干净的库/账号」)。</summary>
    private static async Task PurgeAsync(Guid user)
    {
        await using var db = NewDb(null);
        await db.GhostingDismissals.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.TrackerPreferences.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.Favorites.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.ApplicationQuestions.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.Communications.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.AnswerTemplates.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.Applications.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.Companies.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
    }

    private async Task<(Guid AppId, Guid TemplateId)> SeedAsync(Guid user)
    {
        await using var db = NewDb(user);
        var company = new Company("S30-" + Guid.NewGuid().ToString("N")[..8], "https://example.com",
            "Software", "Toronto", userId: user);
        company.UpdateProfile("Profile text", "[\"https://example.com/about\"]");
        var idle = new Company("S30-idle-" + Guid.NewGuid().ToString("N")[..8], userId: user);
        db.Companies.AddRange(company, idle);
        await db.SaveChangesAsync();

        var app = new JobApplication(company.Id, "Backend Engineer", "Remote", "https://example.com/job",
            "$150k", "Remote", "LinkedIn", "Summary", userId: user);
        app.SetJdContent("Full JD text", "https://example.com/jd");
        app.SetPriority(Priority.High);
        app.TryWalkToStatus(ApplicationStatus.Interview, "walk");
        app.SetOutreach("Pat", true, "Hi Pat");
        app.ClearDomainEvents();
        var archived = new JobApplication(company.Id, "Old Role", userId: user);
        archived.Archive();
        db.Applications.AddRange(app, archived);
        await db.SaveChangesAsync();

        db.Favorites.Add(new ApplicationFavorite(user, app.Id));
        db.ApplicationQuestions.Add(new ApplicationQuestion(user, app.Id, "Why us?", 1));
        db.ApplicationQuestions.Add(new ApplicationQuestion(user, app.Id, "Team size?", 2));
        var template = new ApplicationAnswerTemplate(user, "Motivation", "Why here?", "Because.", 0);
        db.AnswerTemplates.Add(template);
        var comm = new ApplicationCommunication(app.Id, "Email", "Hello", "Body",
            "Recruiter", "r@example.com", DateTimeOffset.UtcNow.AddDays(-1), user);
        comm.SetMeta("{\"k\":1}");
        comm.SetHandlingStatus("Pending");
        db.Communications.Add(comm);
        var pref = new TrackerPreference(user);
        pref.Update(21, 7);
        db.TrackerPreferences.Add(pref);
        db.GhostingDismissals.Add(new GhostingDismissal(user, archived.Id));
        await db.SaveChangesAsync();
        return (app.Id, template.Id);
    }

    private static async Task<JobsBackupDto> ExportAsync(Guid user)
    {
        await using var db = NewDb(user);
        var r = await new GetJobsBackupQueryHandler(db).Handle(new GetJobsBackupQuery(user), default);
        r.IsSuccess.Should().BeTrue();
        return r.Value!;
    }

    private static async Task<Result<BackupRestoreResultDto>> RestoreAsync(Guid user, JobsBackupDto backup)
    {
        await using var db = NewDb(user);
        return await new RestoreJobsBackupCommandHandler(db).Handle(new RestoreJobsBackupCommand(user, backup), default);
    }

    private static async Task<int> RowCountAsync(Guid user)
    {
        await using var db = NewDb(null);
        return await db.Companies.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.Applications.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.StatusChanges.CountAsync(h => db.Applications.IgnoreQueryFilters()
                .Any(a => a.Id == h.ApplicationId && a.UserId == user))
            + await db.Favorites.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.ApplicationQuestions.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.AnswerTemplates.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.Communications.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.TrackerPreferences.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.GhostingDismissals.IgnoreQueryFilters().CountAsync(x => x.UserId == user);
    }

    [Fact]
    public async Task Export_then_restore_into_a_fresh_user_gives_the_same_data()
    {
        if (!_available) return;
        await SeedAsync(_a);
        var original = await ExportAsync(_a);
        original.Companies.Should().HaveCount(2);
        original.Applications.Should().HaveCount(2);
        original.Applications.SelectMany(a => a.History!).Should().NotBeEmpty();
        original.Favorites.Should().HaveCount(1);
        original.Questions.Should().HaveCount(2);
        original.AnswerTemplates.Should().HaveCount(1);
        original.Communications.Should().HaveCount(1);
        original.Preferences!.StaleDays.Should().Be(21);
        original.Preferences.GhostingDismissed.Should().HaveCount(1);

        await PurgeAsync(_a); // 原账号数据彻底不在(新库/新账号场景)
        var r = await RestoreAsync(_b, original);
        r.IsSuccess.Should().BeTrue(r.Error.Description);
        r.Value!.Created.Should().Be(await RowCountAsync(_b));

        var restored = await ExportAsync(_b);
        restored.Should().BeEquivalentTo(original, o => o.Excluding(x => x.ExportedAt));
    }

    [Fact]
    public async Task Restoring_the_same_backup_twice_is_idempotent_and_brings_back_deleted_items()
    {
        if (!_available) return;
        var (appId, templateId) = await SeedAsync(_a);
        var backup = await ExportAsync(_a);
        var rowsBefore = await RowCountAsync(_a);

        var same = await RestoreAsync(_a, backup);
        same.IsSuccess.Should().BeTrue(same.Error.Description);
        same.Value.Should().Be(new BackupRestoreResultDto(0, 0));

        // 删一条投递、一条问答模板(软删),再恢复:回来的是同一 Id 的同一行
        await using (var db = NewDb(_a))
        {
            (await db.Applications.FirstAsync(x => x.Id == appId)).MarkDeleted();
            (await db.AnswerTemplates.FirstAsync(x => x.Id == templateId)).MarkDeleted();
            await db.SaveChangesAsync();
        }
        (await ExportAsync(_a)).Applications.Should().NotContain(a => a.Id == appId);

        var first = await RestoreAsync(_a, backup);
        first.IsSuccess.Should().BeTrue(first.Error.Description);
        first.Value!.Created.Should().Be(0);
        first.Value.Updated.Should().Be(2);

        var second = await RestoreAsync(_a, backup);
        second.Value.Should().Be(new BackupRestoreResultDto(0, 0));

        (await RowCountAsync(_a)).Should().Be(rowsBefore);
        (await ExportAsync(_a)).Should().BeEquivalentTo(backup, o => o.Excluding(x => x.ExportedAt));
    }

    [Fact]
    public async Task Ids_owned_by_another_user_are_refused_and_nothing_is_written()
    {
        if (!_available) return;
        await SeedAsync(_a);
        var backup = await ExportAsync(_a);
        var ownerRows = await RowCountAsync(_a);

        var r = await RestoreAsync(_b, backup);
        r.IsFailure.Should().BeTrue();
        r.Error.Type.Should().Be(ErrorType.Conflict);
        r.Error.Code.Should().Be("Backup.ForeignIds");
        (await RowCountAsync(_b)).Should().Be(0);
        (await RowCountAsync(_a)).Should().Be(ownerRows);
        (await ExportAsync(_a)).Should().BeEquivalentTo(backup, o => o.Excluding(x => x.ExportedAt));

        // 只混进一条他人的 Id(其余全新)也整份拒绝
        var mixed = backup with
        {
            Companies = [],
            Applications = [],
            Favorites = [],
            Questions = [],
            Communications = [],
            Preferences = null,
            AnswerTemplates = [backup.AnswerTemplates[0],
                backup.AnswerTemplates[0] with { Id = Guid.NewGuid(), Question = "fresh" }],
        };
        var r2 = await RestoreAsync(_b, mixed);
        r2.Error.Code.Should().Be("Backup.ForeignIds");
        (await RowCountAsync(_b)).Should().Be(0);
    }

    [Fact]
    public async Task References_to_another_users_company_or_application_are_rejected()
    {
        if (!_available) return;
        var (appId, _) = await SeedAsync(_a);
        var backup = await ExportAsync(_a);
        var foreignCompanyId = backup.Applications[0].CompanyId;

        // 新 Id 的投递挂在 A 的公司上(公司不在备份里)→ 400
        var app = backup.Applications[0] with { Id = Guid.NewGuid(), History = [] };
        var r = await RestoreAsync(_b, backup with
        {
            Companies = [], Applications = [app with { CompanyId = foreignCompanyId }],
            Favorites = [], Questions = [], AnswerTemplates = [], Communications = [], Preferences = null,
        });
        r.Error.Code.Should().Be("Backup.MissingCompany");

        // 新 Id 的收藏指向 A 的投递 → 400
        var r2 = await RestoreAsync(_b, backup with
        {
            Companies = [], Applications = [], Questions = [], AnswerTemplates = [], Communications = [],
            Preferences = null, Favorites = [new FavoriteBackup(Guid.NewGuid(), appId, null)],
        });
        r2.Error.Code.Should().Be("Backup.MissingApplication");
        (await RowCountAsync(_b)).Should().Be(0);
    }

    [Fact]
    public void Validator_rejects_unknown_status_and_wrong_format_version()
    {
        var v = new RestoreJobsBackupCommandValidator();
        var app = new ApplicationBackup(Guid.NewGuid(), Guid.NewGuid(), "Role", false, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null, "NotAStatus", "High", null, null, null,
            null, null, null, null, null, false, null, null, null, 0, null, null, []);
        var dto = new JobsBackupDto(1, DateTimeOffset.UtcNow, [], [app], [], [], [], [], null);
        v.Validate(new RestoreJobsBackupCommand(Guid.NewGuid(), dto)).IsValid.Should().BeFalse();
        v.Validate(new RestoreJobsBackupCommand(Guid.NewGuid(), dto with { Applications = [app with { Status = "interview" }] }))
            .IsValid.Should().BeTrue();
        v.Validate(new RestoreJobsBackupCommand(Guid.NewGuid(), dto with { FormatVersion = 2, Applications = [] }))
            .IsValid.Should().BeFalse();
        v.Validate(new RestoreJobsBackupCommand(Guid.NewGuid(), dto with
        {
            Applications = [], Preferences = new PreferencesBackup(1, 5, true, []),
        })).IsValid.Should().BeFalse();
        JobsBackupRules.TryParseStatus("3", out _).Should().BeFalse();
    }
}
