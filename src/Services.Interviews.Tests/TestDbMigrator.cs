using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using YourInterview.Services.Interviews.Infrastructure.Persistence;

namespace YourInterview.Services.Interviews.Tests;


/// <summary>
/// 测试库迁移的唯一入口。多个测试类并行 InitializeAsync 时若各自裸调 MigrateAsync,
/// 会同时抢同一条 DDL(23505 pg_type / 42P07 / 列已存在 LockedBy)。
/// 这里做两层收敛:
///  1. 进程内:每个连接串只启动一次迁移,其余调用方 await 同一个 Task;
///  2. 跨进程:迁移前拿 Postgres session 级 advisory lock(常量 90241023),
///     与其他测试进程/CI 任务串行化;已迁移时 MigrateAsync 为 no-op。
/// 迁移失败不吞:失败的 Task 留在缓存里,后续调用同样抛出,测试保持为红。
/// </summary>
public static class TestDbMigrator
{
    // 与 ReminderSyncTests / RemindersApiTests 历史上使用的常量一致,保持同一把锁。
    private const long MigrationLockKey = 90241023;

    // GetOrAdd 的工厂在竞争下可能被多次执行,故值用 Lazy<Task>(默认线程安全模式只求值一次)。
    private static readonly ConcurrentDictionary<string, Lazy<Task>> Migrations = new();

    /// <summary>
    /// 只读取 <paramref name="db"/> 的连接串;迁移本身一律用规范配置的 InterviewsDbContext。
    /// 原因:各测试类的 DbContext 选项不一致(有的未设 history 表),若由调用方的上下文迁移,
    /// 可能把整套 DDL 重放到已迁移的库上(42P07 relation already exists)。
    /// </summary>
    public static Task MigrateOnceAsync(DbContext db)
    {
        var connectionString = db.Database.GetConnectionString()
            ?? throw new InvalidOperationException("测试 DbContext 未配置连接串,无法迁移。");
        return Migrations.GetOrAdd(connectionString,
            cs => new Lazy<Task>(() => MigrateUnderLockAsync(cs))).Value;
    }

    private static async Task MigrateUnderLockAsync(string connectionString)
    {
        // 镜像 Program.cs:history 表显式落在 interviews schema。
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(
                "__ef_migrations_history", InterviewsDbContext.Schema))
            .Options;
        await using var migrateDb = new InterviewsDbContext(opts, new TestCurrentUser());

        await using var lockConn = new NpgsqlConnection(connectionString);
        await lockConn.OpenAsync();
        await using (var lk = new NpgsqlCommand("SELECT pg_advisory_lock(@k)", lockConn))
        {
            lk.Parameters.AddWithValue("k", MigrationLockKey);
            await lk.ExecuteNonQueryAsync();
        }
        try { await migrateDb.Database.MigrateAsync(); }
        finally
        {
            await using var un = new NpgsqlCommand("SELECT pg_advisory_unlock(@k)", lockConn);
            un.Parameters.AddWithValue("k", MigrationLockKey);
            await un.ExecuteNonQueryAsync();
        }
    }
}
