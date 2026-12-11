using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S11:自动 Playbook 条目。每个申请至多一条条目;RoundNo=0 只建条目不建轮次;RoundNo≥1 按序号幂等补轮次。
/// 走测试库(TEST_DB_CONNECTION,宿主 5434):BuildingBlocks 的新子实体修复器用原生 SQL 查行是否存在,
/// EF InMemory 不支持该查询,会把新轮次误判为已存在而 UPDATE 失败,故这里不用 InMemory。
/// 测试库不可达时整组失败,不静默跳过;每个用例用独立 UserId 并在结束时清理。
/// </summary>
public sealed class S11InviteConsumerTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly Guid _user = Guid.NewGuid();

    private InterviewsDbContext NewDb() => S11Db.Create(Cs, _user);

    public async Task InitializeAsync() => await S11Db.RequireAsync(Cs);

    public async Task DisposeAsync() => await S11Db.CleanupUserAsync(Cs, _user);

    private static InterviewInviteRecorded Invite(Guid user, Guid app, int roundNo, string? stage = null) =>
        new(app, user, Guid.NewGuid(), "Acme", "Backend Engineer", "JD summary", roundNo, stage,
            roundNo == 0 ? null : new DateOnly(2027, 3, 1), "Video", "Ada", null);

    private static Task Apply(InterviewsDbContext db, InterviewInviteRecorded e) =>
        InterviewInviteRecordedConsumer.ApplyAsync(db, NullLogger<InterviewInviteRecordedConsumer>.Instance, e,
            CancellationToken.None);

    [Fact]
    public async Task RoundZero_CreatesOneEntry_WithNoRound()
    {
        var app = Guid.NewGuid();
        await using (var d1 = NewDb()) await Apply(d1, Invite(_user, app, 0));

        await using var check = NewDb();
        var entry = await check.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync(x => x.JobApplicationId == app);
        entry.UserId.Should().Be(_user);
        entry.CompanyName.Should().Be("Acme");
        entry.JdSummary.Should().Be("JD summary");
        entry.Rounds.Should().BeEmpty();
    }

    [Fact]
    public async Task RoundZero_ReplayedTwice_StaysOneEntry()
    {
        var app = Guid.NewGuid();
        await using (var d1 = NewDb()) await Apply(d1, Invite(_user, app, 0));
        await using (var d2 = NewDb()) await Apply(d2, Invite(_user, app, 0));

        await using var check = NewDb();
        (await check.Entries.IgnoreQueryFilters().CountAsync(x => x.JobApplicationId == app)).Should().Be(1);
    }

    [Fact]
    public async Task LaterRoundInvite_AddsRoundToExistingEntry_NoSecondEntry()
    {
        var app = Guid.NewGuid();
        await using (var d1 = NewDb()) await Apply(d1, Invite(_user, app, 0));              // 直接切到面试中
        await using (var d2 = NewDb()) await Apply(d2, Invite(_user, app, 1, "Technical")); // 登记第 1 轮
        await using (var d3 = NewDb()) await Apply(d3, Invite(_user, app, 2, "Final"));     // 第 2 轮

        await using var check = NewDb();
        var entries = await check.Entries.IgnoreQueryFilters().Include(x => x.Rounds)
            .Where(x => x.JobApplicationId == app).ToListAsync();
        entries.Should().ContainSingle();
        entries[0].Rounds.Select(r => r.Order).OrderBy(o => o).Should().Equal(1, 2);
        entries[0].Rounds.Single(r => r.Order == 2).Stage.Should().Be("Final");
    }

    [Fact]
    public async Task PlainMoveThenFirstRound_LandsOnRoundOne()
    {
        // Jobs 持久计数下,直接切到面试中之后的第一轮邀请为 RoundNo=1
        var app = Guid.NewGuid();
        await using (var d1 = NewDb()) await Apply(d1, Invite(_user, app, 0));
        await using (var d2 = NewDb()) await Apply(d2, Invite(_user, app, 1, "Technical"));
        await using (var d3 = NewDb()) await Apply(d3, Invite(_user, app, 1, "Technical")); // 重放

        await using var check = NewDb();
        var entry = await check.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync(x => x.JobApplicationId == app);
        entry.Rounds.Should().ContainSingle().Which.Order.Should().Be(1);
    }

    [Fact]
    public async Task RoundInviteReplay_DoesNotDuplicateRound()
    {
        var app = Guid.NewGuid();
        await using (var d1 = NewDb()) await Apply(d1, Invite(_user, app, 2));
        await using (var d2 = NewDb()) await Apply(d2, Invite(_user, app, 2));

        await using var check = NewDb();
        var entry = await check.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync(x => x.JobApplicationId == app);
        entry.Rounds.Should().ContainSingle().Which.Order.Should().Be(2);
    }

    [Fact]
    public async Task RoundZeroAfterRound_DoesNotAddRound()
    {
        var app = Guid.NewGuid();
        await using (var d1 = NewDb()) await Apply(d1, Invite(_user, app, 1));
        await using (var d2 = NewDb()) await Apply(d2, Invite(_user, app, 0));

        await using var check = NewDb();
        var entry = await check.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync(x => x.JobApplicationId == app);
        entry.Rounds.Should().ContainSingle();
    }

    [Fact]
    public async Task TwoApplications_ProduceTwoEntries()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await using (var d1 = NewDb()) await Apply(d1, Invite(_user, a, 0));
        await using (var d2 = NewDb()) await Apply(d2, Invite(_user, b, 0));

        await using var check = NewDb();
        (await check.Entries.IgnoreQueryFilters().CountAsync(x => x.UserId == _user)).Should().Be(2);
    }

    [Fact]
    public async Task SameApplicationOtherUser_IsNotMerged()
    {
        // 归属按事件 UserId 收口:同一投递 Id 不会被另一用户的事件吸附到自己的条目上
        var app = Guid.NewGuid();
        var other = Guid.NewGuid();
        try
        {
            await using (var d1 = NewDb()) await Apply(d1, Invite(_user, app, 0));
            await using (var d2 = S11Db.Create(Cs, other)) await Apply(d2, Invite(other, app, 0));

            await using var check = NewDb();
            (await check.Entries.IgnoreQueryFilters().CountAsync(x => x.JobApplicationId == app)).Should().Be(2);
        }
        finally
        {
            await S11Db.CleanupUserAsync(Cs, other);
        }
    }
}

/// <summary>S11:按投递批量反查条目 id(Tracker chip)。测试库,用例结束清理。</summary>
public sealed class S11EntryIdsByApplicationsTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly Guid _user = Guid.NewGuid();

    public async Task InitializeAsync() => await S11Db.RequireAsync(Cs);

    public async Task DisposeAsync() => await S11Db.CleanupUserAsync(Cs, _user);

    private static async Task<InterviewEntry> AddEntryAsync(string cs, Guid user, Guid? app)
    {
        await using var db = S11Db.Create(cs, user);
        var e = new InterviewEntry(Guid.NewGuid(), "Acme", "Dev", app, userId: user);
        db.Entries.Add(e);
        await db.SaveChangesAsync();
        return e;
    }

    [Fact]
    public async Task ReturnsOnlyApplicationsWithEntries_ForCurrentUser()
    {
        var withEntry = Guid.NewGuid();
        var withoutEntry = Guid.NewGuid();
        var otherUsersApp = Guid.NewGuid();
        var other = Guid.NewGuid();
        try
        {
            var entry = await AddEntryAsync(Cs, _user, withEntry);
            await AddEntryAsync(Cs, other, otherUsersApp);

            await using var db = S11Db.Create(Cs, _user);
            var r = await new GetEntryIdsByApplicationsQueryHandler(db).Handle(
                new GetEntryIdsByApplicationsQuery(_user, [withEntry, withoutEntry, otherUsersApp]), CancellationToken.None);

            r.IsSuccess.Should().BeTrue();
            r.Value.Should().ContainSingle().Which.Should().Be(new ApplicationEntryLinkDto(withEntry, entry.Id));
        }
        finally
        {
            await S11Db.CleanupUserAsync(Cs, other);
        }
    }

    [Fact]
    public async Task EmptyIds_ReturnsEmpty()
    {
        await using var db = S11Db.Create(Cs, _user);

        var r = await new GetEntryIdsByApplicationsQueryHandler(db).Handle(
            new GetEntryIdsByApplicationsQuery(_user, []), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        r.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task MoreThan200Ids_IsRejected()
    {
        await using var db = S11Db.Create(Cs, _user);
        var ids = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToList();

        var r = await new GetEntryIdsByApplicationsQueryHandler(db).Handle(
            new GetEntryIdsByApplicationsQuery(_user, ids), CancellationToken.None);

        r.IsFailure.Should().BeTrue();
        r.Error.Type.Should().Be(ErrorType.Validation);
    }

    [Fact]
    public async Task Exactly200Ids_IsAccepted()
    {
        await using var db = S11Db.Create(Cs, _user);
        var ids = Enumerable.Range(0, 200).Select(_ => Guid.NewGuid()).ToList();

        var r = await new GetEntryIdsByApplicationsQueryHandler(db).Handle(
            new GetEntryIdsByApplicationsQuery(_user, ids), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
    }
}

/// <summary>S11 测试库工具:建上下文、可达性闸门、按用户清理(轮次先删,与 S10 口径一致)。</summary>
internal static class S11Db
{
    private const string Unavailable =
        "S11 测试库不可达:请设置 TEST_DB_CONNECTION 指向测试库(宿主 5434,见 docker-compose.test.yml)。" +
        "本组测试不允许静默跳过;禁止使用 5432 真实库。";

    public static InterviewsDbContext Create(string cs, Guid user)
    {
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(cs).Options;
        return new InterviewsDbContext(opts, new S11FixedUser(user));
    }

    public static async Task RequireAsync(string cs)
    {
        await using var db = Create(cs, Guid.Empty);
        bool ok;
        try { ok = await db.Database.CanConnectAsync(); }
        catch (Exception ex) { throw new InvalidOperationException(Unavailable, ex); }
        if (!ok) throw new InvalidOperationException(Unavailable);
        await TestDbMigrator.MigrateOnceAsync(db);
    }

    public static async Task CleanupUserAsync(string cs, Guid user)
    {
        await using var db = Create(cs, user);
        var ids = await db.Entries.IgnoreQueryFilters().Where(x => x.UserId == user).Select(x => x.Id).ToListAsync();
        foreach (var id in ids)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM interviews.rounds WHERE \"InterviewEntryId\" = {id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM interviews.entries WHERE \"Id\" = {id}");
        }
    }
}

/// <summary>S11 测试专用的固定当前用户。</summary>
file sealed class S11FixedUser(Guid id) : ICurrentUser
{
    public Guid? UserId => id;
    public string? Email => "s11@local";
    public bool IsAuthenticated => true;
    public string? IpAddress => null;
    public string? UserAgent => null;
    public IReadOnlyList<string> Roles => [];
}
