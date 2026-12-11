using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Email;
using YourInterview.Services.Identity.Domain;

namespace YourInterview.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// Identity 服务的 DbContext(Clean Architecture 的 Infrastructure 层)。
/// 独立 schema:identity —— 对应"database-per-service"思路,服务间不共享表。
/// </summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public const string Schema = "identity";
    private const int MaxReasonLength = AdminContentGrant.MaxReasonLength;

    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AppRole> Roles => Set<AppRole>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<LogtoUserMapping> LogtoUserMappings => Set<LogtoUserMapping>();
    public DbSet<EmailVerificationToken> EmailVerificationTokens => Set<EmailVerificationToken>();
    public DbSet<EmailOutboxMessage> EmailOutbox => Set<EmailOutboxMessage>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<UserPurgeStatus> UserPurgeStatuses => Set<UserPurgeStatus>();
    public DbSet<AdminContentGrant> AdminContentGrants => Set<AdminContentGrant>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema(Schema);

        // S05:邮件出站表(BuildingBlocks 统一映射,表名 email_outbox)
        b.ApplyEmailOutbox();

        // S05:邮箱验证令牌(只存哈希,24 小时)
        b.Entity<EmailVerificationToken>(e =>
        {
            e.ToTable("email_verification_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
        });

        // S09:管理员内容查看授权(只存理由与时间,不存任何用户内容)
        b.Entity<AdminContentGrant>(e =>
        {
            e.ToTable("admin_content_grants");
            e.HasKey(x => x.Id);
            e.Property(x => x.Reason).HasMaxLength(MaxReasonLength).IsRequired();
            e.HasIndex(x => new { x.TargetUserId, x.IssuedAt });
        });

        // S06:忘记密码令牌(只存哈希,30 分钟,一次性)
        b.Entity<PasswordResetToken>(e =>
        {
            e.ToTable("password_reset_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.Property(x => x.RequestedIp).HasMaxLength(64);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
        });

        b.Entity<AppUser>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            // S08:清理中(Purging)的账号不占用邮箱,硬删后即彻底释放;待删除(PendingDeletion)仍占用。
            e.HasIndex(x => x.Email).IsUnique().HasFilter("\"Status\" <> 'Purging'");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(512).IsRequired();
            e.Property(x => x.AvatarUrl).HasMaxLength(1024);
            e.Property(x => x.SecurityStamp).HasMaxLength(64).IsRequired();
            e.Property(x => x.PreferredLanguage).HasMaxLength(16);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.ReminderEmailEnabled).HasDefaultValue(true);
            // 乐观并发:PostgreSQL 的 xmin 系统列,零额外字段成本
            e.UseXminAsConcurrencyToken();
            // S08:清理中(Purging)的账号对常规查询不可见;清理流程显式 IgnoreQueryFilters
            e.HasQueryFilter(x => !x.IsDeleted && x.Status != AccountStatus.Purging);
            e.HasMany(x => x.Roles).WithOne(r => r.User).HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Metadata.FindNavigation(nameof(AppUser.Roles))!.SetPropertyAccessMode(PropertyAccessMode.Field);
        });

        b.Entity<AppRole>(e =>
        {
            e.ToTable("roles");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Description).HasMaxLength(500);
            e.UseXminAsConcurrencyToken();
            e.HasQueryFilter(x => !x.IsDeleted);
            e.HasMany(x => x.Permissions).WithOne(p => p.Role).HasForeignKey(p => p.RoleId).OnDelete(DeleteBehavior.Cascade);
            e.Metadata.FindNavigation(nameof(AppRole.Permissions))!.SetPropertyAccessMode(PropertyAccessMode.Field);
        });

        b.Entity<UserRole>(e =>
        {
            e.ToTable("user_roles");
            e.HasKey(x => new { x.UserId, x.RoleId });
            e.HasOne(x => x.User).WithMany(x => x.Roles).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RolePermission>(e =>
        {
            e.ToTable("role_permissions");
            e.HasKey(x => new { x.RoleId, x.Permission });
            e.Property(x => x.Permission).HasMaxLength(100);
        });

        b.Entity<RefreshToken>(e =>
        {
            e.ToTable("refresh_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.Property(x => x.Device).HasMaxLength(256);
            e.Property(x => x.CreatedByIp).HasMaxLength(64);
            e.Property(x => x.RevokedReason).HasMaxLength(200);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_logs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Action).HasMaxLength(100).IsRequired();
            e.Property(x => x.Resource).HasMaxLength(100).IsRequired();
            e.Property(x => x.ResourceId).HasMaxLength(128);
            e.Property(x => x.Detail).HasMaxLength(2000);
            e.Property(x => x.IpAddress).HasMaxLength(64);
            e.Property(x => x.UserAgent).HasMaxLength(512);
            e.HasIndex(x => new { x.UserId, x.OccurredAt });
            e.HasIndex(x => x.OccurredAt);
        });

        // S08:各服务账号清理进度(主键 UserId + Service)
        b.Entity<UserPurgeStatus>(e =>
        {
            e.ToTable("user_purge_status");
            e.HasKey(x => new { x.UserId, x.Service });
            e.Property(x => x.Service).HasMaxLength(32).IsRequired();
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.ConfirmedAt);
        });

        // 票241:Guid ↔ Logto ID 迁移映射表 + 审批门镜像(identity schema,单数表名)。
        b.Entity<LogtoUserMapping>(e =>
        {
            e.ToTable("logto_user_mapping");
            e.HasKey(x => x.LogtoUserId);
            e.Property(x => x.LogtoUserId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.Property(x => x.Approval).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.LegacyUserId).IsUnique();
        });
    }
}
