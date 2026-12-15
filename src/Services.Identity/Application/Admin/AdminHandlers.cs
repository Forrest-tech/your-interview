using YourInterview.BuildingBlocks.Security;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Identity.Application.Account;
using YourInterview.Services.Identity.Application.Logto;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.SharedContracts.Security;
using YourInterview.BuildingBlocks.Localization;
using YourInterview.Services.Identity.Localization;

namespace YourInterview.Services.Identity.Application.Admin;

// ============================ 契约 ============================

/// <summary>
/// 用户列表项。
/// ★ M2.4:补 LockedUntil —— 管理员得先看见"谁被锁了",才谈得上解锁;
///   之前统计里有 lockedAccounts,列表里却没有,管理员只能干瞪眼。
/// </summary>
public sealed record AdminUserListItem(
    Guid Id, string Email, string DisplayName, bool IsActive, bool MustChangePassword,
    DateTimeOffset? LastLoginAt, DateTimeOffset CreatedAt, string[] Roles, string? AvatarUrl,
    DateTimeOffset? LockedUntil,
    uint Version = 0, // 票101 Version:行 xmin
    string AccountStatus = "Active"); // S08:Active / PendingDeletion / Purging

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

public sealed record AdminUserQuery(string? Search, string? Role, bool? IsActive, int Page = 1, int PageSize = 20)
    : IRequest<Result<PagedResult<AdminUserListItem>>>;

public sealed record AdminCreateUserCommand(string Email, string DisplayName, string Password, string[] Roles)
    : IRequest<Result<Guid>>;

/// <summary>
/// 票241:回滚重导命令 —— 把 Logto-only 用户按映射表 Guid 在旧库重建。
/// Guid 由调用方(回滚脚本/管理端)按映射行原样传入,本 handler 绝不重 mint。
/// </summary>
public sealed record AdminImportLogtoUserCommand(Guid LegacyUserId, string LogtoUserId, string Email, string DisplayName,
    bool LogtoSuspended, string? LogtoApproval)
    : IRequest<Result<Guid>>
{
    /// <summary>
    /// 票241 round-13 回滚映射:只有 approved/migrated 且未停用才导为启用;
    /// pending 或已停用一律导为停用(回滚后管理员再按正常流程批准/解封,
    /// 绝不能把待审批或已停用的 Logto 用户导成启用账号)。
    /// </summary>
    public static bool MapIsActive(string? approval, bool suspended) =>
        !suspended && approval is "approved" or "migrated";
}

public sealed record AdminUpdateUserCommand(Guid UserId, string DisplayName, bool IsActive, bool RequirePasswordChange, string[] Roles, uint? Version = null)
    : IRequest<Result>; // 票101 Version:读时 xmin

public sealed record AdminResetPasswordCommand(Guid UserId, string NewPassword) : IRequest<Result>;

/// <summary>M2.4:连续登录失败锁定的账号,管理员人工解锁。</summary>
public sealed record AdminUnlockUserCommand(Guid UserId) : IRequest<Result>;

public sealed record AdminDeleteUserCommand(Guid UserId, uint? Version = null) : IRequest<Result<DateTimeOffset>>; // 票111段3:If-Match 钉版

public sealed record RoleListItem(Guid Id, string Name, string? Description, bool IsSystemRole, string[] Permissions, int UserCount, uint Version = 0); // 票101 Version:行 xmin

public sealed record AdminRolesQuery : IRequest<Result<IReadOnlyList<RoleListItem>>>;

public sealed record AdminUpsertRoleCommand(Guid? RoleId, string Name, string? Description, string[] Permissions, uint? Version = null)
    : IRequest<Result<Guid>>; // 票101 Version:编辑既有角色时回传读时 xmin

public sealed record AdminDeleteRoleCommand(Guid RoleId, uint? Version = null) : IRequest<Result>; // 票111段3:If-Match 钉版

public sealed record PermissionCatalogItem(string Key, string Resource, string Action, string Description);

public sealed record AdminPermissionCatalogQuery : IRequest<Result<IReadOnlyList<PermissionCatalogItem>>>;

public sealed record AuditLogItem(Guid Id, Guid? UserId, string? UserEmail, string Action, string Resource,
    string? ResourceId, string? Detail, string? IpAddress, bool Success, DateTimeOffset OccurredAt);

public sealed record AdminAuditLogQuery(string? Action, Guid? UserId, DateTimeOffset? From, DateTimeOffset? To,
    int Page = 1, int PageSize = 50) : IRequest<Result<PagedResult<AuditLogItem>>>;

public sealed record AdminStatsQuery : IRequest<Result<AdminStats>>;

public sealed record AdminStats(
    int TotalUsers, int ActiveUsers, int NewUsersLast7Days, int TotalRoles, int TotalAuditEvents,
    int FailedLoginsLast24h, int LockedAccounts, IReadOnlyList<DailyCount> SignupsTrend,
    int PendingDeletion = 0, int Purging = 0, int PurgeFailures = 0,
    int ContentGrantsLast24h = 0); // S09:24h 内签发的内容查看授权
// S08:宽限期 / 清理中 / 某服务超过重试上限未确认

public sealed record DailyCount(DateOnly Date, int Count);

// ============================ 校验 ============================

public sealed class AdminCreateUserCommandValidator : AbstractValidator<AdminCreateUserCommand>
{
    public AdminCreateUserCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(12)
            .Matches("[A-Z]").Matches("[a-z]").Matches("[0-9]").Matches("[^a-zA-Z0-9]");
        RuleFor(x => x.Roles).NotEmpty().WithMessage(_ => IdentityMessages.Get("identity.validation.rolesRequired"));
    }
}

public sealed class AdminUpsertRoleCommandValidator : AbstractValidator<AdminUpsertRoleCommand>
{
    public AdminUpsertRoleCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Permissions).NotNull();
        RuleForEach(x => x.Permissions).Must(p => Permissions.All.Contains(p))
            .WithMessage(_ => IdentityMessages.Get("identity.validation.unknownPermissions"));
    }
}

// ============================ 特权操作辅助(M2.4) ============================

/// <summary>
/// 显式写一条"管理员操作"审计。
///
/// 为什么不能只靠 AuditSaveChangesInterceptor:
/// 拦截器只知道"哪个实体的哪些字段变了",写出来是
/// `appuser.updated / fields: IsActive, SecurityStamp` ——
/// 合规审计(SOC2 / PIPEDA)要回答的是"**谁**在什么时候把**谁**停用了",
/// 这种语义只有动作发起处知道。所以特权动作必须自己补一条可读记录。
/// </summary>
internal static class AdminAudit
{
    public static void Write(IdentityDbContext db, ICurrentUser currentUser, string action,
        string resource, string? resourceId, string? detail) =>
        db.AuditLogs.Add(new AuditLog(currentUser.UserId, action, resource, resourceId, detail,
            currentUser.IpAddress, currentUser.UserAgent, true));
}

/// <summary>管理员自我保护:防止把系统里最后一个可用的管理员弄没了(M2.4)。</summary>
internal static class AdminGuard
{
    /// <summary>角色名归一化:去空白、去空、去重。手输/前端多选都可能带空格或重复。</summary>
    public static string[] NormalizeRoles(IEnumerable<string> roles) =>
        roles.Select(r => r?.Trim() ?? string.Empty)
             .Where(r => r.Length > 0)
             .Distinct(StringComparer.Ordinal)
             .ToArray();

    /// <summary>当前处于"启用"状态的 Admin 角色用户数量。</summary>
    public static async Task<int> ActiveAdminCountAsync(IdentityDbContext db, CancellationToken ct)
    {
        var adminRoleId = await AdminRoleIdAsync(db, ct);
        if (adminRoleId is null) return 0;

        var ids = await db.UserRoles.AsNoTracking()
            .Where(ur => ur.RoleId == adminRoleId.Value).Select(ur => ur.UserId).ToListAsync(ct);

        // db.Users 带 !IsDeleted 查询过滤器,这里只需再判 IsActive
        return await db.Users.CountAsync(u => u.IsActive && ids.Contains(u.Id), ct);
    }

    public static async Task<Guid?> AdminRoleIdAsync(IdentityDbContext db, CancellationToken ct) =>
        await db.Roles.AsNoTracking().Where(r => r.Name == Roles.Admin).Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync(ct);
}

// ============================ 处理器 ============================

public sealed class AdminUserQueryHandler(IdentityDbContext db)
    : IRequestHandler<AdminUserQuery, Result<PagedResult<AdminUserListItem>>>
{
    public async Task<Result<PagedResult<AdminUserListItem>>> Handle(AdminUserQuery request, CancellationToken ct)
    {
        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 200);

        var q = db.Users.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var s = request.Search.Trim().ToLowerInvariant();
            q = q.Where(u => u.Email.Contains(s) || u.DisplayName.ToLower().Contains(s));
        }
        if (request.IsActive.HasValue) q = q.Where(u => u.IsActive == request.IsActive.Value);

        if (!string.IsNullOrWhiteSpace(request.Role))
        {
            var roleName = request.Role;
            q = q.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id
                && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == roleName)));
        }

        var total = await q.CountAsync(ct);

        var users = await q.OrderByDescending(u => u.CreatedAt)
            .Skip((page - 1) * size).Take(size)
            .Select(u => new
            {
                u.Id, u.Email, u.DisplayName, u.IsActive, u.MustChangePassword,
                u.LastLoginAt, u.CreatedAt, u.AvatarUrl, u.LockedUntil,
                Status = u.Status,
                Xmin = EF.Property<uint>(u, "xmin"), // 票101
                Roles = (from ur in db.UserRoles
                         join r in db.Roles on ur.RoleId equals r.Id
                         where ur.UserId == u.Id
                         select r.Name).ToArray()
            })
            .ToListAsync(ct);

        var items = users.Select(u => new AdminUserListItem(
            u.Id, u.Email, u.DisplayName, u.IsActive, u.MustChangePassword,
            u.LastLoginAt, u.CreatedAt, u.Roles, u.AvatarUrl, u.LockedUntil, u.Xmin, u.Status.ToString())).ToList();

        return Result.Success(new PagedResult<AdminUserListItem>(items, total, page, size));
    }
}

public sealed class AdminCreateUserCommandHandler(
    IdentityDbContext db, IPasswordHasher hasher, ICurrentUser currentUser,
    IOptions<LegacyAuthOptions> legacyAuth)
    : IRequestHandler<AdminCreateUserCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(AdminCreateUserCommand request, CancellationToken ct)
    {
        // 票241 round-10 灰度期建号封口:灰度期起点(LegacyRegistrationEnabled=false)
        // 之后,旧管理端不再新建账号 —— 否则会出现“迁移快照之后、Logto 之外”的
        // 账号,既不在映射表里、又不走审批流。新增一律走 Logto 审批流。
        // 回滚时开关翻回 true,旧端建号随之恢复(与回滚语义一致)。
        if (!legacyAuth.Value.LegacyRegistrationEnabled)
            return Result.Failure<Guid>(Error.Conflict("Admin.LegacyCreationClosed",
                IdentityMessages.Get("identity.admin.legacyCreationClosed")));
        var email = AppUser.Normalize(request.Email);
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            return Result.Failure<Guid>(Error.Conflict("Auth.EmailTaken", IdentityMessages.Get("identity.admin.emailExists")));

        // ★ M2.4:角色名写错要报 400,而不是悄悄忽略。
        //   之前传一个不存在的角色名会静默建出"零角色"账号 ——
        //   管理员以为建好了,用户登录后处处 403,还得反过来查为什么。
        var wanted = AdminGuard.NormalizeRoles(request.Roles);
        var validRoles = await db.Roles.Where(r => wanted.Contains(r.Name)).ToListAsync(ct);
        if (validRoles.Count != wanted.Length)
            return Result.Failure<Guid>(Error.Validation("Role.NotFound",
                IdentityMessages.Get("identity.admin.rolesNotFound", string.Join(", ", wanted.Except(validRoles.Select(r => r.Name))))));
        if (validRoles.Count == 0)
            return Result.Failure<Guid>(Error.Validation("Role.NotFound", IdentityMessages.Get("identity.validation.rolesRequired")));

        var user = new AppUser(email, request.DisplayName, hasher.Hash(request.Password));
        user.RequirePasswordChange(); // 管理员代建的账号,首次登录必须改密
        // S05:管理员代建视为已验证(否则无法登录且没有验证邮件可点)。待 Forrest 确认此口径。
        user.MarkEmailVerified(DateTimeOffset.UtcNow);
        foreach (var r in validRoles) user.AssignRole(r.Id);

        db.Users.Add(user);
        AdminAudit.Write(db, currentUser, "admin.user.created", "AppUser", user.Id.ToString(),
            $"email: {email}; roles: {string.Join(", ", validRoles.Select(r => r.Name))}");

        await db.SaveChangesAsync(ct);
        return Result.Success(user.Id);
    }
}

/// <summary>
/// 票241:回滚重导 —— Logto-only 用户按映射表 Guid 重建旧账号。
///   · Guid 精确复用(绝不重 mint):灰度期业务数据按此 Guid 记账,重 mint 即孤儿数据;
///   · 密码无法重导(Logto 不暴露哈希):置不可登录随机哈希 + MustChangePassword,
///     管理员用已有重置端点发临时密码、运维侧通知用户(不新建密码端点);
///   · 角色为空:管理员在旧管理端按正常流程补授(回滚后旧管理端即恢复全部职能);
///   · 启用态按 Logto 现态映射(MapIsActive):pending/已停用 → 停用,只有
///     approved/migrated 且未停用才启用;
///   · 镜像行若已存在(门写过)则不动,若缺失则补一行 approval=migrated ——
///     停用态随后由扫表 Pass 3 按 Logto 现态纠正,本处不猜。
/// </summary>
public sealed class AdminImportLogtoUserCommandHandler(
    IdentityDbContext db, IPasswordHasher hasher, ICurrentUser currentUser)
    : IRequestHandler<AdminImportLogtoUserCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(AdminImportLogtoUserCommand request, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(u => u.Id == request.LegacyUserId, ct))
            return Result.Failure<Guid>(Error.Conflict("Auth.IdTaken", IdentityMessages.Get("identity.admin.idTaken")));
        var email = AppUser.Normalize(request.Email);
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            return Result.Failure<Guid>(Error.Conflict("Auth.EmailTaken", IdentityMessages.Get("identity.admin.emailExists")));

        var user = new AppUser(request.LegacyUserId, email, request.DisplayName,
            hasher.Hash(Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")));
        user.MarkPasswordUnknown();
        user.RequirePasswordChange();
        user.MarkEmailVerified(DateTimeOffset.UtcNow); // S05:Logto 侧已完成邮箱验证,导入即视为已验证
        // round-13:按 Logto 现态定旧侧启用态(pending/已停用 → 停用,见 MapIsActive)。
        if (!AdminImportLogtoUserCommand.MapIsActive(request.LogtoApproval, request.LogtoSuspended))
            user.Deactivate();
        db.Users.Add(user);

        // 镜像行:门在灰度期一般已写过(只补缺失);LogtoUserId 必须来自回滚导出文件里的真值,
        // 绝不能填空占位 —— 空主键行会在扫表存在检查里被误判为已删。
        var existingMirror = await db.LogtoUserMappings
            .FirstOrDefaultAsync(m => m.LegacyUserId == request.LegacyUserId, ct);
        if (existingMirror is null)
        {
            if (await db.LogtoUserMappings.AnyAsync(m => m.LogtoUserId == request.LogtoUserId, ct))
                return Result.Failure<Guid>(Error.Conflict("Auth.LogtoIdTaken", IdentityMessages.Get("identity.admin.logtoIdTaken")));
            db.LogtoUserMappings.Add(new LogtoUserMapping(
                request.LogtoUserId, request.LegacyUserId, email, "migrated", false));
        }

        AdminAudit.Write(db, currentUser, "admin.user.logto-imported", "AppUser",
            user.Id.ToString(), $"email: {email}; rollback re-import under mapping Guid");
        await db.SaveChangesAsync(ct);
        return Result.Success(user.Id);
    }
}

public sealed class AdminUpdateUserCommandHandler(
    IdentityDbContext db,
    ICurrentUser currentUser,
    ILogtoManagementClient logto,
    IOptions<LogtoManagementOptions> logtoOptions)
    : IRequestHandler<AdminUpdateUserCommand, Result>
{
    public async Task<Result> Handle(AdminUpdateUserCommand request, CancellationToken ct)
    {
        // ⚠️ 必须带 Roles:ReplaceRoles 的幂等判断(Any(RoleId==))读的是聚合内的
        // _roles 集合 —— 不 Include 就是空集,已有角色关系会被当新关系重复 INSERT,
        // 撞 user_roles 主键 500(M2.2 修复;与 M1.5 Jobs/Interviews 的子实体问题同类,
        // 但方向相反:那边是"该 Added 被当 Modified",这边是"该跳过被当新增")。
        var user = await db.Users.Include(u => u.Roles)
            .FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure(IdentityMessages.UserNotFound());

        // 票241 round-3/4/5 + round-15(3):已映射用户的启用/停用走双写,不是拒绝。
        // round-9 的拒绝规则只覆盖 delete / reset-password / unlock 三个端点,停用
        // 从未被决定为拒绝 —— 旧管理端仍是合法停用入口,但必须与 Logto 同步,
        // 否则两边一分叉,用户就半停用(门按镜像拒绝、旧 token 按旧侧放行)。
        // 顺序是关键:全部守卫通过后,先调 Logto,成功才改旧侧;Logto 失败 →
        // 旧侧绝不提交 + 明示错误 + 失败审计行(审计单独 SaveChanges,只存审计行)。
        // 角色/显示名编辑不在此列(不翻转 IsActive 就不触 Logto)。
        var mapping = request.IsActive != user.IsActive
            ? await db.LogtoUserMappings.FirstOrDefaultAsync(m => m.LegacyUserId == user.Id, ct)
            : null;

        ConcurrencyPin.Pin(db, user, request.Version); // 票101:旧版本保存 → 409

        var isSelf = currentUser.UserId == request.UserId;

        // ★ M2.4 防自锁:管理员停用自己 / 摘掉自己的 Admin 角色,会当场失去管理后台入口,
        //   只能靠改库救回来。Azure AD、AWS IAM、Keycloak 都把这条挡在 API 层。
        if (isSelf && !request.IsActive)
            return Result.Failure(Error.Conflict("Admin.SelfDeactivate", IdentityMessages.Get("identity.admin.selfDeactivate")));

        var wanted = AdminGuard.NormalizeRoles(request.Roles);
        var roles = await db.Roles.Where(r => wanted.Contains(r.Name)).ToListAsync(ct);
        if (roles.Count != wanted.Length)
            return Result.Failure(Error.Validation("Role.NotFound",
                IdentityMessages.Get("identity.admin.rolesNotFound", string.Join(", ", wanted.Except(roles.Select(r => r.Name))))));

        var adminRoleId = await AdminGuard.AdminRoleIdAsync(db, ct);
        var hadAdmin = adminRoleId is not null && user.Roles.Any(ur => ur.RoleId == adminRoleId.Value);
        var willHaveAdmin = roles.Any(r => r.Name == Roles.Admin);

        if (isSelf && hadAdmin && !willHaveAdmin)
            return Result.Failure(Error.Conflict("Admin.SelfDemote", IdentityMessages.Get("identity.admin.selfDemote")));

        // ★ 最后一个管理员保护:把唯一的 Admin 降级或停用,系统从此没人进得了管理后台。
        if (hadAdmin && (!willHaveAdmin || !request.IsActive)
            && await AdminGuard.ActiveAdminCountAsync(db, ct) <= 1)
            return Result.Failure(Error.Conflict("Admin.LastAdmin", IdentityMessages.Get("identity.admin.lastAdmin")));

        // 双写第一步(Logto 先行,旧侧后行):守卫已全部通过,此时 Logto 失败
        // 仍可干净回滚 —— 旧侧实体尚未改动,只要不 SaveChanges 就等于没提交。
        if (mapping is not null)
        {
            if (!logtoOptions.Value.ManagementConfigured)
            {
                AdminAudit.Write(db, currentUser, "admin.user.logto-sync-failed", "AppUser",
                    user.Id.ToString(), $"target: {user.Email}; active: {request.IsActive}; " +
                    "reason: Logto Management 未配置,双写无法执行,旧侧未提交");
                await db.SaveChangesAsync(ct); // 只存审计行,用户行未改动
                return Result.Failure(Error.Conflict("Admin.LogtoNotConfigured",
                    IdentityMessages.Get("identity.admin.logtoNotConfigured")));
            }
            try
            {
                await logto.SuspendUserAsync(mapping.LogtoUserId, !request.IsActive, ct);
            }
            catch (Exception ex)
            {
                AdminAudit.Write(db, currentUser, "admin.user.logto-sync-failed", "AppUser",
                    user.Id.ToString(), $"target: {user.Email}; active: {request.IsActive}; " +
                    $"reason: {ex.GetType().Name}: {ex.Message}");
                await db.SaveChangesAsync(ct); // 只存审计行,用户行未改动
                return Result.Failure(Error.Conflict("Admin.LogtoSyncFailed",
                    IdentityMessages.Get("identity.admin.logtoSyncFailed", ex.Message)));
            }
        }

        user.Rename(request.DisplayName);

        if (request.IsActive && !user.IsActive) user.Activate();
        if (!request.IsActive && user.IsActive) user.Deactivate();

        if (request.RequirePasswordChange) user.RequirePasswordChange();
        else user.ClearPasswordChangeRequirement();   // 开关语义:关掉=解除(M2.2)

        user.ReplaceRoles(roles.Select(r => r.Id));

        if (mapping is not null)
            // 批准标记不动(停用/启用不改批准态);SuspendedByGate=false —— 这是管理员
            // 动作,不是门/扫表的动作;LastEventAt 传 null 由 Sync 保留原水位,随后到达的
            // 本次停用事件自带更新的 updatedAt,水位守卫放行且结果一致(幂等)。
            mapping.Sync(mapping.Approval, !request.IsActive, suspendedByGate: false, lastEventAt: null);

        AdminAudit.Write(db, currentUser, "admin.user.updated", "AppUser", user.Id.ToString(),
            $"target: {user.Email}; active: {request.IsActive}; " +
            $"requirePasswordChange: {request.RequirePasswordChange}; roles: {string.Join(", ", wanted)}" +
            (mapping is not null ? "; logto synced" : string.Empty));

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // 票101:乐观并发冲突必须原样抛出(控制器据此回 409),绝不能被下面的
            // 通用补偿吞成 Failure —— 否则旧版本保存会静默变成“失败”而非 409。
            throw;
        }
        catch (Exception)
        {
            // 旧侧提交恰好失败、Logto 已改:尽力补偿性反向调用,把 Logto 侧推回原态,
            // 再明示错误;残差仍有 §6.3 Pass 3/4 在 15 分钟内对账纠正并审计。
            if (mapping is not null)
            {
                try { await logto.SuspendUserAsync(mapping.LogtoUserId, request.IsActive, ct); }
                catch { /* 补偿失败也只能明示错误,扫表兜底 */ }
            }
            return Result.Failure(Error.Conflict("Admin.SaveFailed",
                IdentityMessages.Get("identity.admin.saveFailed")));
        }
        return Result.Success();
    }
}

public sealed class AdminResetPasswordCommandHandler(
    IdentityDbContext db, IPasswordHasher hasher, ICurrentUser currentUser)
    : IRequestHandler<AdminResetPasswordCommand, Result>
{
    public async Task<Result> Handle(AdminResetPasswordCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure(IdentityMessages.UserNotFound());

        // 票241 round-9:已映射用户的密码只在 Logto 侧有效,旧端重置改不到登录密码,
        // 静默成功会误导管理员 —— 一律拒绝,走 /api/admin/logto/users/{id}/reset-password。
        if (await db.LogtoUserMappings.AnyAsync(m => m.LegacyUserId == user.Id, ct))
            return Result.Failure(Error.Conflict("Admin.MappedUser",
                IdentityMessages.Get("identity.admin.mappedUserResetPassword")));

        user.ChangePassword(hasher.Hash(request.NewPassword));
        user.RequirePasswordChange();

        var tokens = await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in tokens) t.Revoke("管理员重置了密码");

        AdminAudit.Write(db, currentUser, "admin.user.password_reset", "AppUser", user.Id.ToString(),
            $"target: {user.Email}");

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>M2.4:解锁因连续登录失败被锁的账号。</summary>
public sealed class AdminUnlockUserCommandHandler(IdentityDbContext db, ICurrentUser currentUser)
    : IRequestHandler<AdminUnlockUserCommand, Result>
{
    public async Task<Result> Handle(AdminUnlockUserCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure(IdentityMessages.UserNotFound());

        // 票241 round-10:解锁的映射块与删除/重置同规则 —— 已映射用户的旧侧解锁
        // 不再是 policy fallback,一律拒绝(走 Logto 管理端 unlock / Console 解封)。
        if (await db.LogtoUserMappings.AnyAsync(m => m.LegacyUserId == user.Id, ct))
            return Result.Failure(Error.Conflict("Admin.MappedUser",
                IdentityMessages.Get("identity.admin.mappedUserUnlock")));

        user.Unlock();

        AdminAudit.Write(db, currentUser, "admin.user.unlocked", "AppUser", user.Id.ToString(),
            $"target: {user.Email}");

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class AdminDeleteUserCommandHandler(
    IdentityDbContext db,
    ICurrentUser currentUser,
    AccountDeletionMailer mailer,
    IOptions<AccountDeletionOptions> options,
    TimeProvider clock)
    : IRequestHandler<AdminDeleteUserCommand, Result<DateTimeOffset>>
{
    public async Task<Result<DateTimeOffset>> Handle(AdminDeleteUserCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null) return Result.Failure<DateTimeOffset>(IdentityMessages.UserNotFound());

        // 票241 round-9:已映射用户不在旧管理端删除(Logto Console/Management API 专管)。
        if (await db.LogtoUserMappings.AnyAsync(m => m.LegacyUserId == user.Id, ct))
            return Result.Failure<DateTimeOffset>(Error.Conflict("Admin.MappedUser",
                IdentityMessages.Get("identity.admin.mappedUserDelete")));

        if (currentUser.UserId == request.UserId)
            return Result.Failure<DateTimeOffset>(Error.Conflict("Admin.SelfDelete", IdentityMessages.Get("identity.admin.selfDelete")));

        var adminRoleId = await AdminGuard.AdminRoleIdAsync(db, ct);
        if (adminRoleId is not null
            && await db.UserRoles.AnyAsync(ur => ur.UserId == user.Id && ur.RoleId == adminRoleId.Value, ct)
            && await AdminGuard.ActiveAdminCountAsync(db, ct) <= 1)
            return Result.Failure<DateTimeOffset>(Error.Conflict("Admin.LastAdmin", IdentityMessages.Get("identity.admin.lastAdmin")));

        if (user.Status == AccountStatus.PendingDeletion)
            return Result.Failure<DateTimeOffset>(Error.Conflict("Account.AlreadyScheduled", IdentityMessages.Get("identity.account.alreadyScheduled")));
        if (user.Status == AccountStatus.Purging)
            return Result.Failure<DateTimeOffset>(Error.Conflict("Account.Purging", IdentityMessages.Get("identity.account.purging")));

        ConcurrencyPin.Pin(db, user, request.Version);

        // S08:与自助删除同一路径(宽限期 30 天、撤销令牌、邮件、审计 admin.user.deletion_scheduled)
        var now = clock.GetUtcNow();
        var scheduledFor = AccountDeletionFlow.Schedule(db, user, now, options.Value, mailer, currentUser, adminInitiated: true);

        await db.SaveChangesAsync(ct);
        return Result.Success(scheduledFor);
    }
}

public sealed class AdminRolesQueryHandler(IdentityDbContext db)
    : IRequestHandler<AdminRolesQuery, Result<IReadOnlyList<RoleListItem>>>
{
    public async Task<Result<IReadOnlyList<RoleListItem>>> Handle(AdminRolesQuery request, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking()
            .Select(r => new RoleListItem(
                r.Id, r.Name, r.Description, r.IsSystemRole,
                db.RolePermissions.Where(p => p.RoleId == r.Id).Select(p => p.Permission).ToArray(),
                db.UserRoles.Count(ur => ur.RoleId == r.Id),
                EF.Property<uint>(r, "xmin"))) // 票101
            .ToListAsync(ct);

        return Result.Success<IReadOnlyList<RoleListItem>>(roles);
    }
}

public sealed class AdminUpsertRoleCommandHandler(IdentityDbContext db, ICurrentUser currentUser)
    : IRequestHandler<AdminUpsertRoleCommand, Result<Guid>>
{
    // 角色名不区分大小写唯一(「Editor」与「editor」不能并存)
    private Task<bool> NameTakenAsync(string name, Guid? exceptId, CancellationToken ct)
    {
        var lowered = name.Trim().ToLower();
        return db.Roles.AnyAsync(r => r.Name.ToLower() == lowered && r.Id != exceptId, ct);
    }

    public async Task<Result<Guid>> Handle(AdminUpsertRoleCommand request, CancellationToken ct)
    {
        AppRole role;
        var isNew = !request.RoleId.HasValue;

        if (request.RoleId.HasValue)
        {
            var found = await db.Roles.Include(r => r.Permissions)
                .FirstOrDefaultAsync(r => r.Id == request.RoleId.Value, ct);
            if (found is null) return Result.Failure<Guid>(IdentityMessages.RoleNotFound());
            // S09:系统角色只读(权限在代码里定义);自定义角色照常可改
            if (found.IsSystemRole)
                return Result.Failure<Guid>(Error.Validation("admin.systemRoleReadOnly",
                    IdentityMessages.Get("identity.role.systemReadOnly")));
            role = found;
            ConcurrencyPin.Pin(db, role, request.Version); // 票101:旧版本保存 → 409
            if (await NameTakenAsync(request.Name, role.Id, ct))
                return Result.Failure<Guid>(Error.Conflict("Role.Exists", IdentityMessages.Get("identity.role.exists")));

            if (role.IsSystemRole && role.Name != request.Name)
                return Result.Failure<Guid>(Error.Conflict("Role.System", IdentityMessages.Get("identity.role.systemRename")));

            if (role.Name == Roles.Admin && !request.Permissions.Contains(Permissions.AdminUsersWrite))
                return Result.Failure<Guid>(Error.Conflict("Role.AdminLock", IdentityMessages.Get("identity.role.adminLock")));

            // ★ M2.4:别把自己脚下的梯子抽掉 ——
            //   管理员改掉"自己所属角色"的用户/审计权限,保存完立刻进不去管理后台。
            if (currentUser.UserId is { } me
                && await db.UserRoles.AnyAsync(ur => ur.UserId == me && ur.RoleId == role.Id, ct))
            {
                var lost = new[] { Permissions.AdminUsersRead, Permissions.AdminAuditRead }
                    .Where(p => role.Permissions.Any(rp => rp.Permission == p) && !request.Permissions.Contains(p))
                    .ToArray();
                if (lost.Length > 0)
                    return Result.Failure<Guid>(Error.Conflict("Role.SelfLockout",
                        IdentityMessages.Get("identity.role.selfLockout", string.Join(", ", lost))));
            }
        }
        else
        {
            if (await NameTakenAsync(request.Name, null, ct))
                return Result.Failure<Guid>(Error.Conflict("Role.Exists", IdentityMessages.Get("identity.role.exists")));

            role = new AppRole(request.Name, request.Description);
            db.Roles.Add(role);
        }

        // 系统角色名字锁死但描述可维护;自定义角色整体改名 + 改描述
        if (role.IsSystemRole) role.SetDescription(request.Description);
        else role.Rename(request.Name, request.Description);

        role.SetPermissions(request.Permissions);

        AdminAudit.Write(db, currentUser, isNew ? "admin.role.created" : "admin.role.updated",
            "AppRole", role.Id.ToString(),
            $"name: {role.Name}; permissions: {string.Join(", ", request.Permissions)}");

        await db.SaveChangesAsync(ct);
        return Result.Success(role.Id);
    }
}

public sealed class AdminDeleteRoleCommandHandler(IdentityDbContext db, ICurrentUser currentUser)
    : IRequestHandler<AdminDeleteRoleCommand, Result>
{
    public async Task<Result> Handle(AdminDeleteRoleCommand request, CancellationToken ct)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == request.RoleId, ct);
        if (role is null) return Result.Failure(IdentityMessages.RoleNotFound());
        if (role.IsSystemRole)
            return Result.Failure(Error.Validation("admin.systemRoleReadOnly", IdentityMessages.Get("identity.role.systemReadOnlyDelete")));

        if (await db.UserRoles.AnyAsync(ur => ur.RoleId == role.Id, ct))
            return Result.Failure(Error.Conflict("Role.InUse", IdentityMessages.Get("identity.role.inUse")));

        ConcurrencyPin.Pin(db, role, request.Version);
        role.MarkDeleted();

        AdminAudit.Write(db, currentUser, "admin.role.deleted", "AppRole", role.Id.ToString(),
            $"name: {role.Name}");

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class AdminPermissionCatalogQueryHandler : IRequestHandler<AdminPermissionCatalogQuery, Result<IReadOnlyList<PermissionCatalogItem>>>
{
    // S29:描述与动作词按请求语言取自 Messages*.resx(identity.permission.<权限点>);
    // 没有描述键的权限点(内部/服务权限)仍回退为权限点本身。
    private const string DescriptionPrefix = "identity.permission.";

    public Task<Result<IReadOnlyList<PermissionCatalogItem>>> Handle(AdminPermissionCatalogQuery request, CancellationToken ct)
    {
        var language = RequestLanguage.Value;
        var manage = IdentityMessages.Resolve(DescriptionPrefix + "action.write", language);
        var view = IdentityMessages.Resolve(DescriptionPrefix + "action.read", language);
        var items = Permissions.All.Select(p =>
        {
            var parts = p.Split('.', 2);
            var resource = parts[0];
            var action = parts.Length > 1 ? parts[1].Replace("write", manage).Replace("read", view) : "";
            var description = IdentityMessages.Lookup(DescriptionPrefix + p, language)
                ?? IdentityMessages.Lookup(DescriptionPrefix + p, MessageCatalog.English)
                ?? p;
            return new PermissionCatalogItem(p, resource, action, description);
        }).ToList();

        return Task.FromResult(Result.Success<IReadOnlyList<PermissionCatalogItem>>(items));
    }
}

public sealed class AdminAuditLogQueryHandler(IdentityDbContext db)
    : IRequestHandler<AdminAuditLogQuery, Result<PagedResult<AuditLogItem>>>
{
    public async Task<Result<PagedResult<AuditLogItem>>> Handle(AdminAuditLogQuery request, CancellationToken ct)
    {
        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 500);

        var q = db.AuditLogs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(request.Action)) q = q.Where(a => a.Action == request.Action);
        if (request.UserId.HasValue) q = q.Where(a => a.UserId == request.UserId.Value);
        if (request.From.HasValue) q = q.Where(a => a.OccurredAt >= request.From.Value);
        if (request.To.HasValue) q = q.Where(a => a.OccurredAt <= request.To.Value);

        var total = await q.CountAsync(ct);

        var items = await (from a in q
                           join u in db.Users.IgnoreQueryFilters() on a.UserId equals u.Id into us
                           from u in us.DefaultIfEmpty()
                           orderby a.OccurredAt descending
                           select new AuditLogItem(a.Id, a.UserId, u != null ? u.Email : null,
                               a.Action, a.Resource, a.ResourceId, a.Detail, a.IpAddress, a.Success, a.OccurredAt))
            .Skip((page - 1) * size).Take(size)
            .ToListAsync(ct);

        return Result.Success(new PagedResult<AuditLogItem>(items, total, page, size));
    }
}

public sealed class AdminStatsQueryHandler(IdentityDbContext db, TimeProvider clock, IOptions<AccountDeletionOptions> deletion)
    : IRequestHandler<AdminStatsQuery, Result<AdminStats>>
{
    public async Task<Result<AdminStats>> Handle(AdminStatsQuery request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var since7 = now.AddDays(-7);
        var since24h = now.AddHours(-24);

        var totalUsers = await db.Users.CountAsync(ct);
        var activeUsers = await db.Users.CountAsync(u => u.IsActive, ct);
        var newUsers = await db.Users.CountAsync(u => u.CreatedAt >= since7, ct);
        var totalRoles = await db.Roles.CountAsync(ct);
        var totalAudit = await db.AuditLogs.CountAsync(ct);
        var failedLogins = await db.AuditLogs.CountAsync(a => a.Action == "auth.login.failed" && a.OccurredAt >= since24h, ct);
        var locked = await db.Users.CountAsync(u => u.LockedUntil != null && u.LockedUntil > now, ct);

        var raw = await db.Users.Where(u => u.CreatedAt >= since7)
            .GroupBy(u => u.CreatedAt.Date)
            .Select(g => new { Day = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var trend = Enumerable.Range(0, 7)
            .Select(i => DateOnly.FromDateTime(since7.Date.AddDays(i)))
            .Select(d => new DailyCount(d,
                raw.FirstOrDefault(r => DateOnly.FromDateTime(r.Day) == d)?.Count ?? 0))
            .ToList();

        // S08:待删除 / 清理中人数;清理失败 = 清理中账号里已达广播上限仍未确认的服务条数
        var pendingDeletion = await db.Users.CountAsync(u => u.Status == AccountStatus.PendingDeletion, ct);
        var purging = await db.Users.IgnoreQueryFilters().CountAsync(u => u.Status == AccountStatus.Purging, ct);
        var maxBroadcasts = deletion.Value.MaxBroadcasts;
        var purgeFailures = await db.UserPurgeStatuses.CountAsync(
            r => r.ConfirmedAt == null && (r.Attempts >= maxBroadcasts || r.Error != null), ct);

        return Result.Success(new AdminStats(totalUsers, activeUsers, newUsers, totalRoles,
            totalAudit, failedLogins, locked, trend, pendingDeletion, purging, purgeFailures,
            await db.AdminContentGrants.CountAsync(g => g.IssuedAt >= since24h, ct)));
    }
}
