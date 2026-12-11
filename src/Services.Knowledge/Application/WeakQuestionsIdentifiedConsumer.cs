using MassTransit;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Knowledge.Domain;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;

namespace YourInterview.Services.Knowledge.Application;

/// <summary>
/// 逐题复盘判为弱的技术题 → 待确认建议(S20)。
/// 只入建议表,不直接建卡:用户在 Tech Stack 确认后才生效。
/// 幂等:(UserId, 题面指纹, 轮次) 已有记录则跳过;若题面与既有卡片一致,记下命中卡片以便接受时并入来源。
/// 消费者无 HTTP 上下文,全局过滤器 fail-closed,故这里显式 IgnoreQueryFilters 并以事件 UserId 限定。
/// </summary>
public sealed class WeakQuestionsIdentifiedConsumer(
    KnowledgeDbContext db,
    TimeProvider clock,
    ILogger<WeakQuestionsIdentifiedConsumer> logger) : IConsumer<WeakQuestionsIdentified>
{
    public Task Consume(ConsumeContext<WeakQuestionsIdentified> context)
        => HandleAsync(context.Message, context.CancellationToken);

    public async Task HandleAsync(WeakQuestionsIdentified e, CancellationToken ct)
    {
        if (e.UserId == Guid.Empty || e.Questions.Count == 0) return;

        // 既有卡片的题面指纹 → 卡片 id / 分类(用于匹配与默认分类)
        var cards = await db.Items.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.UserId == e.UserId && !x.IsDeleted)
            .Select(x => new { x.Id, x.Title, x.Topic })
            .ToListAsync(ct);
        var cardByTitle = new Dictionary<string, (Guid Id, string Topic)>(StringComparer.Ordinal);
        foreach (var c in cards)
        {
            var fp = KnowledgeFingerprint.OfTitle(c.Title);
            if (fp.Length > 0 && !cardByTitle.ContainsKey(fp)) cardByTitle[fp] = (c.Id, c.Topic);
        }

        var seenThisBatch = new HashSet<string>(StringComparer.Ordinal);
        var now = clock.GetUtcNow();
        var added = 0;

        foreach (var q in e.Questions)
        {
            if (string.IsNullOrWhiteSpace(q.Text)) continue;
            var fp = KnowledgeFingerprint.OfTitle(q.Text);
            if (fp.Length == 0 || !seenThisBatch.Add(fp)) continue;

            var key = FingerprintKey(fp);
            var exists = await db.Suggestions.IgnoreQueryFilters().AnyAsync(s =>
                s.UserId == e.UserId && s.Fingerprint == key && s.SourceRoundId == e.RoundId, ct);
            if (exists) continue;

            var matched = cardByTitle.TryGetValue(fp, out var card) ? card : ((Guid Id, string Topic)?)null;
            var categoryName = matched?.Topic ?? KnowledgeCategory.UncategorizedName;

            var source = new KnowledgeSuggestionSourceDto(e.Company, e.RoundNo, e.RoundStage,
                e.Date?.ToString("yyyy-MM-dd"), e.EntryId, e.RoundId, e.ApplicationId);
            var scores = new KnowledgeSuggestionScoresDto(q.Relevance, q.Depth, q.Expression);

            db.Suggestions.Add(new KnowledgeSuggestion(
                e.UserId, key, e.RoundId, q.Text, q.SuggestedAnswer, categoryName,
                SuggestionJson.Serialize(source), SuggestionJson.Serialize(scores),
                matched?.Id, now));
            added++;
        }

        if (added > 0) await db.SaveChangesAsync(ct);
        logger.LogInformation("弱题建议入库:轮次 {RoundId} 新增 {Added} 条(收到 {Total} 条)",
            e.RoundId, added, e.Questions.Count);
    }

    /// <summary>指纹定长落库:题面指纹的 SHA-256(十六进制),避免长题面撑爆唯一索引。</summary>
    internal static string FingerprintKey(string fingerprint)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(fingerprint))).ToLowerInvariant();
}
