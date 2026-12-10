using Microsoft.EntityFrameworkCore;

namespace YourInterview.Services.AiGateway.Infrastructure.Persistence;

/// <summary>
/// AiGateway 数据库启动任务 —— 只建表,不写任何种子数据。
///
/// ★ 遵循 2026-09-17 数据规范(Forrest 要求):
///   重要业务数据只能来自数据库,不从代码里的硬编码种子写入。
///   凭据(ai_settings)必须由用户在设置页自己填 ——
///   代码里预置一条"演示 key"既无意义(无真 key)也不安全。
/// </summary>
public static class AiGatewayDbSeeder
{
    public static async Task MigrateAndSeedAsync(IServiceProvider services, IConfiguration config,
        ILogger logger)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AiGatewayDbContext>();

        await db.Database.MigrateAsync();

        // S03:凭据主密钥缺失即启动失败(fail-fast),不带病启动出存了也读不出的状态。
        var cipher = scope.ServiceProvider.GetRequiredService<YourInterview.BuildingBlocks.Security.CredentialCipher>();

        // S03 数据迁移:旧明文密钥改写为 v1: 密文。默认关闭,仅 Credentials:ReencryptOnStartup=true 时执行。
        // 真实库执行前必须先 pg_dump 备份并获得 Forrest 确认,见 docs/plans/2026-12-module-review/runbooks/credential-master-key.md
        if (config.GetValue<bool>("Credentials:ReencryptOnStartup"))
        {
            var report = await new YourInterview.Services.AiGateway.Infrastructure.Storage.CredentialReencryptionService(db, cipher)
                .RunAsync(CancellationToken.None);
            logger.LogWarning("凭据静态加密迁移完成:LLM {Llm} 行,搜索 {Search} 行,语音 {Speech} 行。请把 Credentials:ReencryptOnStartup 改回 false。",
                report.LlmKeysRewritten, report.SearchKeysRewritten, report.SpeechKeysRewritten);
        }

        logger.LogInformation("AiGateway 数据库就绪(仅建表,不写入任何种子数据)");
    }
}
