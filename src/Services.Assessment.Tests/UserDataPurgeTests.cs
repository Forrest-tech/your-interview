using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Infrastructure.Persistence;
using YourInterview.Services.Assessment.Infrastructure.Storage;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// S08 账号清理(Assessment,真测试库 5434;音频存储以替身代替):清理一名用户的练习材料、录音、
/// 分类与设置,并把其录音与人声轨的存库路径交给音频存储删除;另一用户不受影响;重复投递幂等。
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
        await db.Recordings.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.Materials.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.Categories.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.StorageSettings.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
    }

    private static AssessmentDbContext NewDb()
        => new(new DbContextOptionsBuilder<AssessmentDbContext>().UseNpgsql(Cs).Options);

    private async Task<Guid> SeedRecordingAsync(Guid user, string storagePath)
    {
        await using var db = NewDb();
        var material = new PracticeMaterial(user, null, MaterialKind.Folder, "S08 folder");
        db.Materials.Add(material);
        await db.SaveChangesAsync();
        var rec = new PracticeRecording(Guid.NewGuid(), user, material.Id, storagePath, "audio/webm", 4, 1.0);
        db.Recordings.Add(rec);
        db.StorageSettings.Add(new UserStorageSetting(user, "/tmp/s08-user-root"));
        db.Categories.Add(new PracticeCategory(user, "S08-" + Guid.NewGuid().ToString("N")[..6]));
        await db.SaveChangesAsync();
        return rec.Id;
    }

    private async Task<int> CountAsync(Guid user)
    {
        await using var db = NewDb();
        return await db.Recordings.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.Materials.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.Categories.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.StorageSettings.IgnoreQueryFilters().CountAsync(x => x.UserId == user);
    }

    [Fact]
    public async Task Purge_RemovesOwnerRows_HandsPathsToAudioStore_KeepsOther_IsIdempotent()
    {
        if (!_available) return;
        var mineRec = "aabbccdd/2026/12/" + Guid.NewGuid().ToString("N") + ".webm";
        await SeedRecordingAsync(_owner, mineRec);
        await SeedRecordingAsync(_other, "11223344/2026/12/" + Guid.NewGuid().ToString("N") + ".webm");

        var audio = Substitute.For<IAudioStore>();
        audio.PurgeUserFilesAsync(Arg.Any<Guid>(), Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(1));
        var publish = Substitute.For<IPublishEndpoint>();
        await using var db = NewDb();
        var consumer = new AssessmentUserDataPurgeConsumer(db, audio, publish,
            NullLogger<AssessmentUserDataPurgeConsumer>.Instance);

        var before = await CountAsync(_other);
        var first = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        first.Service.Should().Be(PurgeServices.Assessment);
        first.FilesDeleted.Should().Be(1);
        (await CountAsync(_owner)).Should().Be(0);
        (await CountAsync(_other)).Should().Be(before);
        await audio.Received(1).PurgeUserFilesAsync(_owner,
            Arg.Is<IEnumerable<string>>(p => p.Contains(mineRec)), Arg.Any<CancellationToken>());

        var second = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        second.RowsDeleted.Should().Be(0);
        await publish.Received(2).Publish(Arg.Any<UserDataPurged>(), Arg.Any<CancellationToken>());
    }
}
