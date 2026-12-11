using System.Text;
using YourInterview.SharedContracts.Analysis;

namespace YourInterview.Analysis.Worker.Analysis;

/// <summary>
/// 阶段 4:诊断 —— 把客观指标翻译成六维评分 + 可执行的问题清单。
///
/// 这是整个管线里唯一"有主观判断"的地方,所以规则必须写清楚、可质疑、可调整。
/// 每一条评分规则都给出阈值来源,不用黑箱公式。
///
/// 核心设计取舍:**不用 LLM 打分**,用显式规则。
/// 理由:① 可复现(同一份音频跑两次结果一样)② 可解释(用户能看懂为什么扣分)
/// ③ 免费(LLM 调用有成本与配额)。LLM 的价值在别处(生成推荐答案),不在算分。
/// </summary>
public sealed class DiagnoseStage(ILogger<DiagnoseStage> logger) : IPipelineStage
{
    public string Name => "Diagnose";

    public bool CanRun(PipelineContext context, PipelineState state) => state.Metrics is not null;

    public async Task<PipelineState> ExecuteAsync(PipelineContext context, PipelineState state,
        CancellationToken ct)
    {
        var m = state.Metrics!;
        var scores = Score(m);

        // 说话人标注已由上游 SpeakerLabelStage 完成(Transcribe 之后、Measure 之前):
        // marker 解析 / 可信标签保留 / 无 marker 全文候选人。这里只按现有标签拼接,
        // 不再做任何重写 —— 之前的文本长度启发式(前半段短句=面试官)已被证明错得离谱。
        state.InterviewerTranscript = string.Join(" ",
            state.Segments.Where(s => s.Speaker == "INTERVIEWER").Select(s => s.Text));
        state.CandidateTranscript = string.Join(" ",
            state.Segments.Where(s => s.Speaker == "CANDIDATE").Select(s => s.Text));

        state.ReportMarkdown = BuildReport(context, state, m, scores);

        state.Stages.Add(new StageResult(Name, true, null, 0));
        logger.LogInformation("诊断完成:总分 {Overall}", scores.Overall);

        await Task.CompletedTask;
        return state;
    }

    /// <summary>六维评分:委托给 BuildingBlocks 的共享规则(S23),结果与迁移前一致。</summary>
    internal static DimensionScores Score(SpeechMetrics m)
    {
        var s = SpeechScoring.Score(m);
        return new DimensionScores(s.Pronunciation, s.Fluency, s.SentenceIntegrity, s.Structure,
            s.TechnicalDepth, s.Relevance);
    }
    internal static int ScoreStructure(SpeechMetrics m) => SpeechScoring.ScoreStructure(m);
    internal static int ScoreTechnicalDepth(SpeechMetrics m) => SpeechScoring.ScoreTechnicalDepth(m);
    internal static int ScoreRelevance(SpeechMetrics m) => SpeechScoring.ScoreRelevance(m);

    /// <summary>
    /// 生成 Markdown 报告 —— 用户真正会读的东西。
    /// 结构固定:结论 → 六维 → 指标 → 问题清单 → 下一步。
    /// </summary>
    internal static string BuildReport(PipelineContext context, PipelineState state,
        SpeechMetrics m, DimensionScores scores)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"# 面试录音分析报告");
        sb.AppendLine();
        sb.AppendLine($"- 面试条目:`{context.InterviewEntryId}`");
        sb.AppendLine($"- 分析时间:{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC");
        sb.AppendLine(m.HasAudio
            ? $"- 音频时长:{m.DurationSeconds:F0} 秒({m.DurationSeconds / 60:F1} 分钟)"
            : $"- 文本模式:无音频,按粘贴文本分析(时长为按 150wpm 估算,约 {m.DurationSeconds:F0} 秒)");
        sb.AppendLine();

        sb.AppendLine("## 一句话结论");
        sb.AppendLine();
        sb.AppendLine(OneLiner(scores, m));
        sb.AppendLine();

        sb.AppendLine("## 六维评分");
        sb.AppendLine();
        sb.AppendLine("| 维度 | 分数 | 说明 |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine(scores.Pronunciation.HasValue
            ? $"| 发音 | {scores.Pronunciation} | 术语读错 {m.ProblemWords.Count} 个 |"
            : "| 发音 | N/A | 文本模式无音频,未测量 |");
        sb.AppendLine($"| 流利度 | {scores.Fluency} | 填充词 {m.FillerWordCount} 次 / 长停顿 {m.LongPauseCount} 次 |");
        sb.AppendLine($"| 语句完整性 | {scores.SentenceIntegrity} | 平均句长 {m.AverageSentenceLength:F1} 词 |");
        sb.AppendLine($"| 结构 | {scores.Structure} | 骨架证据不足(见下方说明) |");
        sb.AppendLine($"| 技术深度 | {scores.TechnicalDepth} | 术语密度与解释性表述 |");
        sb.AppendLine($"| 相关性 | {scores.Relevance} | 回答长度合理性 |");
        sb.AppendLine($"| **加权总分** | **{scores.Overall}** | 权重:技术深度 28% / 结构 22% / 相关性 18% |");
        sb.AppendLine();

        sb.AppendLine("## 客观指标");
        sb.AppendLine();
        sb.AppendLine($"- 词数:{m.WordCount}");
        sb.AppendLine($"- 语速:{m.WordsPerMinute:F1} wpm(舒适区 130-170)");
        sb.AppendLine($"- 平均句长:{m.AverageSentenceLength:F1} 词");
        sb.AppendLine($"- 过短句(<5 词):{m.ShortSentenceCount} 条");
        sb.AppendLine($"- 自我重复:{m.SelfRepetitionCount} 次");
        sb.AppendLine($"- 停顿总时长:{m.TotalSilenceSeconds:F1} 秒");
        if (m.HasAudio)
        {
            sb.AppendLine($"- 发音准确度均分:{m.PronunciationAccuracy:F1}");
            sb.AppendLine($"- 低分词(<60)占比:{m.LowScoreWordRatio:F1}%");
        }
        sb.AppendLine();

        if (m.FillerWordBreakdown.Count > 0)
        {
            sb.AppendLine("### 填充词明细");
            sb.AppendLine();
            foreach (var kv in m.FillerWordBreakdown.OrderByDescending(x => x.Value))
                sb.AppendLine($"- {kv.Key}:{kv.Value} 次");
            sb.AppendLine();
        }

        if (m.HasAudio && m.ProblemWords.Count > 0)
        {
            sb.AppendLine("### 发音问题词");
            sb.AppendLine();
            sb.AppendLine("| 词 | 准确度 |");
            sb.AppendLine("|---|---|");
            foreach (var w in m.ProblemWords.Take(15))
                sb.AppendLine($"| {w.Word} | {w.AccuracyScore:F0} |");
            sb.AppendLine();
        }

        sb.AppendLine("## 优先改进项");
        sb.AppendLine();
        var idx = 1;
        foreach (var (title, action) in Priorities(scores, m))
        {
            sb.AppendLine($"{idx}. **{title}** —— {action}");
            idx++;
        }
        sb.AppendLine();

        sb.AppendLine("## 方法说明与本管线的能力边界");
        sb.AppendLine();
        sb.AppendLine("评分用**显式规则**从客观指标推导,不用 LLM 打分。");
        sb.AppendLine("好处是同一份音频重复分析结果一致、扣分原因可追溯。");
        sb.AppendLine();
        sb.AppendLine("诚实说明三个测不准的地方:");
        sb.AppendLine();
        sb.AppendLine("- **结构(S)**:判断结构好坏需要看到面试官的问题。仅凭音频无法确知「回答有没有对上题」,所以这一维封顶 75 分,分数偏低代表「证据不足」而非「一定很差」。");
        sb.AppendLine("- **技术深度(T)**:术语密度只能说明「在技术语境里说话」,不能证明「说对了」。");
        sb.AppendLine("- **说话人分离**:文本中的「面试官:/我:」等标记会被解析为说话人;无标记时整段视为候选人发言。若转写稿里混杂了面试官的长篇铺垫且无标记,部分指标会受影响 —— 粘贴文本时建议保留说话人标记。");
        sb.AppendLine();
        sb.AppendLine("要拿到真正准确的结构与技术深度评分,需要**结合面试官问题**做分析 ——");
        sb.AppendLine("这正是「实战机经」模块手工录入问答的价值所在。");

        return sb.ToString();
    }

    private static string OneLiner(DimensionScores s, SpeechMetrics m)
    {
        var weakest = s.WeakestDimension();

        // 发音高但其它维度低,是最常见的画像 —— 要明确指出"不是发音问题"
        // (文本模式下发音为 null,直接跳过这一条)
        if (s.Pronunciation is >= 85 && s.Structure < 60)
            return $"发音不是瓶颈(准确度 {m.PronunciationAccuracy:F0}),真正拖后腿的是**{weakest}**。" +
                   "把注意力从口音移到「怎么组织答案」上,收益会大得多。";

        if (m.AverageSentenceLength < 8)
            return $"句子明显被切碎(平均仅 {m.AverageSentenceLength:F1} 词),这是当前最大的问题。" +
                   "表达被切成片段后,即使每个知识点都对,听感上也会显得没有主张。";

        if (s.Fluency < 60)
            return $"流利度偏低({s.Fluency} 分),主要来自 {m.FillerWordCount} 次填充词与 {m.LongPauseCount} 次长停顿。" +
                   "用「Let me think for a second」的静默两秒替代 um/uh,是最快见效的一项。";

        return $"整体均衡,最该补的是**{weakest}**。保持现有节奏,针对这一维做专项练习。";
    }

    private static IEnumerable<(string Title, string Action)> Priorities(DimensionScores s,
        SpeechMetrics m)
    {
        var list = new List<(int Weight, string Title, string Action)>();

        if (m.AverageSentenceLength < 10)
            list.Add((100, $"把句子说完整(当前平均 {m.AverageSentenceLength:F1} 词)",
                "练「结论句 + 两个支撑句」的三句话单元,把短句合并成带因果或让步关系的复合句。"));

        if (s.Structure < 60)
            list.Add((95, "给回答加骨架",
                "背万能结构:The short answer is X. Three things I'd focus on. First... Second... Third... The main trade-off is..."));

        if (m.FillerWordCount > 10)
            list.Add((85, $"减少填充词({m.FillerWordCount} 次)",
                "用两秒静默替代 um/uh。停顿不会让人觉得你卡住,填充词会。"));

        if (m.ProblemWords.Any(w => w.AccuracyScore < 60))
        {
            var worst = m.ProblemWords.Where(w => w.AccuracyScore < 60).Take(3)
                .Select(w => w.Word).ToList();
            list.Add((80, "纠正专业术语发音",
                $"重点练这几个:{string.Join(", ", worst)}。术语读错对专业可信度的伤害大于普通词。"));
        }

        if (m.WordsPerMinute > 0 && (m.WordsPerMinute < 120 || m.WordsPerMinute > 185))
            list.Add((70, $"调整语速(当前 {m.WordsPerMinute:F0} wpm)",
                "目标区间 130-170 wpm。太快显得紧张,太慢显得在挤单词。"));

        if (s.TechnicalDepth < 65)
            list.Add((65, "加强技术纵深",
                "讲技术点时补上「为什么这么做」和「代价是什么」。只给结论会被判断为深度不足。"));

        return list.OrderByDescending(x => x.Weight).Take(4).Select(x => (x.Title, x.Action));
    }
}
