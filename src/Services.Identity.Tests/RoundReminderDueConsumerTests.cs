using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Email;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Application.Reminders;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S15 提醒邮件副本(真测试库 5434,DB 门控):
/// 偏好开 → 入队一封 round-reminder(幂等键 reminder:{id});偏好关 → 不入队;
/// 重投同一事件只入队一次;开场时刻按用户偏好时区展示(用户时区优先于轮次时区)。
/// 每例独立随机用户,Dispose 清理。
/// </summary>
public sealed class RoundReminderDueConsumerTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private bool _available;
    private readonly List<Guid> _userIds = [];
    private readonly List<Guid> _reminderIds = [];

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        // 不在此迁移:测试库 schema 由 `dotnet ef database update`(CI/本机)与宿主级测试维护;
        // 并行的 Identity 测试类同时迁移会互相抢 DDL。依赖 users.ReminderEmailEnabled(S15 迁移)。
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await using var db = NewDb();
        var keys = _reminderIds.Select(id => "reminder:" + id.ToString("D")).ToList();
        var outbox = await db.EmailOutbox.Where(m => m.IdempotencyKey != null && keys.Contains(m.IdempotencyKey)).ToListAsync();
        db.EmailOutbox.RemoveRange(outbox);
        var users = await db.Users.IgnoreQueryFilters().Where(u => _userIds.Contains(u.Id)).ToListAsync();
        db.Users.RemoveRange(users);
        await db.SaveChangesAsync();
    }

    private static IdentityDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(Cs).Options;
        return new IdentityDbContext(opts);
    }

    private static RoundReminderDueConsumer NewConsumer(IdentityDbContext db) => new(
        db,
        Options.Create(new AppPublicOptions { PublicBaseUrl = "https://app.test.local/" }),
        TimeProvider.System,
        NullLogger<RoundReminderDueConsumer>.Instance);

    private async Task<Guid> SeedUserAsync(bool reminderEmail, string timeZone, string language)
    {
        await using var db = NewDb();
        var u = new AppUser($"s15-{Guid.NewGuid():N}@test.local", "Reminder Tester", "x-hash");
        u.SetPreferences(language, timeZone);
        u.SetReminderEmailEnabled(reminderEmail);
        db.Users.Add(u);
        await db.SaveChangesAsync();
        _userIds.Add(u.Id);
        return u.Id;
    }

    private static RoundReminderDue Event(Guid userId, string tz, DateTimeOffset startsUtc, Guid? reminderId = null)
    {
        var id = reminderId ?? Guid.NewGuid();
        return new RoundReminderDue(id, userId, Guid.NewGuid(), Guid.NewGuid(), "HourBefore",
            startsUtc, tz, "Acme", "Backend Engineer", "Technical", null);
    }

    [Fact] // 偏好开:入队一封 round-reminder,幂等键 reminder:{id}
    public async Task Enabled_EnqueuesOneReminderEmail()
    {
        if (!_available) return;
        var userId = await SeedUserAsync(reminderEmail: true, timeZone: "Asia/Shanghai", language: "zh");
        var e = Event(userId, "Asia/Shanghai", new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero));
        _reminderIds.Add(e.ReminderId);

        await using var db = NewDb();
        var queued = await NewConsumer(db).HandleAsync(e, default);

        queued.Should().BeTrue();
        var row = await db.EmailOutbox.SingleAsync(m => m.IdempotencyKey == "reminder:" + e.ReminderId.ToString("D"));
        row.Template.Should().Be("round-reminder");
        row.Culture.Should().Be("zh");
        row.To.Should().Contain("@test.local");
    }

    [Fact] // 偏好关:不入队
    public async Task Disabled_EnqueuesNothing()
    {
        if (!_available) return;
        var userId = await SeedUserAsync(reminderEmail: false, timeZone: "Asia/Shanghai", language: "en");
        var e = Event(userId, "Asia/Shanghai", new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero));
        _reminderIds.Add(e.ReminderId);

        await using var db = NewDb();
        var queued = await NewConsumer(db).HandleAsync(e, default);

        queued.Should().BeFalse();
        (await db.EmailOutbox.AnyAsync(m => m.IdempotencyKey == "reminder:" + e.ReminderId.ToString("D")))
            .Should().BeFalse();
    }

    [Fact] // 重投同一事件:只入队一次
    public async Task Redelivered_EnqueuesOnlyOnce()
    {
        if (!_available) return;
        var userId = await SeedUserAsync(reminderEmail: true, timeZone: "America/Toronto", language: "en");
        var e = Event(userId, "America/Toronto", new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.Zero));
        _reminderIds.Add(e.ReminderId);

        await using var db1 = NewDb();
        (await NewConsumer(db1).HandleAsync(e, default)).Should().BeTrue();
        await using var db2 = NewDb();
        (await NewConsumer(db2).HandleAsync(e, default)).Should().BeFalse();

        var key = "reminder:" + e.ReminderId.ToString("D");
        (await db2.EmailOutbox.CountAsync(m => m.IdempotencyKey == key)).Should().Be(1);
    }

    [Fact] // 开场时刻按用户偏好时区展示:UTC 02:00 → 上海 10:00(用户时区优先于轮次时区)
    public async Task StartTime_ShownInUserTimeZone()
    {
        if (!_available) return;
        var userId = await SeedUserAsync(reminderEmail: true, timeZone: "Asia/Shanghai", language: "en");
        var e = Event(userId, "America/Toronto", new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero));
        _reminderIds.Add(e.ReminderId);

        await using var db = NewDb();
        await NewConsumer(db).HandleAsync(e, default);

        var row = await db.EmailOutbox.SingleAsync(m => m.IdempotencyKey == "reminder:" + e.ReminderId.ToString("D"));
        var model = JsonSerializer.Deserialize<Dictionary<string, string>>(row.ModelJson)!;
        model["StartsAt"].Should().Be("2026-12-11 10:00 (Asia/Shanghai)");
        model["ReviewUrl"].Should().Be($"https://app.test.local/playbook/{e.EntryId:D}");
    }
}
