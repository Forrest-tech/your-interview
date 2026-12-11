using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Knowledge.Application;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// S19 卡片 categoryId 契约(真库):create/update 可选 categoryId 优先于 topic;
/// 他人或不存在的 categoryId → 400 Validation(不是 404);仅传 topic 的老路径不变。
/// DB 门控同 KnowledgeCategoryHandlerTests:连不上库时跳过(REQUIRE_TEST_DB=1 时失败)。
/// </summary>
public sealed class S19CardCategoryIdTests : IAsyncLifetime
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
            foreach (var user in new[] { Owner, Other })
            {
                var items = await _db.Items.IgnoreQueryFilters().Where(x => x.UserId == user).ToListAsync();
                _db.Items.RemoveRange(items);
                var cats = await _db.Categories.IgnoreQueryFilters().Where(c => c.UserId == user).ToListAsync();
                _db.Categories.RemoveRange(cats);
            }
            await _db.SaveChangesAsync();
        }
        await _db.DisposeAsync();
    }

    private static KnowledgeDbContext NewDb(Guid user)
    {
        var opts = new DbContextOptionsBuilder<KnowledgeDbContext>().UseNpgsql(Cs).Options;
        return new KnowledgeDbContext(opts, new TestCurrentUser(user));
    }

    private async Task<Guid> Cat(string name, Guid? user = null)
    {
        var u = user ?? Owner;
        var cat = new KnowledgeCategory(u, name, 1);
        _db.Categories.Add(cat);
        await _db.SaveChangesAsync();
        return cat.Id;
    }

    private async Task<Guid> CatViaHandler(string name)
    {
        var r = await new CreateKnowledgeCategoryCommandHandler(_db)
            .Handle(new CreateKnowledgeCategoryCommand(Owner, name), default);
        r.IsSuccess.Should().BeTrue(r.Error.Description);
        return r.Value;
    }

    private static CreateKnowledgeCommand Create(string topic, string title, Guid? categoryId = null)
        => new(Owner, title, topic, null, "q", CategoryId: categoryId);

    private static UpdateKnowledgeCommand Upd(Guid id, string topic, Guid? categoryId = null)
        => new(Owner, id, "标题", topic, null, "题干?", 3, 3, null, null, null, null, null, null, null, null,
            CategoryId: categoryId);

    private async Task<KnowledgeItem> Load(Guid id)
        => await _db.Items.AsNoTracking().SingleAsync(i => i.Id == id);

    [Fact] // create:带 categoryId → 归入该分类,Topic 副本同步为分类名
    public async Task Create_WithCategoryId_AssignsThatCategory()
    {
        if (!_available) return;
        var react = await CatViaHandler("React");
        var r = await new CreateKnowledgeCommandHandler(_db).Handle(Create("随便写", "t1", react), default);
        r.IsSuccess.Should().BeTrue(r.Error.Description);

        var item = await Load(r.Value);
        item.CategoryId.Should().Be(react);
        item.Topic.Should().Be("React");
        (await _db.Categories.CountAsync(c => c.UserId == Owner)).Should().Be(1, "不应因 topic 另建分类");
    }

    [Fact] // update:改 categoryId → 卡片迁到新分类,Topic 与 CategoryId 一致
    public async Task Update_ChangingCategoryId_MovesCard()
    {
        if (!_available) return;
        var react = await CatViaHandler("React");
        var vue = await CatViaHandler("Vue");
        var id = (await new CreateKnowledgeCommandHandler(_db).Handle(Create("React", "t2", react), default)).Value;

        var u = await new UpdateKnowledgeCommandHandler(_db).Handle(Upd(id, "React", vue), default);
        u.IsSuccess.Should().BeTrue(u.Error.Description);

        var item = await Load(id);
        item.CategoryId.Should().Be(vue);
        item.Topic.Should().Be("Vue");
    }

    [Fact] // 他人的 categoryId:create 与 update 都 400 Validation,卡片不落库/不被改
    public async Task ForeignCategoryId_IsRefusedWith400()
    {
        if (!_available) return;
        var foreign = await Cat("Foreign", Other);
        var mine = await CatViaHandler("Mine");
        var id = (await new CreateKnowledgeCommandHandler(_db).Handle(Create("Mine", "t3", mine), default)).Value;

        var c = await new CreateKnowledgeCommandHandler(_db).Handle(Create("X", "t4", foreign), default);
        c.IsFailure.Should().BeTrue();
        c.Error.Type.Should().Be(ErrorType.Validation);
        c.Error.Code.Should().Be("Category.Invalid");

        var u = await new UpdateKnowledgeCommandHandler(_db).Handle(Upd(id, "Mine", foreign), default);
        u.IsFailure.Should().BeTrue();
        u.Error.Type.Should().Be(ErrorType.Validation);

        var item = await Load(id);
        item.CategoryId.Should().Be(mine, "被拒绝的 update 不得改动卡片");
        item.Topic.Should().Be("Mine");
    }

    [Fact] // 不存在的 categoryId:同样 400,不是 404(不泄露存在性)
    public async Task UnknownCategoryId_IsRefusedWith400NotNotFound()
    {
        if (!_available) return;
        var c = await new CreateKnowledgeCommandHandler(_db).Handle(Create("X", "t5", Guid.NewGuid()), default);
        c.IsFailure.Should().BeTrue();
        c.Error.Type.Should().Be(ErrorType.Validation);
        c.Error.Code.Should().Be("Category.Invalid");
        (await _db.Items.CountAsync(i => i.UserId == Owner && i.Title == "t5")).Should().Be(0);
    }

    [Fact] // 老路径:只传 topic → 解析到已有分类(大小写不敏感),不新建
    public async Task TopicOnly_ResolvesExistingCategory_Unchanged()
    {
        if (!_available) return;
        var react = await CatViaHandler("React");
        var r = await new CreateKnowledgeCommandHandler(_db).Handle(Create("react", "t6"), default);
        r.IsSuccess.Should().BeTrue(r.Error.Description);

        var item = await Load(r.Value);
        item.CategoryId.Should().Be(react);
        item.Topic.Should().Be("React");
        (await _db.Categories.CountAsync(c => c.UserId == Owner)).Should().Be(1);
    }

    [Fact] // 老路径:只传 topic 且为新名 → 新建分类并归入(行为与改动前一致)
    public async Task TopicOnly_NewName_CreatesCategory_Unchanged()
    {
        if (!_available) return;
        var r = await new CreateKnowledgeCommandHandler(_db).Handle(Create("Kafka", "t7"), default);
        r.IsSuccess.Should().BeTrue(r.Error.Description);

        var item = await Load(r.Value);
        item.Topic.Should().Be("Kafka");
        var cat = await _db.Categories.AsNoTracking().SingleAsync(c => c.UserId == Owner);
        cat.Name.Should().Be("Kafka");
        item.CategoryId.Should().Be(cat.Id);
    }

    [Fact] // 两者都给:categoryId 胜出,topic 被覆盖为分类名,不另建同名分类
    public async Task CategoryIdWinsOverTopic_OnUpdate()
    {
        if (!_available) return;
        var react = await CatViaHandler("React");
        var id = (await new CreateKnowledgeCommandHandler(_db).Handle(Create("React", "t8"), default)).Value;

        var u = await new UpdateKnowledgeCommandHandler(_db).Handle(Upd(id, "Brand New Name", react), default);
        u.IsSuccess.Should().BeTrue(u.Error.Description);

        var item = await Load(id);
        item.CategoryId.Should().Be(react);
        item.Topic.Should().Be("React");
        (await _db.Categories.CountAsync(c => c.UserId == Owner)).Should().Be(1);
    }
}
