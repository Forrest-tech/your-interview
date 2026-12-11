using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.AiGateway.Infrastructure.Persistence;

namespace YourInterview.Services.AiGateway.Infrastructure.Storage;

/// <summary>一次改写的计数(只含数字,绝不含密钥内容)。</summary>
public sealed record CredentialReencryptionReport(int LlmKeysRewritten, int SearchKeysRewritten, int SpeechKeysRewritten)
{
    public int Total => LlmKeysRewritten + SearchKeysRewritten + SpeechKeysRewritten;
}

/// <summary>
/// 把仍是旧明文的密钥行改写成 v1: 密文(module-review 2026-12 · S03)。
///
/// 这是**数据迁移**:只在 <c>Credentials:ReencryptOnStartup=true</c> 时由启动流程执行一次
/// (默认关闭)。真实库上执行前必须先 pg_dump 备份,见 runbooks/credential-master-key.md。
///
/// 幂等:只处理"不带 vN: 前缀"的行,重复执行第二次改写 0 行。
/// 不改 UpdatedAt(用户不可见的迁移),日志只打计数。
/// </summary>
public sealed class CredentialReencryptionService(AiGatewayDbContext db, CredentialCipher cipher)
{
    public async Task<CredentialReencryptionReport> RunAsync(CancellationToken ct)
    {
        var llm = 0;
        foreach (var row in await db.AiSettings.ToListAsync(ct))
        {
            if (string.IsNullOrEmpty(row.ApiKey) || CredentialCipher.IsEncrypted(row.ApiKey)) continue;
            row.ReplaceStoredApiKey(cipher.Encrypt(row.ApiKey));
            llm++;
        }

        var search = 0;
        foreach (var row in await db.PrepSourceSettings.ToListAsync(ct))
        {
            if (string.IsNullOrEmpty(row.SearchApiKey) || CredentialCipher.IsEncrypted(row.SearchApiKey)) continue;
            row.ReplaceStoredSearchKey(cipher.Encrypt(row.SearchApiKey));
            search++;
        }

        var speech = 0;
        foreach (var row in await db.SpeechSettings.ToListAsync(ct))
        {
            if (string.IsNullOrEmpty(row.KeyCipher) || CredentialCipher.IsEncrypted(row.KeyCipher)) continue;
            row.ReplaceStoredKey(cipher.Encrypt(row.KeyCipher));
            speech++;
        }

        if (llm + search + speech > 0)
            await db.SaveChangesAsync(ct);

        return new CredentialReencryptionReport(llm, search, speech);
    }
}
