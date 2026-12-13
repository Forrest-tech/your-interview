using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>可指定用户的测试当前用户(跨用户隔离用例需要过滤器与命令用户一致)。</summary>
public sealed class FixedCurrentUser(Guid userId) : ICurrentUser
{
    public Guid? UserId => userId;
    public string? Email => "test@local";
    public bool IsAuthenticated => true;
    public string? IpAddress => null;
    public string? UserAgent => null;
    public IReadOnlyList<string> Roles => [];
}

/// <summary>
/// 票15(COD-10b):Playbook 本地数据上后端 —— STAR 故事库 CRUD/导入幂等、
/// 历史复盘/粘贴材料归档导入的归属隔离与对账。走真实 Handler + 真实 DB
/// (无 DB 环境跳过,同 CreateEntryDedupeTests 先例)。
/// 每类用独立随机 UserId,互不干扰;Dispose 物理清理本类数据。
/// </summary>
public sealed class PlaybookLocalDataTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private readonly List<Guid> _entryIds = [];
    private InterviewsDbContext _db = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        _db = NewDb(Owner);
        try { _available = await _db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (_available) await TestDbMigrator.MigrateOnceAsync(_db);
    }

    public async Task DisposeAsync()
    {
        if (_available)
        {
            await using var db = NewDb(Owner);
            var stories = await db.StarStories.IgnoreQueryFilters()
                .Where(s => s.UserId == Owner || s.UserId == Other).ToListAsync();
            db.StarStories.RemoveRange(stories);
            var debriefs = await db.LegacyDebriefs.IgnoreQueryFilters()
                .Where(d => d.UserId == Owner || d.UserId == Other).ToListAsync();
            db.LegacyDebriefs.RemoveRange(debriefs);
            var pasted = await db.LegacyPastedMaterials.IgnoreQueryFilters()
                .Where(p => p.UserId == Owner || p.UserId == Other).ToListAsync();
            db.LegacyPastedMaterials.RemoveRange(pasted);
            var entries = await db.Entries.IgnoreQueryFilters()
                .Where(e => _entryIds.Contains(e.Id)).ToListAsync();
            db.Entries.RemoveRange(entries);
            await db.SaveChangesAsync();
        }
        await _db.DisposeAsync();
    }

    private static InterviewsDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(Cs).Options;
        return new InterviewsDbContext(opts, new FixedCurrentUser(currentUser));
    }

    private async Task<Guid> SeedEntryAsync(Guid userId)
    {
        await using var db = NewDb(userId);
        var e = new InterviewEntry(Guid.NewGuid(), "T15-" + Guid.NewGuid().ToString("N")[..8],
            "Senior .NET Developer", userId: userId);
        db.Entries.Add(e);
        await db.SaveChangesAsync();
        _entryIds.Add(e.Id);
        return e.Id;
    }

    private static StarStoryInput Story(string clientId, string title = "Led migration")
        => new(clientId, title, "S", "T", "A", "R", "migration,dotnet");

    // ---------------- STAR:upsert / list / delete ----------------

    [Fact]
    public async Task Upsert_CreateThenUpdate_KeepsSingleRow()
    {
        if (!_available) return;
        var handler = new UpsertStarStoryCommandHandler(_db);

        var first = await handler.Handle(new UpsertStarStoryCommand(Owner, Story("s1")), default);
        var second = await handler.Handle(
            new UpsertStarStoryCommand(Owner, Story("s1", "Led migration v2")), default);

        first.IsSuccess.Should().BeTrue();
        second.Value.Should().Be(first.Value); // 同一故事同一行

        var list = await new ListStarStoriesQueryHandler(_db)
            .Handle(new ListStarStoriesQuery(Owner), default);
        list.Value.Should().ContainSingle(s => s.ClientId == "s1")
            .Which.Title.Should().Be("Led migration v2");
    }

    [Fact]
    public async Task Delete_ThenUpsertSameClientId_RestoresRow()
    {
        if (!_available) return;
        var upsert = new UpsertStarStoryCommandHandler(_db);
        await upsert.Handle(new UpsertStarStoryCommand(Owner, Story("s-del")), default);

        var del = await new DeleteStarStoryCommandHandler(_db)
            .Handle(new DeleteStarStoryCommand(Owner, "s-del"), default);
        del.IsSuccess.Should().BeTrue();

        var listHandler = new ListStarStoriesQueryHandler(_db);
        (await listHandler.Handle(new ListStarStoriesQuery(Owner), default)).Value
            .Should().NotContain(s => s.ClientId == "s-del");

        // 删除幂等:再删一次仍成功
        (await new DeleteStarStoryCommandHandler(_db)
            .Handle(new DeleteStarStoryCommand(Owner, "s-del"), default)).IsSuccess.Should().BeTrue();

        await upsert.Handle(new UpsertStarStoryCommand(Owner, Story("s-del", "Back again")), default);
        (await listHandler.Handle(new ListStarStoriesQuery(Owner), default)).Value
            .Should().ContainSingle(s => s.ClientId == "s-del" && s.Title == "Back again");
    }

    [Fact]
    public async Task StarStories_CrossUser_Isolated()
    {
        if (!_available) return;
        await new UpsertStarStoryCommandHandler(_db)
            .Handle(new UpsertStarStoryCommand(Owner, Story("s-iso")), default);

        await using var otherDb = NewDb(Other);
        var otherList = await new ListStarStoriesQueryHandler(otherDb)
            .Handle(new ListStarStoriesQuery(Other), default);
        otherList.Value.Should().NotContain(s => s.ClientId == "s-iso");

        // 他人按 clientId 删除主人的故事:命不中,主人数据不动(幂等成功但无效果)
        await new DeleteStarStoryCommandHandler(otherDb)
            .Handle(new DeleteStarStoryCommand(Other, "s-iso"), default);
        (await new ListStarStoriesQueryHandler(_db)
            .Handle(new ListStarStoriesQuery(Owner), default)).Value
            .Should().Contain(s => s.ClientId == "s-iso");
    }

    // ---------------- STAR:导入幂等/对账 ----------------

    // ---------------- 历史复盘:归档导入 ----------------

    // ---------------- 历史粘贴材料:归档导入 ----------------

}
