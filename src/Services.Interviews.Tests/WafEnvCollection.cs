using Xunit;

namespace YourInterview.Services.Interviews.Tests;

// RemindersApiTests 与 StartTranscriptionApiTests 都在 InitializeAsync 写、Dispose 清进程级环境变量
// (ConnectionStrings__InterviewsDb 等)。xUnit 默认跨类并行,一方清空时另一方的 WAF 可能回落到
// appsettings 的 127.0.0.1:5432(真实库)。同一集合 + 禁用并行把二者串行化。
[CollectionDefinition("InterviewsWafEnv", DisableParallelization = true)]
public sealed class InterviewsWafEnvCollection
{
}

// ReminderDueDispatcherTests 以未来时钟(2030)调用 ReminderDueBatch.DispatchOnceAsync,其"到期提醒"查询是跨用户全表的,
// 会给 ReminderSyncTests 正在对账的提醒行打上 EmailDispatchedAt(xmin 变化),后者 SaveChanges 偶发
// DbUpdateConcurrencyException。两类同属本集合即串行,互不重叠。
[CollectionDefinition("RoundReminderTables")]
public sealed class RoundReminderTablesCollection
{
}
