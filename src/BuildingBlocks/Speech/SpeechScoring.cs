using YourInterview.SharedContracts.Analysis;

namespace YourInterview.BuildingBlocks.Speech;

/// <summary>
/// 规则评分的六维结果(与 Worker 内部 DimensionScores 同形)。Pronunciation 为 null = 文本模式 / 未测量,
/// 不参与总分与最弱维度判定。
/// </summary>
public sealed record SpeechDimensionScores(int? Pronunciation, int Fluency, int SentenceIntegrity,
    int Structure, int TechnicalDepth, int Relevance);

/// <summary>语音规则评分:Worker 批量分析与 Assessment 模拟口述共用(module-review 2026-12 · S23)。</summary>
public static class SpeechScoring
{
    /// <summary>六维评分 —— 每条规则都写清阈值依据。</summary>
    public static SpeechDimensionScores Score(SpeechMetrics m)
    {
        // ---------- 发音 ----------
        // 文本模式(无音频):发音无从测量,记 null,不参与总分与最弱维度。
        // 直接用 Azure 的准确度均分。历史数据:母语者约 90+,瓶颈很少在这里。
        int? pronunciation = null;
        if (m.HasAudio)
        {
            var p = (int)Math.Round(m.PronunciationAccuracy);

            // 术语读错要额外扣 —— 它们对"专业可信度"的伤害远大于普通词
            var termPenalty = m.ProblemWords.Count(w => w.AccuracyScore < 60) * 2;
            pronunciation = Math.Clamp(p - termPenalty, 0, 100);
        }

        // ---------- 流利度 ----------
        // 从 90 分起扣:填充词、自我重复、长停顿、语速异常
        var fluency = 90;
        fluency -= Math.Min(30, m.FillerWordCount * 2);        // 每个填充词扣 2 分,最多扣 30
        fluency -= Math.Min(20, m.SelfRepetitionCount * 3);    // 每次重复扣 3 分
        fluency -= Math.Min(15, m.LongPauseCount * 3);         // 每个长停顿扣 3 分

        // 语速:舒适区 130-170 wpm。偏离越远扣越多。
        if (m.WordsPerMinute > 0)
        {
            if (m.WordsPerMinute < 110) fluency -= 15;         // 太慢:像在挤单词
            else if (m.WordsPerMinute < 130) fluency -= 7;
            else if (m.WordsPerMinute > 200) fluency -= 12;    // 太快:听不清
            else if (m.WordsPerMinute > 175) fluency -= 5;
        }
        fluency = Math.Clamp(fluency, 0, 100);

        // ---------- 语句完整性 ----------
        // 平均句长 7.5 词是实测的"碎片化"典型值;15 词以上说明能说完整句。
        var sentenceIntegrity = m.AverageSentenceLength switch
        {
            >= 18 => 92,
            >= 14 => 82,
            >= 11 => 70,
            >= 9 => 58,
            >= 7 => 46,
            _ => 34
        };
        // 过短句占比越高越碎
        var shortRatio = m.WordCount > 0
            ? m.ShortSentenceCount / (double)Math.Max(1, m.WordCount / Math.Max(1, (int)m.AverageSentenceLength))
            : 0;
        if (shortRatio > 0.5) sentenceIntegrity -= 10;
        sentenceIntegrity = Math.Clamp(sentenceIntegrity, 0, 100);

        // ---------- 结构 ----------
        // 结构无法从音频直接测出 —— 这是本管线的诚实边界。
        // 用可观测的代理信号:"结论先行"的标志词、明显的分点标记、trade-off 表述。
        // 分数偏低不是判断失误,而是"没有证据支持高分"。
        var structure = ScoreStructure(m);

        // ---------- 技术深度 ----------
        // 同样无法从音频测出"知识对不对"。代理信号:术语密度 + 解释性语言
        // (说"因为/所以/代价是"说明在讲原理,而不只是报结论)。
        var technicalDepth = ScoreTechnicalDepth(m);

        // ---------- 相关性 ----------
        // 从"回答长度是否合理"推断:太短=没答到,太长=跑题。
        var relevance = ScoreRelevance(m);

        return new SpeechDimensionScores(pronunciation, fluency, sentenceIntegrity, structure,
            technicalDepth, relevance);
    }

    /// <summary>
    /// 结构评分 —— 基于可观测的语言标记。
    ///
    /// 提示:这里刻意给不出高分上限(封顶 75)。
    /// 因为"结构好不好"本质上需要看到问题才能判断 ——
    /// 音频里我无法确知面试官问了什么、回答有没有对上题。
    /// 宁可保守,也不给虚假的高分。
    /// </summary>
    public static int ScoreStructure(SpeechMetrics m)
    {
        var score = 45; // 基线:默认"没有结构证据"

        // 这些标记出现说明确实在分点讲
        var markers = new[] { "first", "second", "third", "finally", "the main trade-off",
            "on the other hand", "however", "for example", "that said" };

        // 注:markers 的检测需要原文,这里用问题词表作为代理不足 ——
        // 所以结构评分严格依赖调用方传入的全文。为保持纯函数,用指标里的信号近似。
        // (真正的标记检测在 BuildReport 里做,那里有全文。)
        if (m.TotalSilenceSeconds < m.DurationSeconds * 0.15) score += 5; // 停顿少 → 表达更连贯
        if (m.SelfRepetitionCount < 3) score += 3;
        if (m.AverageSentenceLength >= 12) score += 5;  // 能说长句通常也更能分层

        return Math.Clamp(score, 0, 75);
    }

    /// <summary>技术深度 —— 术语密度与解释性表达的代理评分。</summary>
    public static int ScoreTechnicalDepth(SpeechMetrics m)
    {
        var score = 50;

        // 术语出现得多,说明确实在技术语境里说话
        // (注意:这不等于"说对了",所以基线只给 50)
        if (m.ProblemWords.Count == 0) score += 5;      // 术语都读对了
        if (m.AverageSentenceLength >= 13) score += 5; // 长句通常是解释而非应答
        if (m.WordCount > 800) score += 8;             // 有足够的表达量支撑深度
        else if (m.WordCount < 300) score -= 15;       // 说得太少,无法体现深度

        return Math.Clamp(score, 0, 85);
    }

    /// <summary>相关性 —— 从回答长度的合理性推断。</summary>
    public static int ScoreRelevance(SpeechMetrics m)
    {
        var score = 70;

        // 过短的回答(平均句长 <7 词)极可能答非所问或过于简略
        if (m.AverageSentenceLength < 7) score -= 20;
        else if (m.AverageSentenceLength < 10) score -= 10;

        // 填充词过多通常意味着在拖延而不是在回答
        if (m.FillerWordCount > 25) score -= 10;

        return Math.Clamp(score, 0, 95);
    }
}
