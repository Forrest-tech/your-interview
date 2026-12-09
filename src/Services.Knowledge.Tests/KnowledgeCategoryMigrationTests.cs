using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// S19 迁移回填测试:在真实 Postgres 上建一个一次性库,迁移到 S19 之前,灌入大小写变体、
/// 并列、空主题、仅存在于 tech_stack_categories 的空分类,再执行 S19 迁移,断言:
/// 显示名取卡片数最多的写法;并列取最早创建;空主题 → Uncategorized;空分类被并入;
/// 每张卡片都挂上分类且 Topic 副本与分类名一致。库在测试结束时删除。
/// DB 门控同 TechStackLocalDataTests:连不上库时跳过。
/// </summary>
public sealed class KnowledgeCategoryMigrationTests
{
    private const string PreviousMigration = "20261024153355_CaseInsensitiveCategoryNameUniqueIndex";

    private static readonly string BaseCs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    [Fact]
    public async Task S19Migration_Backfills_Casing_Ties_Empty_And_TechStackOnly()
    {
        var csb = new NpgsqlConnectionStringBuilder(BaseCs);
        var dbName = "s19mig_" + Guid.NewGuid().ToString("N");
        var adminCs = new NpgsqlConnectionStringBuilder(BaseCs) { Database = "postgres" }.ConnectionString;

        try
        {
            await using (var admin = new NpgsqlConnection(adminCs))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\"", admin);
                await create.ExecuteNonQueryAsync();
            }
        }
        catch (Exception ex)
        {
            TestDbGate.Check(false, ex);
            return;
        }

        var dbCs = new NpgsqlConnectionStringBuilder(BaseCs) { Database = dbName }.ConnectionString;
        var u1 = Guid.NewGuid();
        try
        {
            var opts = new DbContextOptionsBuilder<KnowledgeDbContext>().UseNpgsql(dbCs).Options;
            await using var db = new KnowledgeDbContext(opts, new TestCurrentUser(u1));
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(PreviousMigration);

            // 灌数据(迁移前结构:knowledge_items 无 CategoryId)
            await Exec(db, $"""
                INSERT INTO knowledge.tech_stack_categories ("Id","UserId","Name","CreatedAt","IsDeleted")
                VALUES (gen_random_uuid(), '{u1}', 'Kafka', now() - interval '5 day', false);
                """);
            await SeedItem(db, u1, "Redis", 1);
            await SeedItem(db, u1, "Redis", 2);
            await SeedItem(db, u1, "redis", 10);
            await SeedItem(db, u1, "REDIS", 11);
            await SeedItem(db, u1, "Go", 3);
            await SeedItem(db, u1, "go", 20);  // 并列 1:1,更早创建者胜 → "go"
            await SeedItem(db, u1, "   ", 4);  // 空白主题 → Uncategorized

            await migrator.MigrateAsync();      // 执行 S19

            var cats = await QueryCats(db, $"""
                SELECT "Name", "NormalizedName", "IsDeleted" FROM knowledge.knowledge_categories
                WHERE "UserId" = '{u1}' ORDER BY "NormalizedName";
                """);
            cats.Select(r => r.Name).Should().BeEquivalentTo(new[] { "go", "Kafka", "Redis", "Uncategorized" });
            cats.All(r => !r.IsDeleted).Should().BeTrue();

            var items = await QueryItems(db, $"""
                SELECT i."Topic", c."Name" AS "CatName", i."CategoryId" AS "CatId"
                FROM knowledge.knowledge_items i
                JOIN knowledge.knowledge_categories c ON c."Id" = i."CategoryId"
                WHERE i."UserId" = '{u1}';
                """);
            items.Should().HaveCount(7);
            items.All(r => r.Topic == r.CatName).Should().BeTrue("Topic 副本必须与分类显示名一致");
            items.Count(r => r.Topic == "Redis").Should().Be(4);
            items.Count(r => r.Topic == "go").Should().Be(2);
            items.Count(r => r.Topic == "Uncategorized").Should().Be(1);

            var defaults = await Rows(db, """
                SELECT column_default FROM information_schema.columns
                WHERE table_schema='knowledge' AND table_name='knowledge_items' AND column_name='CategoryId';
                """);
            defaults.Should().ContainSingle().Which[0].Should().BeNull("回填后应去掉占位默认值");
        }
        finally
        {
            await using var admin = new NpgsqlConnection(adminCs);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task SeedItem(KnowledgeDbContext db, Guid user, string topic, int minutesAgo)
    {
        await Exec(db, $"""
            INSERT INTO knowledge.knowledge_items
                ("Id","UserId","Title","Topic","Question","Source","Difficulty","Importance","Mastery",
                 "ReviewCount","EasinessFactor","RepetitionStreak","CreatedAt","IsDeleted")
            VALUES (gen_random_uuid(), '{user}', 't', '{topic}', 'q', 'Personal', 3, 3, 'New',
                    0, 2.5, 0, now() - interval '{minutesAgo} minute', false);
            """);
    }

    private static async Task Exec(KnowledgeDbContext db, string sql)
        => await db.Database.ExecuteSqlRawAsync(sql);

    private sealed record CatRow(string Name, string NormalizedName, bool IsDeleted);
    private sealed record ItemRow(string Topic, string CatName, Guid CatId);

    private static async Task<List<object?[]>> Rows(KnowledgeDbContext db, string sql)
    {
        // 轻量读取:借 ADO.NET 直读,避免为一次性断言建实体映射
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var rd = await cmd.ExecuteReaderAsync();
        var list = new List<object?[]>();
        while (await rd.ReadAsync())
        {
            var row = new object?[rd.FieldCount];
            for (var i = 0; i < rd.FieldCount; i++) row[i] = rd.IsDBNull(i) ? null : rd.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    private static async Task<List<CatRow>> QueryCats(KnowledgeDbContext db, string sql) =>
        (await Rows(db, sql)).Select(r => new CatRow((string)r[0]!, (string)r[1]!, (bool)r[2]!)).ToList();

    private static async Task<List<ItemRow>> QueryItems(KnowledgeDbContext db, string sql) =>
        (await Rows(db, sql)).Select(r => new ItemRow((string)r[0]!, (string)r[1]!, (Guid)r[2]!)).ToList();
}
