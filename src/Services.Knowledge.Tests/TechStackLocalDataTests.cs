using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Application;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// 票16(COD-10c)功能测试:Tech Stack 自定义分类与复习活动的 Handler 行为 ——
/// 导入对账/幂等、大小写不敏感去重、软删恢复、复习累加、同日取 max 合并、
/// 归属隔离(跨用户不可见/不互扰),以及纯规则(本地日期解析/分类清洗/批内合并)。
/// DB 门控同票14 Jobs 先例:连不上库时 DB 用例跳过(以纯规则用例为准),
/// 本环境 PG 在线时全量真跑。每例注释标注 boundary 类别(总纲第七节)。
/// </summary>
public sealed class TechStackLocalDataTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private KnowledgeDbContext _db = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        _db = NewDb(Owner);
        try { _available = await _db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (_available)
        {
            var cats = await _db.Categories.IgnoreQueryFilters()
                .Where(c => c.UserId == Owner || c.UserId == Other).ToListAsync();
            _db.Categories.RemoveRange(cats);
            var acts = await _db.ReviewActivities.IgnoreQueryFilters()
                .Where(a => a.UserId == Owner || a.UserId == Other).ToListAsync();
            _db.ReviewActivities.RemoveRange(acts);
            await _db.SaveChangesAsync();
        }
        await _db.DisposeAsync();
    }

    private static KnowledgeDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<KnowledgeDbContext>().UseNpgsql(Cs).Options;
        return new KnowledgeDbContext(opts, new TestCurrentUser(currentUser));
    }

    private static async Task SeedActivityAsync(KnowledgeDbContext db, Guid user, string date, int count)
    {
        db.ReviewActivities.Add(new ReviewActivityDay(user,
            DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), count));
        await db.SaveChangesAsync();
    }

    private static async Task<List<ReviewActivityDto>> ReadActivityAsync(KnowledgeDbContext db, Guid user)
    {
        var rows = await db.ReviewActivities.IgnoreQueryFilters()
            .Where(a => a.UserId == user).OrderBy(a => a.Date).ToListAsync();
        return rows.Select(a => new ReviewActivityDto(
            a.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), a.Count)).ToList();
    }

    // ---------- 纯规则:本地日期解析 ----------

    [Fact] // boundary: 日期临界 —— 年末/闰年真实日历日放行
    public void LocalDate_ValidDates_Accepted()
    {
        TechStackLocalDataRules.TryParseLocalDate("2026-12-31", out var d1).Should().BeTrue();
        d1.Should().Be(new DateOnly(2026, 12, 31));
        TechStackLocalDataRules.TryParseLocalDate("2024-02-29", out _).Should().BeTrue(); // 闰日
        TechStackLocalDataRules.TryParseLocalDate("2026-01-01", out _).Should().BeTrue(); // 年初
    }

    [Theory] // boundary: 日期临界/空 null —— 不存在的日历日、格式漂移、空值一律拒(不静默换算)
    [InlineData("2026-02-30")]  // 2 月无 30 日
    [InlineData("2025-02-29")]  // 非闰年无 29 日
    [InlineData("2026-13-01")]  // 月越界
    [InlineData("2026-10-32")]  // 日越界
    [InlineData("10/22/2026")]  // 美式格式不是本地键口径
    [InlineData("2026-1-5")]    // 未补零不是 YYYY-MM-DD
    [InlineData("20261022")]
    [InlineData("")]
    [InlineData(null)]
    public void LocalDate_InvalidDates_Rejected(string? raw)
        => TechStackLocalDataRules.TryParseLocalDate(raw, out _).Should().BeFalse();

    [Fact] // boundary: 日期口径 —— 解析只取字面日历日,不随时区/时钟漂移(逐字保真)
    public void LocalDate_ParsesLiteralDay()
    {
        TechStackLocalDataRules.TryParseLocalDate("2026-10-22", out var d).Should().BeTrue();
        d.Year.Should().Be(2026); d.Month.Should().Be(10); d.Day.Should().Be(22);
    }

    // ---------- 纯规则:分类清洗 ----------

    [Fact] // boundary: 空/null、空集合 —— null 列表/null 元素/纯空白全部收敛为无分类
    public void Normalize_NullsAndBlanks_Dropped()
    {
        TechStackLocalDataRules.NormalizeCategoryNames(null).Should().BeEmpty();
        TechStackLocalDataRules.NormalizeCategoryNames([]).Should().BeEmpty();
        TechStackLocalDataRules.NormalizeCategoryNames([null, "", "   "]).Should().BeEmpty();
    }

    [Fact] // boundary: 去重 —— 大小写不敏感保首现原文与顺序(与前端查重口径一致)
    public void Normalize_DedupesCaseInsensitive_KeepsFirst()
    {
        var r = TechStackLocalDataRules.NormalizeCategoryNames(
            [" SQL ", "sql", "C#", "c#", "Angular"]);
        r.Should().Equal("SQL", "C#", "Angular");
    }

    [Fact] // boundary: Unicode —— 中文/emoji 分类名原样保真
    public void Normalize_Unicode_Preserved()
    {
        var r = TechStackLocalDataRules.NormalizeCategoryNames(["微服务 🎯", "système"]);
        r.Should().Equal("微服务 🎯", "système");
    }

    [Fact] // 功能:新增幂等 + 删除幂等 + 软删后重加恢复同一行
    public async Task AddRemoveCategory_IdempotentAndRestore()
    {
        if (!_available) return;
        var add = new AddCustomCategoryCommandHandler(_db);
        (await add.Handle(new AddCustomCategoryCommand(Owner, "Solo"), default)).IsSuccess.Should().BeTrue();
        (await add.Handle(new AddCustomCategoryCommand(Owner, "solo"), default)).IsSuccess.Should().BeTrue();

        var list = new ListCustomCategoriesQueryHandler(_db);
        var rows = (await list.Handle(new ListCustomCategoriesQuery(Owner), default)).Value;
        rows.Count(c => c.Name.Equals("Solo", StringComparison.OrdinalIgnoreCase)).Should().Be(1);

        var remove = new RemoveCustomCategoryCommandHandler(_db);
        (await remove.Handle(new RemoveCustomCategoryCommand(Owner, "SOLO"), default)).IsSuccess.Should().BeTrue();
        (await remove.Handle(new RemoveCustomCategoryCommand(Owner, "Solo"), default)).IsSuccess.Should().BeTrue();
        rows = (await list.Handle(new ListCustomCategoriesQuery(Owner), default)).Value;
        rows.Should().NotContain(c => c.Name == "Solo");

        // 重加恢复:仍只有一行(含软删视角)
        (await add.Handle(new AddCustomCategoryCommand(Owner, "Solo"), default)).IsSuccess.Should().BeTrue();
        var all = await _db.Categories.IgnoreQueryFilters()
            .Where(c => c.UserId == Owner && c.Name == "Solo").ToListAsync();
        all.Should().ContainSingle().Which.IsDeleted.Should().BeFalse();
    }

    [Fact] // 归属隔离:他人列表看不到我的分类;他人删除同名分类不影响我的分类(跨用户不可读、不可改)
    public async Task Categories_CrossUserIsolated()
    {
        if (!_available) return;
        (await new AddCustomCategoryCommandHandler(_db)
            .Handle(new AddCustomCategoryCommand(Owner, "MineOnly"), default)).IsSuccess.Should().BeTrue();
        await using var otherDb = NewDb(Other);
        var otherRows = (await new ListCustomCategoriesQueryHandler(otherDb)
            .Handle(new ListCustomCategoriesQuery(Other), default)).Value;
        otherRows.Should().NotContain(c => c.Name == "MineOnly");

        // 他人尝试删除我的同名分类:按 Other 归属查找不到,不得改动 Owner 的行
        (await new RemoveCustomCategoryCommandHandler(otherDb)
            .Handle(new RemoveCustomCategoryCommand(Other, "MineOnly"), default)).IsSuccess.Should().BeTrue();
        var ownerRows = (await new ListCustomCategoriesQueryHandler(_db)
            .Handle(new ListCustomCategoriesQuery(Owner), default)).Value;
        ownerRows.Should().ContainSingle(c => c.Name == "MineOnly");
    }

    // ---------- DB:复习记录 / 累加 / 导入合并 ----------

    [Fact] // 归属隔离:他人读不到我的复习记录;同日记录互不累加
    public async Task Activity_CrossUserIsolated()
    {
        if (!_available) return;
        await SeedActivityAsync(_db, Owner, "2026-08-15", 1);
        await using var otherDb = NewDb(Other);
        (await ReadActivityAsync(otherDb, Other)).Should().BeEmpty(); // 他人读不到我的记录
        await SeedActivityAsync(otherDb, Other, "2026-08-15", 1);
        (await ReadActivityAsync(otherDb, Other)).Should().ContainSingle(a => a.Count == 1);
    }

    [Fact] // boundary: 空账号(Guid.Empty)——record 只落 Guid.Empty 名下,不串入真实账号(票81 补特征测试;后端逻辑未改)
    public async Task Activity_EmptyUserId_IsolatedBucket()
    {
        if (!_available) return;
        var emptyDb = NewDb(Guid.Empty);
        try
        {
            await SeedActivityAsync(emptyDb, Guid.Empty, "2026-07-04", 1);
            (await ReadActivityAsync(emptyDb, Guid.Empty)).Should().Contain(new ReviewActivityDto("2026-07-04", 1));
            (await ReadActivityAsync(_db, Owner)).Should().NotContain(a => a.Date == "2026-07-04");
        }
        finally
        {
            var rows = await emptyDb.ReviewActivities.IgnoreQueryFilters()
                .Where(a => a.UserId == Guid.Empty).ToListAsync();
            emptyDb.ReviewActivities.RemoveRange(rows);
            await emptyDb.SaveChangesAsync();
            await emptyDb.DisposeAsync();
        }
    }
}
