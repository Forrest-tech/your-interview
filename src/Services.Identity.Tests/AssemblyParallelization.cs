using Xunit;

// 测试库由本项目多个测试类共享,部分用例以全库统计的差值做精确断言(如 S07 的 auth.login.failed 计数)。
// 并行执行时,其他类写入的登录失败审计会落进别人的统计窗口,导致差值偏离(实测 CI 3 vs 2)。
// 因此本程序集串行运行。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
