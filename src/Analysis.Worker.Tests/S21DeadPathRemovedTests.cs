using FluentAssertions;
using YourInterview.Analysis.Worker.Consumers;
using Xunit;

namespace YourInterview.Analysis.Worker.Tests;

/// <summary>
/// S21(module-review 2026-12):Worker 里的死路径已删除 ——
/// InterviewAnalysisCompleted 消费者(曾经 POST /api/analytics/ability 回写雷达)
/// 没有任何发布者,且与 Analytics 的事件消费重复。删除后程序集内不得再存在该类型。
/// 结构性断言:反射扫描本程序集的全部类型。
/// </summary>
public sealed class S21DeadPathRemovedTests
{
    [Fact]
    public void DeadInterviewAnalysisCompletedConsumer_IsNotInWorkerAssembly()
    {
        var types = typeof(InterviewAnalysisRequestedConsumer).Assembly.GetTypes();

        types.Select(t => t.Name).Should().NotContain("InterviewAnalysisCompletedConsumer");
    }
}
