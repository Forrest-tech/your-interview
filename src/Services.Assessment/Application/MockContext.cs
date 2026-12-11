using System.Text.Json;
using System.Text.Json.Serialization;
using YourInterview.Services.Assessment.Domain;

namespace YourInterview.Services.Assessment.Application;

// ============================================================================
//  S24:模拟出题的"用户自己的上下文"(按模式取数,按预算裁剪)。
//  取数:MockContextGatherer(服务间只读客户端,转发用户 JWT);
//  裁剪与渲染:MockPromptBuilder(纯函数,单测全覆盖);
//  落库:MockSession.ContextSnapshotJson(实际使用的上下文,可查看)。
// ============================================================================

/// <summary>一条外链的抓取结果(来自 Jobs interview-context)。</summary>
public sealed record MockContextLink(string Url, string? Title, string? Text, string Status);

/// <summary>一个上下文来源的状态:used(有内容) / empty(取到但为空) / unavailable(下游不可用)。</summary>
public sealed record MockContextSource(string Name, string Status);

public sealed class MockContext
{
    /// <summary>上下文区字符预算(超出则按裁剪顺序截断)。</summary>
    public int Budget { get; init; } = MockPromptBuilder.DefaultBudget;

    public string? CompanyName { get; set; }
    public string? CompanyProfile { get; set; }
    public string? Role { get; set; }
    public string? JdText { get; set; }
    public string? JdSourceUrl { get; set; }
    public string? ResumeText { get; set; }
    public List<MockContextLink> Links { get; set; } = [];
    /// <summary>历史面试题(已格式化的单行文本)。</summary>
    public List<string> PastQuestions { get; set; } = [];
    /// <summary>最弱的雷达维度(已格式化,如 "technicalDepth (42)")。</summary>
    public List<string> WeakDimensions { get; set; } = [];
    /// <summary>待复习的知识卡标题。</summary>
    public List<string> DueKnowledge { get; set; } = [];
    public List<MockContextSource> Sources { get; set; } = [];

    public bool IsEmpty => string.IsNullOrWhiteSpace(CompanyName) && string.IsNullOrWhiteSpace(CompanyProfile)
        && string.IsNullOrWhiteSpace(Role) && string.IsNullOrWhiteSpace(JdText)
        && string.IsNullOrWhiteSpace(ResumeText) && Links.Count == 0 && PastQuestions.Count == 0
        && WeakDimensions.Count == 0 && DueKnowledge.Count == 0;

    public MockContext Clone() => new()
    {
        Budget = Budget,
        CompanyName = CompanyName,
        CompanyProfile = CompanyProfile,
        Role = Role,
        JdText = JdText,
        JdSourceUrl = JdSourceUrl,
        ResumeText = ResumeText,
        Links = [.. Links],
        PastQuestions = [.. PastQuestions],
        WeakDimensions = [.. WeakDimensions],
        DueKnowledge = [.. DueKnowledge],
        Sources = [.. Sources],
    };
}

public interface IMockContextGatherer
{
    Task<MockContext> GatherAsync(MockSession session, CancellationToken ct);
}

/// <summary>不取任何外部上下文(单测与显式关闭上下文时使用)。</summary>
public sealed class NoMockContextGatherer : IMockContextGatherer
{
    public Task<MockContext> GatherAsync(MockSession session, CancellationToken ct)
        => Task.FromResult(new MockContext());
}

/// <summary>
/// 按模式取上下文(S24 表):
/// CompanyStyle = JD + 简历 + 该公司历史面试题;
/// WeaknessFocus = 最弱两个雷达维度 + 到期知识卡;
/// TopicDrill = 仅主题(无额外取数);
/// FullLoop = 简历 + JD + 公司简介 + JD/来源页/官网外链抓取正文。
/// 下游失败 → 对应来源标记 unavailable,出题照常进行。
/// </summary>
public sealed class MockContextGatherer(
    YourInterview.BuildingBlocks.ServiceClients.JobsClient jobs,
    YourInterview.BuildingBlocks.ServiceClients.InterviewsClient interviews,
    YourInterview.BuildingBlocks.ServiceClients.AnalyticsClient analytics,
    YourInterview.BuildingBlocks.ServiceClients.KnowledgeClient knowledge,
    Microsoft.Extensions.Configuration.IConfiguration config) : IMockContextGatherer
{
    public async Task<MockContext> GatherAsync(MockSession s, CancellationToken ct)
    {
        var ctx = new MockContext
        {
            Budget = config.GetValue("Mock:ContextBudgetChars", MockPromptBuilder.DefaultBudget)
        };
        switch (s.Mode)
        {
            case SessionMode.CompanyStyle:
                await AddApplicationAsync(s, includeProfile: false, includeLinks: false, ctx, ct);
                await AddPastQuestionsAsync(s, ctx, ct);
                break;
            case SessionMode.FullLoop:
                await AddApplicationAsync(s, includeProfile: true, includeLinks: true, ctx, ct);
                break;
            case SessionMode.WeaknessFocus:
                await AddWeaknessAsync(ctx, ct);
                break;
        }
        return ctx;
    }

    private async Task AddApplicationAsync(MockSession s, bool includeProfile, bool includeLinks,
        MockContext ctx, CancellationToken ct)
    {
        if (s.ApplicationId is not { } appId)
        {
            ctx.Sources.Add(new("jd", "unavailable"));
            ctx.Sources.Add(new("resume", "unavailable"));
            return;
        }

        using var doc = await jobs.GetInterviewContextAsync(appId, includeLinks, ct);
        if (doc is null)
        {
            ctx.Sources.Add(new("jd", "unavailable"));
            ctx.Sources.Add(new("resume", "unavailable"));
            return;
        }

        var root = doc.RootElement;
        ctx.CompanyName = Str(root, "company", "name");
        ctx.Role = Str(root, "role");
        ctx.JdText = Str(root, "jdText");
        ctx.JdSourceUrl = Str(root, "jdSourceUrl");
        ctx.ResumeText = Str(root, "resumeText");
        if (includeProfile) ctx.CompanyProfile = Str(root, "company", "profile");
        ctx.Sources.Add(new("jd", string.IsNullOrWhiteSpace(ctx.JdText) ? "empty" : "used"));
        ctx.Sources.Add(new("resume", string.IsNullOrWhiteSpace(ctx.ResumeText) ? "empty" : "used"));

        if (includeProfile)
            ctx.Sources.Add(new("company", string.IsNullOrWhiteSpace(ctx.CompanyProfile) ? "empty" : "used"));

        if (includeLinks && root.TryGetProperty("links", out var links) && links.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var l in links.EnumerateArray())
            {
                var url = Str(l, "url");
                if (url is null) continue;
                ctx.Links.Add(new MockContextLink(url, Str(l, "title"), Str(l, "text"), Str(l, "status") ?? "failed"));
            }
            var ok = ctx.Links.Count(l => l.Status == "ok" && !string.IsNullOrWhiteSpace(l.Text));
            ctx.Sources.Add(new("links", ok > 0 ? "used" : "empty"));
        }
    }

    private async Task AddPastQuestionsAsync(MockSession s, MockContext ctx, CancellationToken ct)
    {
        if (s.ApplicationId is not { } appId)
        {
            ctx.Sources.Add(new("pastQuestions", "unavailable"));
            return;
        }
        using var doc = await interviews.GetApplicationQuestionsAsync(appId, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("questions", out var qs)
            || qs.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            ctx.Sources.Add(new("pastQuestions", doc is null ? "unavailable" : "empty"));
            return;
        }
        foreach (var q in qs.EnumerateArray())
        {
            var text = Str(q, "text");
            if (text is null) continue;
            var stage = Str(q, "stage");
            var company = Str(q, "companyName");
            var role = Str(q, "role");
            var line = (stage is null ? "" : $"[{stage}] ") + text
                + (company is null && role is null ? "" : $" ({company} · {role})");
            ctx.PastQuestions.Add(line.Length > 300 ? line[..300] : line);
        }
        ctx.Sources.Add(new("pastQuestions", ctx.PastQuestions.Count > 0 ? "used" : "empty"));
    }

    private async Task AddWeaknessAsync(MockContext ctx, CancellationToken ct)
    {
        using (var radar = await analytics.GetRadarAsync(ct))
        {
            if (radar is null)
                ctx.Sources.Add(new("radar", "unavailable"));
            else if (radar.RootElement.TryGetProperty("sources", out var sources)
                     && sources.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                // 优先面试来源的短板;面试来源无数据则取模拟来源。
                var pick = FindSourceWithData(sources, "interview") ?? FindSourceWithData(sources, "mock");
                if (pick is null)
                    ctx.Sources.Add(new("radar", "empty"));
                else
                {
                    var weakest = pick.Value
                        .EnumerateArray()
                        .Where(p => p.TryGetProperty("hasData", out var h) && h.ValueKind == System.Text.Json.JsonValueKind.True
                                    && p.TryGetProperty("current", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Number)
                        .OrderBy(p => p.GetProperty("current").GetInt32())
                        .Take(2)
                        .Select(p => $"{Str(p, "dimension")} ({p.GetProperty("current").GetInt32()})")
                        .ToList();
                    ctx.WeakDimensions.AddRange(weakest);
                    ctx.Sources.Add(new("radar", weakest.Count > 0 ? "used" : "empty"));
                }
            }
        }

        using var due = await knowledge.GetDueAsync(7, ct);
        if (due is null) { ctx.Sources.Add(new("knowledge", "unavailable")); return; }
        foreach (var day in due.RootElement.EnumerateArray())
        {
            if (!day.TryGetProperty("items", out var items) || items.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
            foreach (var item in items.EnumerateArray())
            {
                var title = Str(item, "title");
                if (title is not null && ctx.DueKnowledge.Count < 10) ctx.DueKnowledge.Add(title);
            }
        }
        ctx.Sources.Add(new("knowledge", ctx.DueKnowledge.Count > 0 ? "used" : "empty"));
    }

    /// <summary>返回 points 数组(至少一个 hasData 点)的 source,否则 null。</summary>
    private static System.Text.Json.JsonElement? FindSourceWithData(System.Text.Json.JsonElement sources, string name)
    {
        foreach (var s in sources.EnumerateArray())
        {
            if (Str(s, "source") != name) continue;
            if (!s.TryGetProperty("points", out var points)) return null;
            var any = points.EnumerateArray().Any(p => p.TryGetProperty("hasData", out var h)
                                                       && h.ValueKind == System.Text.Json.JsonValueKind.True);
            return any ? points : null;
        }
        return null;
    }

    private static string? Str(System.Text.Json.JsonElement e, params string[] path)
    {
        var cur = e;
        foreach (var p in path)
        {
            if (cur.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            if (!cur.TryGetProperty(p, out var next)) return null;
            cur = next;
        }
        if (cur.ValueKind != System.Text.Json.JsonValueKind.String) return null;
        var v = cur.GetString();
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }
}
