using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YourInterview.Services.Identity.Application.Auth;

namespace YourInterview.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// 既有账号邮箱验证回填(S05 迁移的数据部分)。
/// 默认关闭:只有配置 EmailVerification:BackfillExistingUsersBefore 为具体时间时才执行。
/// 只回填「创建于该时间之前」且仍未验证的账号 —— 因此即使开关忘了关,
/// 截止时间之后注册的未验证用户也绝不会被误标为已验证。重复执行无副作用(只改 NULL 行)。
/// 真实库:未经 Forrest 同意不得设置此项(见 docs/plans/2026-12-module-review/evidence/S05-live.md 与 PR 说明)。
/// </summary>
public static class EmailVerificationBackfill
{
    public static async Task<int> RunIfConfiguredAsync(IServiceProvider services, CancellationToken ct = default)
    {
        var cutoff = services.GetRequiredService<IOptions<EmailVerificationOptions>>().Value.BackfillExistingUsersBefore;
        if (cutoff is null) return 0;

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(EmailVerificationBackfill));

        var now = DateTimeOffset.UtcNow;
        var updated = await db.Users.IgnoreQueryFilters()
            .Where(u => u.EmailVerifiedAt == null && u.CreatedAt < cutoff.Value)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailVerifiedAt, now), ct);

        logger.LogWarning("邮箱验证回填完成:{Count} 个截止 {Cutoff:O} 前创建的既有账号标记为已验证", updated, cutoff.Value);
        return updated;
    }
}
