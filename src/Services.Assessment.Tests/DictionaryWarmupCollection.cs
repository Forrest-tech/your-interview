using Xunit;

namespace YourInterview.Services.Assessment.Tests;

// DictionaryTicket130Tests 的 TB1b 断言"StartAsync 在预热完成前返回"——依赖墙钟时序（预热 Sleep 800ms），
// 全量并行时会被其他词典测试的 CPU/分配抢占而偶发失败。同一集合 + 禁用并行,与 WAF 测试的处理一致。
[CollectionDefinition("DictionaryWarmupTiming", DisableParallelization = true)]
public sealed class DictionaryWarmupTimingCollection
{
}
