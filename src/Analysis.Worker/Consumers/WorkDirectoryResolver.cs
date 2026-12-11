using Microsoft.Extensions.Configuration;

namespace YourInterview.Analysis.Worker.Consumers;

/// <summary>
/// 分析工作目录(scratch)根的解析,供分析消费者与账号清理共用(S08)。
/// 绝对路径配置直接用;相对路径锚定到仓库根(RootDirectory 存在时),否则进程目录;默认 storage/analysis。
/// 每个面试条目的工作目录为 {root}/{entryId}。
/// </summary>
public static class WorkDirectoryResolver
{
    public static string Resolve(IConfiguration config)
    {
        var workRootCfg = config["Storage:WorkDirectory"];
        return !string.IsNullOrWhiteSpace(workRootCfg) && Path.IsPathRooted(workRootCfg)
            ? workRootCfg!
            : Path.Combine(
                config["Storage:RootDirectory"] is { Length: > 0 } rootDir && Directory.Exists(rootDir)
                    ? rootDir
                    : AppContext.BaseDirectory,
                string.IsNullOrWhiteSpace(workRootCfg) ? "storage/analysis" : workRootCfg!);
    }
}
