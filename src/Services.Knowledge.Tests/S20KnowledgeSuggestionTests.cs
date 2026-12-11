using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Knowledge.Application;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Knowledge.Tests;

/// <summary>
/// S20 知识点建议(真库):消费者入库与幂等、命中既有卡片、接受(建卡 / 并入来源)、忽略、全部接受。
/// DB 门控同 KnowledgeCategoryHandlerTests:连不上库时跳过(REQUIRE_TEST_DB=1 时失败)。
/// </summary>
public sealed class KnowledgeSuggestionTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly Guid _owner = Guid.NewGuid();
    private KnowledgeDbContext _db = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        _db = NewDb(_owner);
        try
        {
            _available = await _db.Database.CanConnectAsync(); TestDbGate.Check(_available);
            if (_available) await _db.Database.MigrateAsync();
        }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (_available)
        {
            _db.Suggestions.RemoveRange(await _db.Suggestions.IgnoreQueryFilters().Where(x => x.UserId == _owner).ToListAsync());
            _db.Items.RemoveRange(await _db.Items.IgnoreQueryFilters().Where(x => x.UserId == _owner).ToListAsync());
            _db.Categories.RemoveRange(await _db.Categories.IgnoreQueryFilters().Where(x => x.UserId == _owner).ToListAsync());
            await _db.SaveChangesAsync();
        }
        await _db.DisposeAsync();
    }

    private static KnowledgeDbContext NewDb(Guid user)
    {
        // 镜像 Program.cs 的 history 表配置
        var opts = new DbContextOptionsBuilder<KnowledgeDbContext>()
            .UseNpgsql(Cs, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", KnowledgeDbContext.Schema))
            .Options;
        return new KnowledgeDbContext(opts, new TestCurrentUser(user));
    }

    private WeakQuestionsIdentifiedConsumer NewConsumer()
        => new(_db, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<WeakQuestionsIdentifiedConsumer>.Instance);

    private WeakQuestionsIdentified Event(Guid roundId, params (string Text, string? Answer)[] questions)
        => new(_owner, Guid.NewGuid(), roundId, "Acme", 2, "Technical", new DateOnly(2026, 12, 1), null,
            questions.Select(q => new WeakQuestion(q.Text, q.Answer, 30, 50, 70, "Technical")).ToList());

    private async Task<Guid> Card(string topic, string title)
    {
        var r = await new CreateKnowledgeCommandHandler(_db).Handle(new CreateKnowledgeCommand(
            _owner, title, topic, null, "q"), default);
        r.IsSuccess.Should().BeTrue();
        return r.Value;
    }

    [Fact]
    public async Task Consumer_Stores_Pending_Suggestion_And_Is_Idempotent_Per_Round()
    {
        if (!_available) return;
        var round = Guid.NewGuid();
        var consumer = NewConsumer();

        await consumer.HandleAsync(Event(round, ("请解释 GC 代际", "gen0/gen1/gen2")), default);
        await consumer.HandleAsync(Event(round, ("请解释 GC 代际", "gen0/gen1/gen2")), default);

        var rows = await _db.Suggestions.IgnoreQueryFilters().Where(x => x.UserId == _owner).ToListAsync();
        rows.Should().ContainSingle();
        var s = rows[0];
        s.Status.Should().Be(KnowledgeSuggestionStatus.Pending);
        s.SuggestedAnswer.Should().Be("gen0/gen1/gen2");
        s.CategoryName.Should().Be("Uncategorized");
        s.MatchedItemId.Should().BeNull();
        s.Fingerprint.Should().NotContain("请");   // 落库的是定长哈希,不是原文
        s.Fingerprint.Length.Should().Be(64);

        var source = JsonSerializer.Deserialize<KnowledgeSuggestionSourceDto>(s.SourceJson, JsonOpts);
        source!.Company.Should().Be("Acme");
        source.RoundNo.Should().Be(2);
        source.Date.Should().Be("2026-12-01");
        source.RoundId.Should().Be(round);
    }

    [Fact]
    public async Task Consumer_Matches_Existing_Card_By_Title_And_Uses_Its_Category()
    {
        if (!_available) return;
        var cardId = await Card("Backend", "请解释 GC 代际");
        await _db.SaveChangesAsync();

        await NewConsumer().HandleAsync(Event(Guid.NewGuid(), ("请解释GC代际。", null)), default);

        var s = await _db.Suggestions.IgnoreQueryFilters().FirstAsync(x => x.UserId == _owner);
        s.MatchedItemId.Should().Be(cardId);
        s.CategoryName.Should().Be("Backend");
    }

    [Fact]
    public async Task Accept_New_Question_Creates_Card_With_Source_And_Answer()
    {
        if (!_available) return;
        var entry = Guid.NewGuid();
        var evt = new WeakQuestionsIdentified(_owner, entry, Guid.NewGuid(), "Acme", 1, "Technical", null, null,
            [new WeakQuestion("解释 TCP 三次握手", "SYN/SYN-ACK/ACK", 20, 30, 40, "Technical")]);
        await NewConsumer().HandleAsync(evt, default);
        var suggestion = await _db.Suggestions.IgnoreQueryFilters().FirstAsync(x => x.UserId == _owner);

        var r = await new AcceptKnowledgeSuggestionCommandHandler(_db, TimeProvider.System)
            .Handle(new AcceptKnowledgeSuggestionCommand(_owner, suggestion.Id), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.Merged.Should().BeFalse();
        var card = await _db.Items.IgnoreQueryFilters().FirstAsync(x => x.Id == r.Value.ItemId);
        card.Title.Should().Be("解释 TCP 三次握手");
        card.BetterAnswer.Should().Be("SYN/SYN-ACK/ACK");
        card.SourceInterviewEntryId.Should().Be(entry);
        card.SourceCompanyName.Should().Be("Acme");
        card.SourcesJson.Should().Contain("Acme");
        card.Topic.Should().Be("Uncategorized");

        var after = await _db.Suggestions.IgnoreQueryFilters().FirstAsync(x => x.Id == suggestion.Id);
        after.Status.Should().Be(KnowledgeSuggestionStatus.Accepted);
        after.MatchedItemId.Should().Be(card.Id);
        after.DecidedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Accept_Matched_Suggestion_Adds_Source_To_Existing_Card_And_Marks_Needs_Review()
    {
        if (!_available) return;
        var cardId = await Card("Backend", "请解释 GC 代际");
        await _db.SaveChangesAsync();
        await NewConsumer().HandleAsync(Event(Guid.NewGuid(), ("请解释 GC 代际", "gen")), default);
        var suggestion = await _db.Suggestions.IgnoreQueryFilters().FirstAsync(x => x.UserId == _owner);

        var before = await _db.Items.IgnoreQueryFilters().CountAsync(x => x.UserId == _owner);
        var r = await new AcceptKnowledgeSuggestionCommandHandler(_db, TimeProvider.System)
            .Handle(new AcceptKnowledgeSuggestionCommand(_owner, suggestion.Id), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.Merged.Should().BeTrue();
        r.Value.ItemId.Should().Be(cardId);
        (await _db.Items.IgnoreQueryFilters().CountAsync(x => x.UserId == _owner)).Should().Be(before);

        var card = await _db.Items.IgnoreQueryFilters().FirstAsync(x => x.Id == cardId);
        card.Mastery.Should().Be(MasteryLevel.NeedsReview);
        var sources = JsonSerializer.Deserialize<List<JsonElement>>(card.SourcesJson!)!;
        sources.Should().ContainSingle();
        sources[0].GetProperty("companyName").GetString().Should().Be("Acme");
    }

    [Fact]
    public async Task Accept_Twice_Conflicts_And_Dismissed_Cannot_Be_Accepted()
    {
        if (!_available) return;
        await NewConsumer().HandleAsync(Event(Guid.NewGuid(), ("题 A", null)), default);
        var s = await _db.Suggestions.IgnoreQueryFilters().FirstAsync(x => x.UserId == _owner);
        var accept = new AcceptKnowledgeSuggestionCommandHandler(_db, TimeProvider.System);

        (await accept.Handle(new AcceptKnowledgeSuggestionCommand(_owner, s.Id), default)).IsSuccess.Should().BeTrue();
        var again = await accept.Handle(new AcceptKnowledgeSuggestionCommand(_owner, s.Id), default);
        again.IsFailure.Should().BeTrue();
        again.Error.Code.Should().Be("Suggestion.AlreadyDecided");
    }

    [Fact]
    public async Task Dismiss_Hides_From_Pending_And_Blocks_Accept()
    {
        if (!_available) return;
        await NewConsumer().HandleAsync(Event(Guid.NewGuid(), ("题 D", null)), default);
        var s = await _db.Suggestions.IgnoreQueryFilters().FirstAsync(x => x.UserId == _owner);

        var dismiss = await new DismissKnowledgeSuggestionCommandHandler(_db, TimeProvider.System)
            .Handle(new DismissKnowledgeSuggestionCommand(_owner, s.Id), default);
        dismiss.IsSuccess.Should().BeTrue();

        var pending = await new ListKnowledgeSuggestionsQueryHandler(_db)
            .Handle(new ListKnowledgeSuggestionsQuery(_owner, null), default);
        pending.Value.Count.Should().Be(0);

        var accept = await new AcceptKnowledgeSuggestionCommandHandler(_db, TimeProvider.System)
            .Handle(new AcceptKnowledgeSuggestionCommand(_owner, s.Id), default);
        accept.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Accept_All_Takes_Only_Pending_Ones()
    {
        if (!_available) return;
        var round = Guid.NewGuid();
        var consumer = NewConsumer();
        await consumer.HandleAsync(Event(round, ("批量 1", null), ("批量 2", null)), default);
        await consumer.HandleAsync(Event(Guid.NewGuid(), ("批量 3", null)), default);
        var dismissed = await _db.Suggestions.IgnoreQueryFilters().FirstAsync(x => x.UserId == _owner && x.QuestionText == "批量 3");
        await new DismissKnowledgeSuggestionCommandHandler(_db, TimeProvider.System)
            .Handle(new DismissKnowledgeSuggestionCommand(_owner, dismissed.Id), default);

        var r = await new AcceptAllKnowledgeSuggestionsCommandHandler(_db, TimeProvider.System)
            .Handle(new AcceptAllKnowledgeSuggestionsCommand(_owner), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.Should().Be(2);
        (await _db.Suggestions.IgnoreQueryFilters().CountAsync(x => x.UserId == _owner
            && x.Status == KnowledgeSuggestionStatus.Accepted)).Should().Be(2);
        (await _db.Suggestions.IgnoreQueryFilters().CountAsync(x => x.UserId == _owner
            && x.Status == KnowledgeSuggestionStatus.Dismissed)).Should().Be(1);
    }

    [Fact]
    public async Task Accept_With_Another_Users_Category_Is_Not_Found()
    {
        if (!_available) return;
        await NewConsumer().HandleAsync(Event(Guid.NewGuid(), ("越权分类", null)), default);
        var s = await _db.Suggestions.IgnoreQueryFilters().FirstAsync(x => x.UserId == _owner);

        var r = await new AcceptKnowledgeSuggestionCommandHandler(_db, TimeProvider.System)
            .Handle(new AcceptKnowledgeSuggestionCommand(_owner, s.Id, CategoryId: Guid.NewGuid()), default);

        r.IsFailure.Should().BeTrue();
        r.Error.Type.Should().Be(ErrorType.NotFound);
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
}

/// <summary>来源标签口径(与前端 formatSourceTag 一致):只拼非空片段。纯函数,无需库。</summary>
public sealed class SuggestionSourceTagTests
{
    [Fact]
    public void Joins_Non_Empty_Parts_With_Middle_Dot()
    {
        SuggestionSourceTag.Format("Acme", 2, "Technical", "2026-12-01").Should().Be("Acme · Round 2 · Technical · 2026-12-01");
    }

    [Fact]
    public void Skips_Missing_Parts_And_Non_Positive_Round()
    {
        SuggestionSourceTag.Format(null, 0, "  ", "2026-12-01").Should().Be("2026-12-01");
        SuggestionSourceTag.Format("", -1, null, null).Should().Be("");
        SuggestionSourceTag.Format("Acme", 0, null, null).Should().Be("Acme");
    }
}
