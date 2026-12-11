using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.Analysis.Worker.Consumers;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Analysis.Worker.Tests;

/// <summary>
/// S08 账号清理(Worker,无需数据库):InterviewEntriesPurged 到达后,删除这些条目的 scratch 目录,
/// 不触碰其它条目;空列表仍回报;重复投递幂等。使用临时目录作为工作根。
/// </summary>
public sealed class InterviewEntriesPurgedConsumerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "s08-worker-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:WorkDirectory"] = _root })
        .Build();

    private static void Scratch(string root, Guid entry)
    {
        var dir = Path.Combine(root, entry.ToString());
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "segments.json"), "[]");
    }

    [Fact]
    public async Task Purge_DeletesScratchOfListedEntries_OnlyAndIsIdempotent()
    {
        var user = Guid.NewGuid();
        var mine = Guid.NewGuid();
        var mine2 = Guid.NewGuid();
        var someoneElse = Guid.NewGuid();
        Scratch(_root, mine);
        Scratch(_root, mine2);
        Scratch(_root, someoneElse);

        var publish = Substitute.For<IPublishEndpoint>();
        var consumer = new InterviewEntriesPurgedConsumer(Config(), publish,
            NullLogger<InterviewEntriesPurgedConsumer>.Instance);

        var result = await consumer.HandleAsync(new InterviewEntriesPurged(user, [mine, mine2]), default);
        result.Service.Should().Be(PurgeServices.Worker);
        result.FilesDeleted.Should().Be(2);
        Directory.Exists(Path.Combine(_root, mine.ToString())).Should().BeFalse();
        Directory.Exists(Path.Combine(_root, mine2.ToString())).Should().BeFalse();
        Directory.Exists(Path.Combine(_root, someoneElse.ToString())).Should().BeTrue();

        var again = await consumer.HandleAsync(new InterviewEntriesPurged(user, [mine, mine2]), default);
        again.FilesDeleted.Should().Be(0);

        var empty = await consumer.HandleAsync(new InterviewEntriesPurged(user, []), default);
        empty.RowsDeleted.Should().Be(0);
        await publish.Received(3).Publish(Arg.Any<UserDataPurged>(), Arg.Any<CancellationToken>());
    }
}
