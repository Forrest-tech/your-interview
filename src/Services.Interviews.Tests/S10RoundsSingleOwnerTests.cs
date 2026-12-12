using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>S10:轮次单一归属 —— 结果别名解析(纯逻辑)。</summary>
public sealed class S10RoundOutcomeAliasTests
{
    [Theory]
    [InlineData("Failed", InterviewRoundOutcome.Rejected)]   // 旧客户端别名
    [InlineData("failed", InterviewRoundOutcome.Rejected)]
    [InlineData("Rejected", InterviewRoundOutcome.Rejected)]
    [InlineData("Passed", InterviewRoundOutcome.Passed)]
    [InlineData("noshow", InterviewRoundOutcome.NoShow)]
    public void TryParse_AcceptsAliasAndEnumNames(string raw, InterviewRoundOutcome expected)
    {
        RoundOutcomeParser.TryParse(raw, out var outcome).Should().BeTrue();
        outcome.Should().Be(expected);
    }

    [Theory]
    [InlineData("Banana")]
    [InlineData("")]
    public void TryParse_RejectsUnknown(string raw)
        => RoundOutcomeParser.TryParse(raw, out _).Should().BeFalse();
}

/// <summary>
/// S10:对账任务、按投递反查、结果别名的数据库用例。
/// 测试以原始 SQL 造 Jobs 与 Interviews 的脚手架行(同库不同 schema),结束后按测试用户清理。
/// 数据库不可用时整组失败(TEST_DB_CONNECTION,宿主 5434),不静默跳过。
/// </summary>
public sealed class S10ReconcileAndByApplicationTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly DateOnly D1 = new(2027, 2, 28);

    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<Guid> _entries = new();
    private bool _available;

    private static InterviewsDbContext NewDb(Guid user)
    {
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(Cs).Options;
        return new InterviewsDbContext(opts, new FixedUser(user));
    }

    private const string TestDbUnavailable =
        "S10 测试库不可达:请设置 TEST_DB_CONNECTION 指向测试库(宿主 5434,见 docker-compose.test.yml)。" +
        "本组测试不允许静默跳过;禁止使用 5432 真实库。";

    public async Task InitializeAsync()
    {
        await using var db = NewDb(_user);
        try { _available = await db.Database.CanConnectAsync(); }
        catch (Exception ex) { throw new InvalidOperationException(TestDbUnavailable, ex); }
        if (!_available) throw new InvalidOperationException(TestDbUnavailable);
        await TestDbMigrator.MigrateOnceAsync(db);
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await using var db = NewDb(_user);
        foreach (var e in _entries)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM interviews.rounds WHERE \"InterviewEntryId\" = {e}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM interviews.entries WHERE \"Id\" = {e}");
        }
    }

    /// <summary>造一条 Interviews 条目(关联到给定投递)。返回条目 Id。</summary>
    private async Task<Guid> SeedEntryAsync(Guid jobApplicationId, Guid user)
    {
        var entryId = Guid.NewGuid();
        await using var db = NewDb(user);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO interviews.entries (\"Id\",\"CompanyId\",\"CompanyName\",\"JobApplicationId\",\"Role\",\"RoundNo\",\"Status\",\"CreatedAt\",\"IsDeleted\",\"UserId\",\"EnteredActiveAt\") VALUES ({entryId}, {Guid.NewGuid()}, 'S10 Co', {jobApplicationId}, 'Dev', 1, 'Draft', now(), false, {user}, now())");
        _entries.Add(entryId);
        return entryId;
    }

    [Fact]
    public async Task ByApplication_ReturnsEntryWithRounds_ForOwner()
    {
        var appId = Guid.NewGuid();
        var entryId = await SeedEntryAsync(appId, _user);
        await using (var db = NewDb(_user))
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO interviews.rounds (\"Id\",\"InterviewEntryId\",\"Order\",\"Stage\",\"Interviewers\",\"Outcome\") VALUES ({Guid.NewGuid()}, {entryId}, 1, 'Technical', 'Ada', 'Pending')");

        await using var read = NewDb(_user);
        var r = await new GetEntryByApplicationQueryHandler(read).Handle(
            new GetEntryByApplicationQuery(_user, appId), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.EntryId.Should().Be(entryId);
        r.Value.Rounds.Should().ContainSingle();
        r.Value.Rounds[0].Interviewers.Should().Be("Ada");
        r.Value.Rounds[0].Outcome.Should().Be("Pending");
    }

    [Fact]
    public async Task ByApplication_OtherUser_And_Unknown_Return_NotFound()
    {
        var appId = Guid.NewGuid();
        await SeedEntryAsync(appId, _user);

        await using var otherDb = NewDb(_other);
        var forOther = await new GetEntryByApplicationQueryHandler(otherDb).Handle(
            new GetEntryByApplicationQuery(_other, appId), default);
        forOther.IsFailure.Should().BeTrue();

        await using var ownerDb = NewDb(_user);
        var unknown = await new GetEntryByApplicationQueryHandler(ownerDb).Handle(
            new GetEntryByApplicationQuery(_user, Guid.NewGuid()), default);
        unknown.IsFailure.Should().BeTrue();
    }

    private async Task<List<(int Order, string Stage, string? Interviewers, string Outcome, DateOnly? ScheduledDate)>> ReadRoundsAsync(Guid entryId)
    {
        await using var db = NewDb(_user);
        var rows = await db.Database.SqlQuery<RoundRow>(
            $"SELECT \"Order\" AS \"Order\", \"Stage\" AS \"Stage\", \"Interviewers\" AS \"Interviewers\", \"Outcome\" AS \"Outcome\", \"ScheduledDate\" AS \"ScheduledDate\" FROM interviews.rounds WHERE \"InterviewEntryId\" = {entryId} ORDER BY \"Order\"")
            .ToListAsync();
        return rows.Select(r => (r.Order, r.Stage, r.Interviewers, r.Outcome, r.ScheduledDate)).ToList();
    }

    private sealed class RoundRow
    {
        public int Order { get; set; }
        public string Stage { get; set; } = string.Empty;
        public string? Interviewers { get; set; }
        public string Outcome { get; set; } = string.Empty;
        public DateOnly? ScheduledDate { get; set; }
    }

    [Fact]
    public async Task UpdateRound_AcceptsFailedAlias_AsRejected()
    {
        var appId = Guid.NewGuid();
        var entryId = await SeedEntryAsync(appId, _user);
        var roundId = Guid.NewGuid();
        await using (var db = NewDb(_user))
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO interviews.rounds (\"Id\",\"InterviewEntryId\",\"Order\",\"Stage\",\"Outcome\") VALUES ({roundId}, {entryId}, 1, 'Technical', 'Pending')");

        await using var db2 = NewDb(_user);
        var r = await new UpdateRoundCommandHandler(db2).Handle(
            new UpdateRoundCommand(UserId: _user, EntryId: entryId, RoundId: roundId, Stage: "Technical",
                ScheduledDate: null, Interviewers: null, Format: null, Location: null,
                Outcome: "Failed", Notes: null, Feedback: null), default);

        r.IsSuccess.Should().BeTrue(); // 旧别名不再 400
        (await ReadRoundsAsync(entryId)).Single().Outcome.Should().Be("Rejected");
    }
}

/// <summary>
/// S10 / 智能粘贴一键关联:邀请备注(Notes)经 InterviewInviteRecorded 事件落到 Interviews 新建轮次的 Notes。
/// 纯内存库直接调用消费者本体(ApplyAsync),不依赖真实库或 MassTransit 总线。
/// </summary>
public sealed class S10InviteNotesSurviveTests
{
    private static InterviewsDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new InterviewsDbContext(opts, new FixedUser(Guid.Empty));
    }

    private static InterviewInviteRecorded Invite(Guid user, Guid app, string? notes) =>
        new(app, user, Guid.NewGuid(), "Acme", "Backend Engineer", null, 1, "Technical",
            new DateOnly(2027, 3, 1), "Video", "Ada", notes);

    [Fact]
    public async Task Notes_FromSmartAddInvite_LandOnCreatedRound_Trimmed()
    {
        await using var db = NewDb();
        var user = Guid.NewGuid();

        await InterviewInviteRecordedConsumer.ApplyAsync(db, NullLogger<InterviewInviteRecordedConsumer>.Instance,
            Invite(user, Guid.NewGuid(), "  bring laptop, ask about pricing  "), CancellationToken.None);

        var entry = await db.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync();
        entry.Rounds.Should().ContainSingle().Subject.Notes.Should().Be("bring laptop, ask about pricing");
    }

    [Fact]
    public async Task Notes_TwoRoundDraft_LandOnMatchingRound_RoundOneUntouched()
    {
        await using var db = NewDb();
        var user = Guid.NewGuid();
        var app = Guid.NewGuid();

        // 草稿条目第 2 轮的邀请:已有第 1、2 两轮,两轮均无备注
        var seed = new InterviewEntry(Guid.NewGuid(), "Acme", "Backend Engineer", app, userId: user);
        seed.UpdateBasicInfo("Acme", "Backend Engineer", null, null, null, 2, null, null, null, null, null, null);
        seed.AddRound();
        seed.AddRound();
        db.Entries.Add(seed);
        await db.SaveChangesAsync();

        await InterviewInviteRecordedConsumer.ApplyAsync(db, NullLogger<InterviewInviteRecordedConsumer>.Instance,
            Invite(user, app, "round 2 notes") with { RoundNo = 2 }, CancellationToken.None);

        var entry = await db.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync();
        entry.Rounds.Should().HaveCount(2);
        entry.Rounds.Single(r => r.Order == 1).Notes.Should().BeNull();                 // 第 1 轮不被误写
        entry.Rounds.Single(r => r.Order == 2).Notes.Should().Be("round 2 notes");      // 第 2 轮收到本轮备注
    }

    [Fact]
    public async Task Notes_Blank_StayNullOnRound()
    {
        await using var db = NewDb();

        await InterviewInviteRecordedConsumer.ApplyAsync(db, NullLogger<InterviewInviteRecordedConsumer>.Instance,
            Invite(Guid.NewGuid(), Guid.NewGuid(), "   "), CancellationToken.None);

        var entry = await db.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync();
        entry.Rounds.Should().ContainSingle().Subject.Notes.Should().BeNull();
    }

    [Fact]
    public async Task Notes_ReplayFillsEmptyRoundNotes_WithoutOverwritingExisting()
    {
        await using var db = NewDb();
        var user = Guid.NewGuid();
        var app = Guid.NewGuid();
        var log = NullLogger<InterviewInviteRecordedConsumer>.Instance;

        // 首次投递无备注,重放携带备注:空备注被补上
        await InterviewInviteRecordedConsumer.ApplyAsync(db, log, Invite(user, app, null), CancellationToken.None);
        await InterviewInviteRecordedConsumer.ApplyAsync(db, log, Invite(user, app, "later note"), CancellationToken.None);

        var entry = await db.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync();
        entry.Rounds.Should().ContainSingle().Subject.Notes.Should().Be("later note");

        // 再重放一个不同备注:已有备注不被覆盖
        await InterviewInviteRecordedConsumer.ApplyAsync(db, log, Invite(user, app, "should not win"), CancellationToken.None);
        entry = await db.Entries.IgnoreQueryFilters().Include(x => x.Rounds).SingleAsync();
        entry.Rounds.Single().Notes.Should().Be("later note");
    }
}

/// <summary>S10 测试专用的固定当前用户(TestCurrentUser 恒为 Guid.Empty,无法验证按用户收口)。</summary>
file sealed class FixedUser(Guid id) : YourInterview.BuildingBlocks.Security.ICurrentUser
{
    public Guid? UserId => id;
    public string? Email => "s10@local";
    public bool IsAuthenticated => true;
    public string? IpAddress => null;
    public string? UserAgent => null;
    public IReadOnlyList<string> Roles => [];
}
