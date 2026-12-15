using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S14(模块复审 2026-12)日历按月:范围端点、无日期轮次、upcoming 天数夹紧。
/// 直连测试库(TEST_DB_CONNECTION,默认 5434),DB 门控同 Ticket111DeleteTests 先例。
/// 每个测试用随机用户,结束时清理自己的条目。
/// </summary>
public sealed class CalendarRangeTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private bool _available;
    private readonly List<Guid> _users = [];

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow.Date);

    public async Task InitializeAsync()
    {
        await using var db = NewDb(Guid.NewGuid());
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (_available) await TestDbMigrator.MigrateOnceAsync(db);
    }

    public async Task DisposeAsync()
    {
        if (!_available || _users.Count == 0) return;
        await using var db = NewDb(_users[0]);
        var entries = await db.Entries.IgnoreQueryFilters().Where(e => _users.Contains(e.UserId)).ToListAsync();
        db.Entries.RemoveRange(entries);
        await db.SaveChangesAsync();
    }

    private static InterviewsDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(Cs).Options;
        return new InterviewsDbContext(opts, new FixedCurrentUser(currentUser));
    }

    private Guid NewUser() { var u = Guid.NewGuid(); _users.Add(u); return u; }

    /// <summary>建一个条目并加轮次;date 为 null 即无日期。返回轮次 Id。</summary>
    private async Task<Guid> SeedRoundAsync(Guid user, string company, DateOnly? date,
        InterviewRoundOutcome outcome = InterviewRoundOutcome.Pending, bool deleted = false)
    {
        await using var db = NewDb(user);
        var e = new InterviewEntry(Guid.NewGuid(), company, "Dev", jobApplicationId: null, userId: user);
        var round = e.AddRound("Technical");
        if (date is not null || outcome != InterviewRoundOutcome.Pending)
            e.UpdateRound(round.Id, "Technical", date, null, null, null, outcome, null, null);
        if (deleted) e.MarkDeleted();
        db.Entries.Add(e);
        await db.SaveChangesAsync();
        return round.Id;
    }

    private async Task<Result<List<UpcomingRoundDto>>> RangeAsync(Guid user, DateOnly from, DateOnly to) =>
        await new GetRoundsInRangeQueryHandler(NewDb(user)).Handle(new GetRoundsInRangeQuery(user, from, to), default);

    private async Task<Result<List<UpcomingRoundDto>>> UpcomingAsync(Guid user, int days) =>
        await new GetUpcomingRoundsQueryHandler(NewDb(user)).Handle(new GetUpcomingRoundsQuery(user, days), default);

    // ---------------- 展示编号 ----------------

    [Fact] // 编号按日期序,且要看条目的全部轮次(窗口外的轮次也占号)
    public async Task Range_numbers_rounds_by_date_across_the_whole_entry()
    {
        if (!_available) return;
        var me = NewUser();
        Guid later, earlier;
        await using (var db = NewDb(me))
        {
            var e = new InterviewEntry(Guid.NewGuid(), "NumberCo", "Dev", jobApplicationId: null, userId: me);
            var a = e.AddRound("Technical");   // 先建 → 存储序 1,日期却更晚
            var b = e.AddRound("Technical");
            e.UpdateRound(a.Id, "Technical", Today.AddDays(5), null, null, null, InterviewRoundOutcome.Pending, null, null);
            e.UpdateRound(b.Id, "Technical", Today.AddDays(-40), null, null, null, InterviewRoundOutcome.Pending, null, null);
            db.Entries.Add(e);
            await db.SaveChangesAsync();
            (later, earlier) = (a.Id, b.Id);
        }

        var r = await RangeAsync(me, Today, Today.AddDays(10));

        r.Value.Should().ContainSingle(x => x.RoundId == later).Which.DisplayNo.Should().Be(2);
        r.Value.Should().NotContain(x => x.RoundId == earlier);
    }

    // ---------------- 范围端点 ----------------

    [Fact]
    public async Task Range_includes_past_round_with_outcome_and_excludes_other_users_and_out_of_range()
    {
        if (!_available) return;
        var me = NewUser();
        var other = NewUser();
        var lastMonth = Today.AddMonths(-1);
        var pastDate = new DateOnly(lastMonth.Year, lastMonth.Month, 15);
        var pastRoundId = await SeedRoundAsync(me, "CalPastCo", pastDate, InterviewRoundOutcome.Rejected);
        await SeedRoundAsync(other, "CalOtherCo", pastDate, InterviewRoundOutcome.Passed);
        await SeedRoundAsync(me, "CalFarCo", pastDate.AddMonths(-3));

        var result = await RangeAsync(me, new DateOnly(pastDate.Year, pastDate.Month, 1),
            new DateOnly(pastDate.Year, pastDate.Month, 28));

        result.IsSuccess.Should().BeTrue();
        var rows = result.Value;
        rows.Should().HaveCount(1);
        rows[0].RoundId.Should().Be(pastRoundId);
        rows[0].CompanyName.Should().Be("CalPastCo");
        rows[0].Outcome.Should().Be("Rejected");
        rows[0].ScheduledDate.Should().Be(pastDate);
        rows[0].EntryId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Range_excludes_soft_deleted_entries()
    {
        if (!_available) return;
        var me = NewUser();
        var d = Today.AddDays(-5);
        await SeedRoundAsync(me, "CalDeletedCo", d, deleted: true);

        var result = await RangeAsync(me, d, d);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task Range_span_of_62_days_is_accepted()
    {
        if (!_available) return;
        var me = NewUser();
        var result = await RangeAsync(me, Today, Today.AddDays(61));
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Range_span_over_62_days_is_a_validation_error_400()
    {
        if (!_available) return;
        var me = NewUser();
        var result = await RangeAsync(me, Today, Today.AddDays(62));

        result.IsSuccess.Should().BeFalse();
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.Code.Should().Be("Rounds.RangeTooLong");
    }

    [Fact]
    public async Task Range_to_before_from_is_a_validation_error_400()
    {
        if (!_available) return;
        var me = NewUser();
        var result = await RangeAsync(me, Today, Today.AddDays(-1));

        result.IsSuccess.Should().BeFalse();
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.Code.Should().Be("Rounds.RangeReversed");
    }

    // ---------------- 无日期轮次 ----------------

    [Fact]
    public async Task Undated_lists_only_undated_rounds_of_the_current_user()
    {
        if (!_available) return;
        var me = NewUser();
        var other = NewUser();
        var undatedId = await SeedRoundAsync(me, "CalUndatedCo", null);
        await SeedRoundAsync(me, "CalDatedCo", Today.AddDays(3));
        await SeedRoundAsync(other, "CalOtherUndatedCo", null);

        var result = await new GetUndatedRoundsQueryHandler(NewDb(me))
            .Handle(new GetUndatedRoundsQuery(me), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(1);
        result.Value[0].RoundId.Should().Be(undatedId);
        result.Value[0].ScheduledDate.Should().BeNull();
        result.Value[0].CompanyName.Should().Be("CalUndatedCo");
    }

    // ---------------- upcoming 天数夹紧 ----------------

    [Fact]
    public async Task Upcoming_clamps_days_below_1_to_1()
    {
        if (!_available) return;
        var me = NewUser();
        await SeedRoundAsync(me, "CalTodayCo", Today);
        await SeedRoundAsync(me, "CalPlus2Co", Today.AddDays(2));

        var result = await UpcomingAsync(me, 0);

        result.IsSuccess.Should().BeTrue();
        result.Value.Select(r => r.CompanyName).Should().BeEquivalentTo(["CalTodayCo"]);
    }

    [Fact]
    public async Task Upcoming_clamps_days_above_365_to_365()
    {
        if (!_available) return;
        var me = NewUser();
        await SeedRoundAsync(me, "CalIn200Co", Today.AddDays(200));
        await SeedRoundAsync(me, "CalIn400Co", Today.AddDays(400));

        var result = await UpcomingAsync(me, 100_000);

        result.IsSuccess.Should().BeTrue();
        result.Value.Select(r => r.CompanyName).Should().Contain("CalIn200Co")
            .And.NotContain("CalIn400Co");
    }
}
