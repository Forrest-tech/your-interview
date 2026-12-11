using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.Services.Analytics.Application;
using YourInterview.Services.Analytics.Domain;
using YourInterview.Services.Analytics.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Analytics.Tests;

/// <summary>
/// S08 账号清理(Analytics,真测试库 5434):两个用户各有读模型行;清理其一后该用户全部行为零、
/// 另一用户行不变;重复投递幂等;回报 UserDataPurged。
/// </summary>
public sealed class UserDataPurgeTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private bool _available;

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await using var db = NewDb();
        var ids = new[] { _owner, _other };
        await db.AbilitySnapshots.Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.PipelineSnapshots.Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.MasteryBreakdowns.Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.MasteryItemStates.Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
    }

    private static AnalyticsDbContext NewDb()
        => new(new DbContextOptionsBuilder<AnalyticsDbContext>().UseNpgsql(Cs).Options);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task SeedAsync(Guid user)
    {
        await using var db = NewDb();
        db.AbilitySnapshots.Add(new AbilitySnapshot(user, Today, "Communication", 70, "interview"));
        db.PipelineSnapshots.Add(new PipelineSnapshot(user, Today, 1, 1, 0, 0, 0, 0));
        db.MasteryBreakdowns.Add(new MasteryBreakdown(user, Today, "EF Core", 3, 1, 1, 1));
        db.MasteryItemStates.Add(new MasteryItemState(user, Guid.NewGuid(), "EF Core", "learning"));
        await db.SaveChangesAsync();
    }

    private async Task<int> CountAllAsync(Guid user)
    {
        await using var db = NewDb();
        return await db.AbilitySnapshots.CountAsync(x => x.UserId == user)
             + await db.PipelineSnapshots.CountAsync(x => x.UserId == user)
             + await db.MasteryBreakdowns.CountAsync(x => x.UserId == user)
             + await db.MasteryItemStates.CountAsync(x => x.UserId == user);
    }

    [Fact]
    public async Task Purge_RemovesOnlyTargetUser_IsIdempotent_AndPublishesConfirmation()
    {
        if (!_available) return;
        await SeedAsync(_owner);
        await SeedAsync(_other);
        (await CountAllAsync(_owner)).Should().Be(4);

        var publish = Substitute.For<IPublishEndpoint>();
        await using var db = NewDb();
        var consumer = new AnalyticsUserDataPurgeConsumer(db, publish, NullLogger<AnalyticsUserDataPurgeConsumer>.Instance);

        var first = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        first.Service.Should().Be(PurgeServices.Analytics);
        first.RowsDeleted.Should().Be(4);

        (await CountAllAsync(_owner)).Should().Be(0);
        (await CountAllAsync(_other)).Should().Be(4);

        // 重复投递:已清空,回报 0 行,不抛
        var second = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        second.RowsDeleted.Should().Be(0);
        (await CountAllAsync(_other)).Should().Be(4);

        await publish.Received(2).Publish(Arg.Any<UserDataPurged>(), Arg.Any<CancellationToken>());
    }
}
