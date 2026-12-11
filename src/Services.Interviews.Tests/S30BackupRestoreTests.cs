using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S30(part A)Tracker 备份的 Interviews 段(真测试库 5434,真 Handler):
///  · STAR 故事 / 历史复盘 / 历史粘贴材料:导出 → 清空原账号 → 恢复进新账号 → 再导出,逐字段一致;
///  · 同一份备份恢复两次幂等(第二次 0/0),删掉的故事恢复后回来(同一 Id);
///  · 他人账号的 Id → 整份 409 拒绝,一行不写;
///  · 旧格式(无 Id,只有 clientId / 归档键)按自然键合并,重复恢复幂等。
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
        await using var db = NewDb(_a);
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (_available) await TestDbMigrator.MigrateOnceAsync(db);
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await PurgeAsync(_a);
        await PurgeAsync(_b);
    }

    private static InterviewsDbContext NewDb(Guid currentUser)
        => new(new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(Cs).Options,
            new FixedCurrentUser(currentUser));

    private static async Task PurgeAsync(Guid user)
    {
        await using var db = NewDb(user);
        await db.StarStories.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.LegacyDebriefs.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
        await db.LegacyPastedMaterials.IgnoreQueryFilters().Where(x => x.UserId == user).ExecuteDeleteAsync();
    }

    private static async Task<int> RowCountAsync(Guid user)
    {
        await using var db = NewDb(user);
        return await db.StarStories.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.LegacyDebriefs.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
            + await db.LegacyPastedMaterials.IgnoreQueryFilters().CountAsync(x => x.UserId == user);
    }

    private async Task SeedAsync(Guid user)
    {
        await using var db = NewDb(user);
        var s1 = new StarStory(user, "s1001", "Led migration", "S", "T", "A", "Cut cost 30%", "lead", 1);
        var s2 = new StarStory(user, "s1002", "Fixed outage", null, null, null, null, null, 2);
        s2.Update("Fixed outage", "Sit", "Task", "Act", "Res 2x", "ops");
        db.StarStories.AddRange(s1, s2);
        db.LegacyDebriefs.Add(new LegacyDebrief(user, Guid.NewGuid().ToString(), "{\"mood\":\"ok\"}"));
        db.LegacyDebriefs.Add(new LegacyDebrief(user, "orphan-key", "{\"x\":1}"));
        db.LegacyPastedMaterials.Add(new LegacyPastedMaterial(user, "orphan-pasted", "# Prep notes"));
        await db.SaveChangesAsync();
    }

    private static async Task<InterviewsBackupDto> ExportAsync(Guid user)
    {
        await using var db = NewDb(user);
        var r = await new GetInterviewsBackupQueryHandler(db).Handle(new GetInterviewsBackupQuery(user), default);
        r.IsSuccess.Should().BeTrue();
        return r.Value;
    }

    private static async Task<Result<InterviewsBackupRestoreResultDto>> RestoreAsync(Guid user, InterviewsBackupDto b)
    {
        await using var db = NewDb(user);
        return await new RestoreInterviewsBackupCommandHandler(db)
            .Handle(new RestoreInterviewsBackupCommand(user, b), default);
    }

    [Fact]
    public async Task Export_then_restore_into_a_fresh_user_gives_the_same_data()
    {
        if (!_available) return;
        await SeedAsync(_a);
        var original = await ExportAsync(_a);
        original.StarStories.Should().HaveCount(2);
        original.LegacyDebriefs.Should().HaveCount(2);
        original.LegacyPasted.Should().HaveCount(1);

        await PurgeAsync(_a);
        var r = await RestoreAsync(_b, original);
        r.IsSuccess.Should().BeTrue(r.Error.Description);
        r.Value.Should().Be(new InterviewsBackupRestoreResultDto(5, 0));

        (await ExportAsync(_b)).Should().BeEquivalentTo(original, o => o.Excluding(x => x.ExportedAt));
    }

    [Fact]
    public async Task Restoring_twice_is_idempotent_and_brings_back_a_deleted_story()
    {
        if (!_available) return;
        await SeedAsync(_a);
        var backup = await ExportAsync(_a);

        (await RestoreAsync(_a, backup)).Value.Should().Be(new InterviewsBackupRestoreResultDto(0, 0));

        var deletedId = backup.StarStories[0].Id!.Value;
        await using (var db = NewDb(_a))
        {
            (await db.StarStories.FirstAsync(x => x.Id == deletedId)).MarkDeleted();
            await db.SaveChangesAsync();
        }
        (await ExportAsync(_a)).StarStories.Should().NotContain(s => s.Id == deletedId);

        (await RestoreAsync(_a, backup)).Value.Should().Be(new InterviewsBackupRestoreResultDto(0, 1));
        (await RestoreAsync(_a, backup)).Value.Should().Be(new InterviewsBackupRestoreResultDto(0, 0));
        (await RowCountAsync(_a)).Should().Be(5);
        (await ExportAsync(_a)).Should().BeEquivalentTo(backup, o => o.Excluding(x => x.ExportedAt));
    }

    [Fact]
    public async Task Ids_owned_by_another_user_are_refused_and_nothing_is_written()
    {
        if (!_available) return;
        await SeedAsync(_a);
        var backup = await ExportAsync(_a);

        var r = await RestoreAsync(_b, backup);
        r.IsFailure.Should().BeTrue();
        r.Error.Type.Should().Be(ErrorType.Conflict);
        r.Error.Code.Should().Be("Backup.ForeignIds");
        (await RowCountAsync(_b)).Should().Be(0);
        (await ExportAsync(_a)).Should().BeEquivalentTo(backup, o => o.Excluding(x => x.ExportedAt));
    }

    [Fact]
    public async Task Old_format_without_ids_merges_by_natural_key_and_is_idempotent()
    {
        if (!_available) return;
        await SeedAsync(_a);
        var entryGuid = Guid.NewGuid();
        // 旧备份文件映射结果:无 Id、无时间;一条故事与已有 clientId 同键(覆盖内容),其余新建。
        var old = new InterviewsBackupDto(1, DateTimeOffset.UtcNow,
            [
                new StarStoryBackup(null, "s1001", "Led migration v2", "S", "T", "A", "Cut cost 40%", "lead", null, null, null),
                new StarStoryBackup(null, "s9999", "New story", "S", "T", "A", "R 1", null, null, null, null),
            ],
            [new LegacyDebriefBackup(null, entryGuid.ToString().ToUpperInvariant(), "{\"n\":1}", null)],
            [new LegacyPastedBackup(null, "orphan-pasted", "# Prep notes (edited)", null)]);

        var first = await RestoreAsync(_a, old);
        first.IsSuccess.Should().BeTrue(first.Error.Description);
        first.Value.Should().Be(new InterviewsBackupRestoreResultDto(2, 2));
        (await RestoreAsync(_a, old)).Value.Should().Be(new InterviewsBackupRestoreResultDto(0, 0));

        var after = await ExportAsync(_a);
        after.StarStories.Should().HaveCount(3);
        after.StarStories.Single(s => s.ClientId == "s1001").Result.Should().Be("Cut cost 40%");
        after.StarStories.Single(s => s.ClientId == "s9999").SortOrder.Should().Be(3);
        // Guid 归档键归一为规范形(小写),与既有导入口径一致
        after.LegacyDebriefs.Should().Contain(d => d.EntryKey == entryGuid.ToString());
        after.LegacyPasted.Single().Content.Should().Be("# Prep notes (edited)");
    }

    [Fact]
    public void Validator_rejects_empty_titles_and_wrong_version()
    {
        var v = new RestoreInterviewsBackupCommandValidator();
        var ok = new InterviewsBackupDto(1, DateTimeOffset.UtcNow,
            [new StarStoryBackup(null, "s1", "T", null, null, null, null, null, null, null, null)], [], []);
        v.Validate(new RestoreInterviewsBackupCommand(Guid.NewGuid(), ok)).IsValid.Should().BeTrue();
        v.Validate(new RestoreInterviewsBackupCommand(Guid.NewGuid(), ok with
        {
            StarStories = [new StarStoryBackup(null, "s1", "", null, null, null, null, null, null, null, null)],
        })).IsValid.Should().BeFalse();
        v.Validate(new RestoreInterviewsBackupCommand(Guid.NewGuid(), ok with { FormatVersion = 9 }))
            .IsValid.Should().BeFalse();
    }
}
