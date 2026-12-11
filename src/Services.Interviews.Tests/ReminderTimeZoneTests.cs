using FluentAssertions;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S15 时区口径(纯逻辑,与运行环境时区无关):墙钟按轮次时区换算为时刻;
/// 无时区或时区无效 → UTC。
/// </summary>
public sealed class ReminderTimeZoneTests
{
    [Fact] // 常规:上海 10:00 = UTC 02:00;两条提醒分别是前一天 02:00Z 与当天 01:00Z
    public void Compute_ShanghaiTenAm_ProducesUtcReminderTimes()
    {
        var r = ReminderSchedule.Compute(new DateOnly(2026, 12, 11), "10:00", "Asia/Shanghai");

        r.Should().HaveCount(2);
        r[0].Kind.Should().Be(RoundReminderKind.DayBefore);
        r[0].RemindAt.Should().Be(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero));
        r[1].Kind.Should().Be(RoundReminderKind.HourBefore);
        r[1].RemindAt.Should().Be(new DateTimeOffset(2026, 12, 11, 1, 0, 0, TimeSpan.Zero));
    }

    [Fact] // 夏令时区:多伦多 12 月为 EST(UTC-5),10:00 = 15:00Z
    public void ComputeStart_TorontoWinter_UsesStandardOffset()
    {
        var start = ReminderSchedule.ComputeStart(new DateOnly(2026, 12, 11), "10:00", "America/Toronto");

        start.Should().Be(new DateTimeOffset(2026, 12, 11, 15, 0, 0, TimeSpan.Zero));
    }

    [Fact] // boundary: 无时区 → UTC(不再取服务器本地时区)
    public void Compute_NullTimeZone_UsesUtc()
    {
        var r = ReminderSchedule.Compute(new DateOnly(2026, 10, 27), "14:30", null);

        r[0].RemindAt.Should().Be(new DateTimeOffset(2026, 10, 26, 14, 30, 0, TimeSpan.Zero));
        r[1].RemindAt.Should().Be(new DateTimeOffset(2026, 10, 27, 13, 30, 0, TimeSpan.Zero));
    }

    [Fact] // boundary: 时区 ID 无效 → UTC,不抛
    public void Compute_InvalidTimeZone_FallsBackToUtc()
    {
        var start = ReminderSchedule.ComputeStart(new DateOnly(2026, 10, 27), "14:30", "Mars/Olympus");

        start.Should().Be(new DateTimeOffset(2026, 10, 27, 14, 30, 0, TimeSpan.Zero));
    }

    [Theory] // boundary: 合法 IANA ID 才算有效
    [InlineData("Asia/Shanghai", true)]
    [InlineData("America/Toronto", true)]
    [InlineData("UTC", true)]
    [InlineData("Mars/Olympus", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidTimeZone_AcceptsOnlyKnownZones(string? id, bool expected)
    {
        ReminderSchedule.IsValidTimeZone(id).Should().Be(expected);
    }

    [Fact] // 无排期日期 → 空集,与时区无关
    public void Compute_NoDate_ReturnsEmptyRegardlessOfZone()
    {
        ReminderSchedule.Compute(null, "10:00", "Asia/Shanghai").Should().BeEmpty();
    }
}
