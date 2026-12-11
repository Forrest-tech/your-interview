using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.Services.AiGateway.Application;
using YourInterview.Services.AiGateway.Domain;
using YourInterview.Services.AiGateway.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.AiGateway.Tests;

/// <summary>
/// S08 账号清理(AiGateway,真测试库 5434):清理一名用户的 AI 设置、来源设置与调用日志;
/// 另一用户不受影响;重复投递幂等。
/// </summary>
[Collection("AiGatewayPlaintextSeed")]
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
        await db.CallLogs.Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.PrepSourceSettings.Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.AiSettings.Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
    }

    private static AiGatewayDbContext NewDb()
        => new(new DbContextOptionsBuilder<AiGatewayDbContext>().UseNpgsql(Cs).Options);

    private async Task SeedAsync(Guid user)
    {
        await using var db = NewDb();
        db.AiSettings.Add(new AiSetting(user, "openai", "sk-test-s08-not-real", null, "gpt-test"));
        db.PrepSourceSettings.Add(new PrepSourceSetting(user));
        db.CallLogs.Add(AiCallLog.Success(user, "s08", "gpt-test", 1, 1, TimeSpan.FromMilliseconds(5)));
        await db.SaveChangesAsync();
    }

    private async Task<int> CountAsync(Guid user)
    {
        await using var db = NewDb();
        return await db.AiSettings.CountAsync(x => x.UserId == user)
             + await db.PrepSourceSettings.CountAsync(x => x.UserId == user)
             + await db.CallLogs.CountAsync(x => x.UserId == user);
    }

    [Fact]
    public async Task Purge_RemovesOnlyTargetUser_AndIsIdempotent()
    {
        if (!_available) return;
        await SeedAsync(_owner);
        await SeedAsync(_other);
        (await CountAsync(_owner)).Should().Be(3);

        var publish = Substitute.For<IPublishEndpoint>();
        await using var db = NewDb();
        var consumer = new AiGatewayUserDataPurgeConsumer(db, publish, NullLogger<AiGatewayUserDataPurgeConsumer>.Instance);

        var first = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        first.Service.Should().Be(PurgeServices.AiGateway);
        first.RowsDeleted.Should().Be(3);
        (await CountAsync(_owner)).Should().Be(0);
        (await CountAsync(_other)).Should().Be(3);

        var second = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        second.RowsDeleted.Should().Be(0);
    }
}
