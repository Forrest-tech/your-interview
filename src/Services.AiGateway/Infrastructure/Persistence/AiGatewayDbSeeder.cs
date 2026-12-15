using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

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

        // S03 结构迁移(建 aigateway.speech_settings + 从 assessment 复制)。
        // 开关 Migrations:S03SpeechEnabled 只保护"有旧语音密钥要搬"的库:assessment.speech_settings 里有行、
        // 且开关关闭时,只迁到 S03 之前的版本。没有旧数据(全新安装)时直接建表,否则语音设置接口会一直 500。
        // 绝不因此回滚已记录的 S03(库里已有 S03 历史则照常全量迁移)。
        const string S03 = "20261210161707_S03_SpeechSettingsAndEncryption";
        const string BeforeS03 = "20261021211847_AddPrepSourceSettings";
        var s03Enabled = config.GetValue<bool>("Migrations:S03SpeechEnabled");
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var s03Active = s03Enabled || applied.Contains(S03) || !await HasLegacySpeechRowsAsync(db);
        if (s03Active)
        {
            await db.Database.MigrateAsync();
        }
        else
        {
            var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            await migrator.MigrateAsync(BeforeS03);
            logger.LogWarning("assessment.speech_settings 里还有旧语音密钥,而 Migrations:S03SpeechEnabled=false:" +
                "已跳过 speech_settings 建表与复制,语音设置暂不可用。备份数据库后打开开关,见 runbooks/credential-master-key.md。");
        }

        // S03:凭据主密钥缺失即启动失败(fail-fast),不带病启动出存了也读不出的状态。
        var cipher = scope.ServiceProvider.GetRequiredService<YourInterview.BuildingBlocks.Security.CredentialCipher>();

        // S03 数据迁移:旧明文密钥改写为 v1: 密文。默认关闭,仅 Credentials:ReencryptOnStartup=true 且 S03 结构已就绪时执行。
        // 真实库执行前必须先 pg_dump 备份并获得 Forrest 确认,见 docs/plans/2026-12-module-review/runbooks/credential-master-key.md
        if (s03Active && config.GetValue<bool>("Credentials:ReencryptOnStartup"))
        {
            var report = await new YourInterview.Services.AiGateway.Infrastructure.Storage.CredentialReencryptionService(db, cipher)
                .RunAsync(CancellationToken.None);
            logger.LogWarning("凭据静态加密迁移完成:LLM {Llm} 行,搜索 {Search} 行,语音 {Speech} 行。请把 Credentials:ReencryptOnStartup 改回 false。",
                report.LlmKeysRewritten, report.SearchKeysRewritten, report.SpeechKeysRewritten);
        }

        logger.LogInformation("AiGateway 数据库就绪(仅建表,不写入任何种子数据)");
    }

    /// <summary>旧表(assessment.speech_settings,同库)里是否还有需要搬迁的行。库或表不存在 = 没有。</summary>
    private static async Task<bool> HasLegacySpeechRowsAsync(AiGatewayDbContext db)
    {
        if (!await db.Database.CanConnectAsync()) return false;

        var tableExists = await db.Database
            .SqlQueryRaw<bool>("SELECT to_regclass('assessment.speech_settings') IS NOT NULL AS \"Value\"")
            .SingleAsync();
        if (!tableExists) return false;

        return await db.Database
            .SqlQueryRaw<bool>("SELECT EXISTS (SELECT 1 FROM assessment.speech_settings) AS \"Value\"")
            .SingleAsync();
    }
}
