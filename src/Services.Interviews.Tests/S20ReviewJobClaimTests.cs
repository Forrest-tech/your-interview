using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S20 复盘派发器跨副本安全:同一到期任务只能被一个认领者拿到(FOR UPDATE SKIP LOCKED + 执行租约),
/// 持有者崩溃后陈旧租约可被回收。真库测试,门控同 WeakQuestionJobPipelineTests:
/// REQUIRE_TEST_DB=1 时不可达即失败,否则跳过。测试库只走 TEST_DB_CONNECTION(默认 5434)。
/// </summary>
public sealed class QuestionReviewJobClaimTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);

    private bool _available;

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try
        {
            _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available);
            if (_available) await TestDbMigrator.MigrateOnceAsync(db);
        }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static InterviewsDbContext NewDb()
    {
        // 镜像 Program.cs 的 history 表配置(同 WeakQuestionJobPipelineTests)
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>()
            .UseNpgsql(Cs, npgsql => npgsql.MigrationsHistoryTable(
                "__ef_migrations_history", InterviewsDbContext.Schema))
            .Options;
        return new InterviewsDbContext(opts, new TestCurrentUser());
    }

    private static async Task<List<Guid>> SeedPendingAsync(Guid user, int count)
    {
        await using var db = NewDb();
        var now = DateTimeOffset.UtcNow;
        var jobs = Enumerable.Range(0, count)
            .Select(i => new QuestionReviewJob(user, Guid.NewGuid(), Guid.NewGuid(), now.AddSeconds(-count + i)))
            .ToList();
        db.QuestionReviewJobs.AddRange(jobs);
        await db.SaveChangesAsync();
        return jobs.Select(j => j.Id).ToList();
    }

    private static async Task CleanupAsync(Guid user)
    {
        await using var db = NewDb();
        await db.QuestionReviewJobs.IgnoreQueryFilters().Where(j => j.UserId == user).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Concurrent_Claimers_Never_Receive_The_Same_Job()
    {
        if (!_available) return;
        var user = Guid.NewGuid();
        var seeded = await SeedPendingAsync(user, 12);
        try
        {
            // 四个认领者并发、各自独立连接与上下文,循环认领直到取空
            var received = new ConcurrentBag<Guid>();
            var claimers = Enumerable.Range(0, 4).Select(async n =>
            {
                for (var round = 0; round < 20; round++)
                {
                    await using var db = NewDb();
                    var batch = await QuestionReviewJobs.ClaimDueAsync(db, $"claimer-{n}",
                        DateTimeOffset.UtcNow, Lease, 3, default);
                    if (batch.Count == 0) return;
                    foreach (var job in batch) received.Add(job.Id);
                }
            });
            await Task.WhenAll(claimers);

            var mine = received.Where(seeded.Contains).ToList();
            mine.Should().HaveCount(seeded.Count, "每个种子任务都应被认领一次");
            received.Distinct().Count().Should().Be(received.Count,
                "任何任务都不应被两个认领者同时拿到");
        }
        finally { await CleanupAsync(user); }
    }

    [Fact]
    public async Task Row_Locked_By_Another_Transaction_Is_Skipped_Not_Waited_On()
    {
        if (!_available) return;
        var user = Guid.NewGuid();
        var seeded = await SeedPendingAsync(user, 1);
        var target = seeded[0];
        try
        {
            // 另一个事务持有该行的 FOR UPDATE 锁
            await using var holder = new NpgsqlConnection(Cs);
            await holder.OpenAsync();
            await using var tx = await holder.BeginTransactionAsync();
            await using (var lk = new NpgsqlCommand(
                "SELECT 1 FROM interviews.question_review_jobs WHERE \"Id\" = @id FOR UPDATE", holder, tx))
            {
                lk.Parameters.AddWithValue("id", target);
                await lk.ExecuteScalarAsync();
            }

            // 认领必须立即返回且跳过该行(若是普通 FOR UPDATE 会阻塞到超时)
            await using var db = NewDb();
            var claiming = QuestionReviewJobs.ClaimDueAsync(db, "skipper", DateTimeOffset.UtcNow, Lease, 1000, default);
            var finished = await Task.WhenAny(claiming, Task.Delay(TimeSpan.FromSeconds(10)));
            finished.Should().BeSameAs(claiming, "SKIP LOCKED 不应等待被锁的行");
            (await claiming).Select(j => j.Id).Should().NotContain(target);

            await tx.RollbackAsync();

            // 锁释放后同一行可以被认领
            await using var db2 = NewDb();
            (await QuestionReviewJobs.ClaimDueAsync(db2, "after-release", DateTimeOffset.UtcNow, Lease, 1000, default))
                .Select(j => j.Id).Should().Contain(target);
        }
        finally { await CleanupAsync(user); }
    }

    [Fact]
    public async Task Live_Lease_Blocks_Reclaim_And_Stale_Lease_Is_Reclaimed()
    {
        if (!_available) return;
        var user = Guid.NewGuid();
        var seeded = await SeedPendingAsync(user, 1);
        var target = seeded[0];
        try
        {
            await using (var a = NewDb())
            {
                var first = await QuestionReviewJobs.ClaimDueAsync(a, "owner-A", DateTimeOffset.UtcNow, Lease, 1000, default);
                first.Select(j => j.Id).Should().Contain(target);
                first.Single(j => j.Id == target).LockedBy.Should().Be("owner-A");
            }

            // 租约有效期内,其它认领者拿不到
            await using (var b = NewDb())
            {
                (await QuestionReviewJobs.ClaimDueAsync(b, "owner-B", DateTimeOffset.UtcNow, Lease, 1000, default))
                    .Select(j => j.Id).Should().NotContain(target);
            }

            // 模拟 owner-A 崩溃:租约已过期 → 可被回收
            await using (var setup = NewDb())
            {
                await setup.QuestionReviewJobs.Where(j => j.Id == target)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.LockedUntil, DateTimeOffset.UtcNow.AddMinutes(-1)));
            }
            await using (var c = NewDb())
            {
                var reclaimed = await QuestionReviewJobs.ClaimDueAsync(c, "owner-C", DateTimeOffset.UtcNow, Lease, 1000, default);
                reclaimed.Single(j => j.Id == target).LockedBy.Should().Be("owner-C");
            }

            // 终态迁移清空租约
            await using (var done = NewDb())
            {
                var job = await done.QuestionReviewJobs.SingleAsync(j => j.Id == target);
                job.MarkSucceeded(DateTimeOffset.UtcNow);
                await done.SaveChangesAsync();
            }
            await using (var check = NewDb())
            {
                var row = await check.QuestionReviewJobs.AsNoTracking().SingleAsync(j => j.Id == target);
                row.LockedBy.Should().BeNull();
                row.LockedUntil.Should().BeNull();
                row.Status.Should().Be(QuestionReviewJobStatus.Succeeded);
            }
        }
        finally { await CleanupAsync(user); }
    }

    [Fact]
    public async Task Renewal_Keeps_Lease_Past_Original_Expiry()
    {
        if (!_available) return;
        var user = Guid.NewGuid();
        var target = (await SeedPendingAsync(user, 1))[0];
        try
        {
            var t0 = DateTimeOffset.UtcNow;
            await using (var a = NewDb())
            {
                (await QuestionReviewJobs.ClaimDueAsync(a, "owner-A", t0, Lease, 1000, default))
                    .Select(j => j.Id).Should().Contain(target);
            }

            // 9 分钟后续租:新租约延长到 t0+19min,越过原始到期时刻 t0+10min
            await using (var r = NewDb())
            {
                (await QuestionReviewJobs.RenewLeaseAsync(r, target, "owner-A", t0.AddMinutes(9), Lease, default))
                    .Should().BeTrue();
            }

            // 原始租约已过期(t0+11min)后,其它认领者仍拿不到该任务
            await using (var b = NewDb())
            {
                (await QuestionReviewJobs.ClaimDueAsync(b, "owner-B", t0.AddMinutes(11), Lease, 1000, default))
                    .Select(j => j.Id).Should().NotContain(target);
            }

            await using (var check = NewDb())
            {
                var row = await check.QuestionReviewJobs.AsNoTracking().SingleAsync(j => j.Id == target);
                row.LockedBy.Should().Be("owner-A");
                row.LockedUntil.Should().BeCloseTo(t0.AddMinutes(19), TimeSpan.FromSeconds(1));
            }
        }
        finally { await CleanupAsync(user); }
    }

    [Fact]
    public async Task Renewal_By_Non_Holder_Or_After_Lapse_Is_Refused()
    {
        if (!_available) return;
        var user = Guid.NewGuid();
        var target = (await SeedPendingAsync(user, 1))[0];
        try
        {
            var t0 = DateTimeOffset.UtcNow;
            await using (var a = NewDb())
            {
                (await QuestionReviewJobs.ClaimDueAsync(a, "owner-A", t0, Lease, 1000, default))
                    .Select(j => j.Id).Should().Contain(target);
            }

            // 非持有者续租:拒绝
            await using (var b = NewDb())
            {
                (await QuestionReviewJobs.RenewLeaseAsync(b, target, "owner-B", t0.AddMinutes(1), Lease, default))
                    .Should().BeFalse("只有当前 LockedBy 才能续租");
            }

            // 持有者本人但租约已过期(尚未被回收):不算仍持有,拒绝续租
            await using (var c = NewDb())
            {
                (await QuestionReviewJobs.RenewLeaseAsync(c, target, "owner-A", t0.AddMinutes(11), Lease, default))
                    .Should().BeFalse("已过期的租约不能再续");
            }

            await using (var check = NewDb())
            {
                var row = await check.QuestionReviewJobs.AsNoTracking().SingleAsync(j => j.Id == target);
                row.LockedBy.Should().Be("owner-A");
                row.LockedUntil.Should().BeCloseTo(t0.Add(Lease), TimeSpan.FromSeconds(1),
                    "被拒的续租不得改动租约");
            }
        }
        finally { await CleanupAsync(user); }
    }
}
