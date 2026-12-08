using Xunit;

namespace YourInterview.Services.Interviews.Tests;

// RemindersApiTests 与 StartTranscriptionApiTests 都在 InitializeAsync 写、Dispose 清进程级环境变量
// (ConnectionStrings__InterviewsDb 等)。xUnit 默认跨类并行,一方清空时另一方的 WAF 可能回落到
// appsettings 的 127.0.0.1:5432(真实库)。同一集合 + 禁用并行把二者串行化。
[CollectionDefinition("InterviewsWafEnv", DisableParallelization = true)]
public sealed class InterviewsWafEnvCollection
{
}
