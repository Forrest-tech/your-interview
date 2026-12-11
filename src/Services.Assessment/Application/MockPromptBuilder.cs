using System.Text;
using System.Text.Json;
using YourInterview.Services.Assessment.Domain;

namespace YourInterview.Services.Assessment.Application;

// ============================================================================
//  S24:出题提示词构建(纯函数)。
//  - 基础指令与 S23 之前逐字一致(无上下文时输出与旧版相同,保护既有测试);
//  - 上下文区受字符预算约束,超出时按固定顺序截断:
//    外链正文 → 公司简介 → 简历尾部 → JD 尾部 → 历史题 → 到期知识卡;
//  - 返回的 Fitted 即"实际送给模型的上下文",用于快照落库。
// ============================================================================

public static class MockPromptBuilder
{
    public const int DefaultBudget = 24_000;

    /// <summary>低于此长度的截断片段没有意义,直接丢弃该段。</summary>
    private const int MinKeepChars = 200;

    public sealed record Built(string Prompt, MockContext Fitted, MockContext Original);

    public static Built Build(MockSession s, int count, MockContext? context)
    {
        var original = context ?? new MockContext();
        var fitted = Fit(original);
        return new Built(Render(s, count, fitted), fitted, original);
    }

    /// <summary>按预算裁剪(不修改入参)。循环每轮至少缩短一个字段,必然终止。</summary>
    public static MockContext Fit(MockContext input)
    {
        var c = input.Clone();
        while (ContextSection(c).Length > c.Budget)
        {
            if (c.Links.Any(l => !string.IsNullOrEmpty(l.Text)))
            {
                c.Links = c.Links.Select(l => l with { Text = Shrink(l.Text) }).ToList();
                continue;
            }
            if (!string.IsNullOrEmpty(c.CompanyProfile)) { c.CompanyProfile = Shrink(c.CompanyProfile); continue; }
            if (!string.IsNullOrEmpty(c.ResumeText)) { c.ResumeText = Shrink(c.ResumeText); continue; }
            if (!string.IsNullOrEmpty(c.JdText)) { c.JdText = Shrink(c.JdText); continue; }
            if (c.PastQuestions.Count > 0) { c.PastQuestions = c.PastQuestions.Take(c.PastQuestions.Count / 2).ToList(); continue; }
            if (c.DueKnowledge.Count > 0) { c.DueKnowledge = c.DueKnowledge.Take(c.DueKnowledge.Count / 2).ToList(); continue; }
            break;
        }
        return c;
    }

    /// <summary>保留头部一半;剩余不足 MinKeepChars 则整段丢弃(null)。</summary>
    public static string? Shrink(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var keep = text.Length / 2;
        return keep < MinKeepChars ? null : text[..keep];
    }

    /// <summary>渲染完整提示词(基础指令 + 上下文区)。</summary>
    public static string Render(MockSession s, int count, MockContext ctx)
    {
        var baseText = BasePrompt(s, count);
        var section = ContextSection(ctx);
        return section.Length == 0 ? baseText : baseText + "\n" + section;
    }

    private static string BasePrompt(MockSession s, int count)
    {
        var modeHint = s.Mode switch
        {
            SessionMode.TopicDrill => $"Focus on the topic: {s.Topic}",
            SessionMode.CompanyStyle => $"Mimic the interview style of: {s.CompanyStyle}",
            SessionMode.WeaknessFocus => $"Focus on the weak area: {s.Topic}",
            _ => "Mix technical, system design and behavioral questions like a real interview loop."
        };
        return $$"""
            You are an interviewer. Generate exactly {{count}} interview questions for a mock practice session.
            Session title: {{s.Title}}
            Mode: {{s.Mode}}
            {{modeHint}}
            Language for questions: {{s.Language}}
            Respond with ONLY a JSON array, no prose. Each item:
            {"questionText":"...","type":"Technical|SystemDesign|Behavioral|Coding|ProjectDeepDive|ReverseQuestion","difficulty":1-5,"expectedPoints":["point1","point2"]}
            """;
    }

    /// <summary>上下文区文本;没有任何上下文时为空串。</summary>
    public static string ContextSection(MockContext c)
    {
        if (c.IsEmpty) return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("The candidate's own material follows. Ground the questions in the job description and resume,");
        sb.AppendLine("and do not repeat the past questions listed below.");
        if (!string.IsNullOrWhiteSpace(c.CompanyName)) sb.AppendLine($"Company: {c.CompanyName}");
        if (!string.IsNullOrWhiteSpace(c.Role)) sb.AppendLine($"Role: {c.Role}");
        if (!string.IsNullOrWhiteSpace(c.CompanyProfile)) sb.AppendLine($"Company profile:\n{c.CompanyProfile}");
        if (!string.IsNullOrWhiteSpace(c.JdSourceUrl)) sb.AppendLine($"Posting URL: {c.JdSourceUrl}");
        if (!string.IsNullOrWhiteSpace(c.JdText)) sb.AppendLine($"Job description:\n{c.JdText}");
        if (!string.IsNullOrWhiteSpace(c.ResumeText)) sb.AppendLine($"Candidate resume:\n{c.ResumeText}");
        var linked = c.Links.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
        if (linked.Count > 0)
        {
            sb.AppendLine("Linked pages:");
            foreach (var l in linked)
                sb.AppendLine($"- {l.Url}{(string.IsNullOrWhiteSpace(l.Title) ? "" : $" ({l.Title})")}:\n{l.Text}");
        }
        if (c.PastQuestions.Count > 0)
        {
            sb.AppendLine("Past interview questions (do not repeat):");
            foreach (var q in c.PastQuestions) sb.AppendLine($"- {q}");
        }
        if (c.WeakDimensions.Count > 0)
            sb.AppendLine($"Weakest dimensions to focus on: {string.Join(", ", c.WeakDimensions)}");
        if (c.DueKnowledge.Count > 0)
            sb.AppendLine($"Knowledge cards due for review: {string.Join("; ", c.DueKnowledge)}");
        return sb.ToString().TrimEnd();
    }

    /// <summary>快照 JSON:实际使用的上下文 + 来源状态 + 是否被截断(便于前端"Based on"与可解释性)。</summary>
    public static string SnapshotJson(MockSession s, Built built)
    {
        var f = built.Fitted;
        var o = built.Original;
        var truncated = new List<string>();
        if (f.Links.Count != o.Links.Count || f.Links.Zip(o.Links).Any(p => p.First.Text?.Length != p.Second.Text?.Length))
            truncated.Add("links");
        if (f.CompanyProfile?.Length != o.CompanyProfile?.Length) truncated.Add("companyProfile");
        if (f.ResumeText?.Length != o.ResumeText?.Length) truncated.Add("resume");
        if (f.JdText?.Length != o.JdText?.Length) truncated.Add("jd");
        if (f.PastQuestions.Count != o.PastQuestions.Count) truncated.Add("pastQuestions");
        if (f.DueKnowledge.Count != o.DueKnowledge.Count) truncated.Add("dueKnowledge");

        var snapshot = new
        {
            mode = s.Mode.ToString(),
            budget = f.Budget,
            usedChars = ContextSection(f).Length,
            sources = o.Sources.Select(x => new { x.Name, x.Status }),
            truncated,
            company = f.CompanyName,
            role = f.Role,
            jdSourceUrl = f.JdSourceUrl,
            companyProfile = f.CompanyProfile,
            jdText = f.JdText,
            resumeText = f.ResumeText,
            links = f.Links.Select(l => new { l.Url, l.Title, l.Text, l.Status }),
            pastQuestions = f.PastQuestions,
            weakDimensions = f.WeakDimensions,
            dueKnowledge = f.DueKnowledge,
        };
        return JsonSerializer.Serialize(snapshot);
    }
}
