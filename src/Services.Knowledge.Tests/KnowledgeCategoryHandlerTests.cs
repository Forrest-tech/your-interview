using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Knowledge.Application;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// S19 分类行为测试(真库):CRUD、大小写不敏感 409、仅改大小写、改名并入、合并、删除回落
/// Uncategorized、Uncategorized 不可删、旧 topic 字段解析到分类、批量导入同名只建一个分类。
/// DB 门控同 TechStackLocalDataTests:连不上库时跳过。
/// </summary>
public sealed class KnowledgeCategoryHandlerTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly Guid Owner = Guid.NewGuid();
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
            var items = await _db.Items.IgnoreQueryFilters().Where(x => x.UserId == Owner).ToListAsync();
            _db.Items.RemoveRange(items);
            var cats = await _db.Categories.IgnoreQueryFilters().Where(c => c.UserId == Owner).ToListAsync();
            _db.Categories.RemoveRange(cats);
            await _db.SaveChangesAsync();
        }
        await _db.DisposeAsync();
    }

    private static KnowledgeDbContext NewDb(Guid user)
    {
        var opts = new DbContextOptionsBuilder<KnowledgeDbContext>().UseNpgsql(Cs).Options;
        return new KnowledgeDbContext(opts, new TestCurrentUser(user));
    }

    private async Task<Guid> Card(string topic, string title)
    {
        var r = await new CreateKnowledgeCommandHandler(_db).Handle(new CreateKnowledgeCommand(
            Owner, title, topic, null, "q"), default);
        r.IsSuccess.Should().BeTrue();
        return r.Value;
    }

    private async Task<Guid> Cat(string name)
    {
        var r = await new CreateKnowledgeCategoryCommandHandler(_db)
            .Handle(new CreateKnowledgeCategoryCommand(Owner, name), default);
        r.IsSuccess.Should().BeTrue(r.Error.Description);
        return r.Value;
    }

    [Fact] // boundary: 大小写不敏感重名 → 409 category.exists
    public async Task Create_DuplicateIgnoringCase_Conflicts()
    {
        if (!_available) return;
        await Cat("React");
        var dup = await new CreateKnowledgeCategoryCommandHandler(_db)
            .Handle(new CreateKnowledgeCategoryCommand(Owner, "react"), default);
        dup.IsFailure.Should().BeTrue();
        dup.Error.Code.Should().Be("category.exists");
        dup.Error.Type.Should().Be(ErrorType.Conflict);
    }

    [Fact] // boundary: 空分类也出现在列表里,计数为 0
    public async Task List_IncludesEmptyCategories_WithCounts()
    {
        if (!_available) return;
        var react = await Cat("React");
        await Cat("Empty");
        await Card("React", "useState");
        await Card("React", "useEffect");

        var list = (await new ListKnowledgeCategoriesQueryHandler(_db)
            .Handle(new ListKnowledgeCategoriesQuery(Owner), default)).Value;
        list.Single(c => c.Id == react).Count.Should().Be(2);
        list.Single(c => c.Name == "Empty").Count.Should().Be(0);
    }

    [Fact] // boundary: 大小写变体改名 —— 允许,卡片 Topic 副本同步为新写法
    public async Task Rename_CaseOnly_Allowed_UpdatesCards()
    {
        if (!_available) return;
        var id = await Cat("react");
        await Card("react", "hooks");

        var r = await new RenameKnowledgeCategoryCommandHandler(_db)
            .Handle(new RenameKnowledgeCategoryCommand(Owner, id, "React"), default);
        r.IsSuccess.Should().BeTrue();
        r.Value.Should().Be(1);

        var cat = await _db.Categories.AsNoTracking().SingleAsync(c => c.Id == id);
        cat.Name.Should().Be("React");
        var topic = await _db.Items.AsNoTracking().Where(i => i.UserId == Owner).Select(i => i.Topic).SingleAsync();
        topic.Should().Be("React");
    }

    [Fact] // boundary: 改名到他人已占用的名字 → 409,提示合并
    public async Task Rename_ToExistingName_Conflicts()
    {
        if (!_available) return;
        var a = await Cat("Redis");
        await Cat("Kafka");
        var r = await new RenameKnowledgeCategoryCommandHandler(_db)
            .Handle(new RenameKnowledgeCategoryCommand(Owner, a, "kafka"), default);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("category.exists");
    }

    [Fact] // 功能:合并 → 源卡片迁入目标,源分类软删,计数正确
    public async Task Merge_MovesCards_SoftDeletesSource()
    {
        if (!_available) return;
        var src = await Cat("Mongo");
        var dst = await Cat("MongoDB");
        await Card("Mongo", "index");
        await Card("Mongo", "aggregate");

        var r = await new MergeKnowledgeCategoriesCommandHandler(_db)
            .Handle(new MergeKnowledgeCategoriesCommand(Owner, src, dst), default);
        r.IsSuccess.Should().BeTrue();
        r.Value.Should().Be(2);

        var deleted = await _db.Categories.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == src);
        deleted.IsDeleted.Should().BeTrue();
        var cards = await _db.Items.AsNoTracking().Where(i => i.UserId == Owner).ToListAsync();
        cards.Should().OnlyContain(c => c.CategoryId == dst && c.Topic == "MongoDB");
    }

    [Fact] // 功能:删分类 → 卡片回落 Uncategorized;Uncategorized 本身不可删
    public async Task Delete_FallsBackToUncategorized_ProtectsUncategorized()
    {
        if (!_available) return;
        var react = await Cat("React");
        await Card("React", "hooks");

        var del = await new DeleteKnowledgeCategoryCommandHandler(_db)
            .Handle(new DeleteKnowledgeCategoryCommand(Owner, react), default);
        del.IsSuccess.Should().BeTrue();
        del.Value.Should().Be(1);
        var card = await _db.Items.AsNoTracking().SingleAsync(i => i.UserId == Owner);
        card.Topic.Should().Be("Uncategorized");

        var uncat = await _db.Categories.AsNoTracking().SingleAsync(c => c.UserId == Owner && c.NormalizedName == "uncategorized");
        var protectedDel = await new DeleteKnowledgeCategoryCommandHandler(_db)
            .Handle(new DeleteKnowledgeCategoryCommand(Owner, uncat.Id), default);
        protectedDel.IsFailure.Should().BeTrue();
        protectedDel.Error.Code.Should().Be("category.protected");
    }

    [Fact] // 兼容:旧客户端只传 topic 字符串 → 解析到已有分类(大小写不敏感),不新建重复分类
    public async Task LegacyTopic_ResolvesToExistingCategory()
    {
        if (!_available) return;
        var react = await Cat("React");
        var card = await Card("react", "legacy");

        var item = await _db.Items.AsNoTracking().SingleAsync(i => i.Id == card);
        item.CategoryId.Should().Be(react);
        item.Topic.Should().Be("React");
        (await _db.Categories.CountAsync(c => c.UserId == Owner && c.NormalizedName == "react")).Should().Be(1);
    }

    [Fact] // 批量导入:同一新主题的多行只建一个分类(ChangeTracker 本地集合去重)
    public async Task Import_SameNewTopic_CreatesOneCategory()
    {
        if (!_available) return;
        var rows = new List<ImportKnowledgeRow>
        {
            new("Swift a", "Swift", "q1"),
            new("Swift b", "swift", "q2"),
            new("Swift c", "SWIFT", "q3"),
        };
        var r = await new ImportKnowledgeCommandHandler(_db)
            .Handle(new ImportKnowledgeCommand(Owner, rows), default);
        r.IsSuccess.Should().BeTrue();
        r.Value.Should().Be(3);

        (await _db.Categories.CountAsync(c => c.UserId == Owner && c.NormalizedName == "swift")).Should().Be(1);
        var cards = await _db.Items.AsNoTracking().Where(i => i.UserId == Owner).ToListAsync();
        cards.Select(c => c.CategoryId).Distinct().Should().HaveCount(1);
    }
}
