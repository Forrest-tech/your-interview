using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.Services.Knowledge.Application;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// S08 账号清理(Knowledge,真测试库 5434):清理一名用户的条目、分类、技术栈分类与复习活动,
/// 另一用户不受影响;重复投递幂等。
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
        await db.ReviewActivities.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.CustomCategories.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.Items.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.Categories.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
    }

    private static KnowledgeDbContext NewDb()
        => new(new DbContextOptionsBuilder<KnowledgeDbContext>().UseNpgsql(Cs).Options, null);

    private async Task SeedAsync(Guid user)
    {
        await using var db = NewDb();
        var cat = new KnowledgeCategory(user, "S08-" + Guid.NewGuid().ToString("N")[..6], 0);
        db.Categories.Add(cat);
        await db.SaveChangesAsync();
        var item = new KnowledgeItem("S08 title", "EF Core", "What is tracking?", userId: user);
        item.AssignCategory(cat.Id, cat.Name);
        db.Items.Add(item);
        db.CustomCategories.Add(new TechStackCategory(user, "S08-" + Guid.NewGuid().ToString("N")[..6]));
        db.ReviewActivities.Add(new ReviewActivityDay(user, DateOnly.FromDateTime(DateTime.UtcNow), 2));
        await db.SaveChangesAsync();
    }

    private async Task<int> CountAsync(Guid user)
    {
        await using var db = NewDb();
        return await db.Items.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.Categories.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.CustomCategories.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.ReviewActivities.IgnoreQueryFilters().CountAsync(x => x.UserId == user);
    }

    [Fact]
    public async Task Purge_RemovesOnlyTargetUser_AndIsIdempotent()
    {
        if (!_available) return;
        await SeedAsync(_owner);
        await SeedAsync(_other);
        var before = await CountAsync(_other);
        (await CountAsync(_owner)).Should().BeGreaterThan(0);

        var publish = Substitute.For<IPublishEndpoint>();
        await using var db = NewDb();
        var consumer = new KnowledgeUserDataPurgeConsumer(db, publish, NullLogger<KnowledgeUserDataPurgeConsumer>.Instance);

        var first = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        first.Service.Should().Be(PurgeServices.Knowledge);
        first.RowsDeleted.Should().BeGreaterThan(0);
        (await CountAsync(_owner)).Should().Be(0);
        (await CountAsync(_other)).Should().Be(before);

        var second = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        second.RowsDeleted.Should().Be(0);
    }
}
