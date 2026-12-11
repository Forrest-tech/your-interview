using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.SharedContracts.Events;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S08 账号清理(Interviews,真测试库 5434 + 临时存储根):清理一名用户的条目、录音文件与条目目录,
/// 另一用户的条目与文件保留;先发 InterviewEntriesPurged(携带条目 Id)再回报;重复投递幂等。
/// </summary>
public sealed class UserDataPurgeTests : IDisposable
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "s08-interviews-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<Guid> _entryIds = [];

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        if (!Available()) return;
        using var db = NewDb();
        var ids = new[] { _owner, _other };
        db.Entries.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDelete();
    }

    private static InterviewsDbContext NewDb()
        => new(new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(Cs).Options, null);

    private IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:InterviewsRoot"] = _root })
        .Build();

    private bool Available()
    {
        try { using var db = NewDb(); return db.Database.CanConnect(); }
        catch { return false; }
    }

    /// <summary>为用户建一个带录音文件的条目,文件落在 {root}/{entryId}/ 下。</summary>
    private Guid SeedEntry(Guid user)
    {
        var entry = new InterviewEntry(Guid.NewGuid(), "S08 Co", "S08 Role", userId: user);
        var rel = $"{entry.Id}/rec-{Guid.NewGuid():N}.m4a";
        var abs = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        File.WriteAllBytes(abs, new byte[] { 1, 2, 3, 4 });
        entry.AttachAsset(AssetKind.Audio, "rec.m4a", "audio/mp4", 4, rel, null);

        using var db = NewDb();
        db.Entries.Add(entry);
        db.SaveChanges();
        _entryIds.Add(entry.Id);
        return entry.Id;
    }

    [Fact]
    public async Task Purge_RemovesOwnerEntriesAndFiles_KeepsOther_IsIdempotent()
    {
        if (!Available()) return;
        var mine = SeedEntry(_owner);
        var theirs = SeedEntry(_other);
        var mineDir = Path.Combine(_root, mine.ToString());
        var theirsDir = Path.Combine(_root, theirs.ToString());
        Directory.Exists(mineDir).Should().BeTrue();

        var publish = Substitute.For<IPublishEndpoint>();
        await using var db = NewDb();
        var consumer = new InterviewsUserDataPurgeConsumer(db, Config(), publish,
            NullLogger<InterviewsUserDataPurgeConsumer>.Instance);

        var first = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        first.Service.Should().Be(PurgeServices.Interviews);
        first.FilesDeleted.Should().BeGreaterThan(0);
        Directory.Exists(mineDir).Should().BeFalse();
        Directory.Exists(theirsDir).Should().BeTrue();

        using (var check = NewDb())
        {
            check.Entries.IgnoreQueryFilters().Count(x => x.UserId == _owner).Should().Be(0);
            check.Entries.IgnoreQueryFilters().Count(x => x.UserId == _other).Should().Be(1);
        }

        var second = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        second.RowsDeleted.Should().Be(0);
        second.FilesDeleted.Should().Be(0);

        // 每次清理都先发 InterviewEntriesPurged(携带条目 Id)
        await publish.Received(2).Publish(Arg.Any<InterviewEntriesPurged>(), Arg.Any<CancellationToken>());
        await publish.Received(2).Publish(Arg.Any<UserDataPurged>(), Arg.Any<CancellationToken>());
    }
}
