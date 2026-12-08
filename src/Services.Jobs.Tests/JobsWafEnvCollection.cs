using Xunit;

namespace YourInterview.Services.Jobs.Tests;

// DeleteAuthorizationApiTests 在 InitializeAsync 写、Dispose 清进程级环境变量(Jwt__SigningKey、ConnectionStrings__Jobs)。
// 与 Interviews 的 WAF 测试同一处理:非并行集合,避免一方清空时另一方回落到真实库。
[CollectionDefinition("JobsWafEnv", DisableParallelization = true)]
public sealed class JobsWafEnvCollection
{
}
