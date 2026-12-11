// module-review 2026-12 · S23/S21:模拟 LLM(本地验证用,opt-in)。
// 仅当配置 Llm:Provider=Fake 时由 AiGateway 使用;默认(未配置或其它值)走真实模型。
// 返回固定 JSON:同一个对象同时包含「出题」字段(questions)与「内容评分」字段
// (structure / technicalDepth / relevance 等),分别被 MockAiParsing.ParseQuestions / ParseScore 解析。
// 分数是夹具值,不代表模型判断;真实模型的输出质量需在 verify 阶段用真实密钥核实。
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using YourInterview.SharedContracts.Ai;

namespace YourInterview.BuildingBlocks.Ai;

public sealed class FakeLlmClient : ILlmClient
{
    public const string ModelName = "fake-llm";
    public const string ConfigKey = "Llm:Provider";
    public const string FakeProviderName = "Fake";

    /// <summary>配置是否选择了假 LLM。未配置 / 其它值 = 真实 provider(生产默认)。</summary>
    public static bool IsEnabled(IConfiguration config)
        => string.Equals(config[ConfigKey], FakeProviderName, StringComparison.OrdinalIgnoreCase);

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var latency = Stopwatch.GetElapsedTime(started);
        return Task.FromResult(new LlmResponse(FixtureJson, ModelName, null, null, latency));
    }

    /// <summary>固定内容维度分(与 <see cref="FixtureJson"/> 一致)。</summary>
    public const int Structure = 72;
    public const int TechnicalDepth = 64;
    public const int Relevance = 80;

    /// <summary>固定夹具。内容维度分 72/64/80。修改会破坏 S23FakeProvidersTests 的期望值。</summary>
    public const string FixtureJson = """
        {
          "questions": [
            {"questionText": "Explain how a TCP three-way handshake establishes a connection.", "type": "Technical", "difficulty": 3, "expectedPoints": "SYN, SYN-ACK, ACK"},
            {"questionText": "Describe a time you resolved a conflict within your team.", "type": "Behavioral", "difficulty": 2, "expectedPoints": "Situation, action, result"}
          ],
          "structure": 72,
          "technicalDepth": 64,
          "relevance": 80,
          "comment": "Fake LLM fixture: deterministic content scores for local testing.",
          "recommendedAnswer": "Fixture answer.",
          "betterStructure": "Fixture structure.",
          "issues": [
            {"dimension": "structure", "title": "Fixture issue", "detail": "Fixture detail.", "evidence": "Fixture evidence.", "suggestion": "Fixture suggestion.", "severity": 2}
          ]
        }
        """;
}
