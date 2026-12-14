using YourInterview.BuildingBlocks.Domain;

namespace YourInterview.Services.Identity.Domain;

/// <summary>
/// 用户聚合根。身份与访问上下文的核心。
/// 设计要点(面试可讲):
///  - 密码永远只存 Argon2id 哈希,绝不存明文/可逆加密
///  - SecurityStamp 变更即让所有已签发 token 失效(改密/踢下线)
///  - 角色 → 权限 在聚合内维护,保证"权限校验只读聚合,不散落各处"
/// </summary>
public sealed class AppUser : AuditableAggregateRoot
{
    private readonly List<UserRole> _roles = new();

    private AppUser() { } // EF Core

    public AppUser(string email, string displayName, string passwordHash, string? avatarUrl = null)
    {
        Email = Normalize(email);
        DisplayName = displayName;
        PasswordHash = passwordHash;
        AvatarUrl = avatarUrl;
        IsActive = true;
        SecurityStamp = Guid.NewGuid().ToString("N");
        LastPasswordChangedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// 票241 回滚重导专用:按指定 Guid 建号。Id 是基类 protected init,
    /// 派生构造器内赋值合法(对象构造期),编译器会验 —— 若未来基类改口径,
    /// 本构造器编译失败即是最早的信号,不要绕过去改基类。
    /// 正常建号绝不走本构造器(Guid 由基类默认值生成)。
    /// </summary>
    public AppUser(Guid id, string email, string displayName, string passwordHash, string? avatarUrl = null)
        : this(email, displayName, passwordHash, avatarUrl)
    {
        Id = id;
    }

    public string Email { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public string? AvatarUrl { get; private set; }

    /// <summary>
    /// 用户是否掌握本账号的密码(S08)。false = Google 自动注册 / Logto 导入,哈希是随机占位值:
    /// 删除账号时改用邮箱确认。任何一次设密或密码登录成功后即为 true。
    /// </summary>
    public bool HasPassword { get; private set; } = true;
    public string SecurityStamp { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public bool MustChangePassword { get; private set; }
    public DateTimeOffset? LastLoginAt { get; private set; }
    public DateTimeOffset? LastPasswordChangedAt { get; private set; }
    public int FailedLoginAttempts { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }
    public string? PreferredLanguage { get; private set; } = "en";
    public string? TimeZone { get; private set; } = "America/Toronto";

    /// <summary>S15:面试前提醒邮件副本开关(默认开启;用户可在 Profile 关闭)。</summary>
    public bool ReminderEmailEnabled { get; private set; } = true;

    /// <summary>
    /// 邮箱验证时间(S05)。null = 未验证:登录被拦,须点击验证邮件的链接。
    /// Google 登录、既有账号(迁移回填)、管理员代建与 Logto 导入视为已验证。
    /// </summary>
    public DateTimeOffset? EmailVerifiedAt { get; private set; }

    public bool IsEmailVerified => EmailVerifiedAt.HasValue;

    /// <summary>
    /// 账号生命周期(S08)。Active 正常;PendingDeletion 宽限期内(锁定,可恢复);
    /// Purging 已到期,各服务清理中(不可恢复,不可登录)。
    /// </summary>
    public AccountStatus Status { get; private set; } = AccountStatus.Active;

    /// <summary>申请删除的时间(宽限期起点)。</summary>
    public DateTimeOffset? DeletionRequestedAt { get; private set; }

    /// <summary>到期硬清理的时间(申请时间 + 30 天)。</summary>
    public DateTimeOffset? DeletionScheduledFor { get; private set; }

    public bool IsPendingDeletion => Status == AccountStatus.PendingDeletion;

    public IReadOnlyCollection<UserRole> Roles => _roles.AsReadOnly();

    public static string Normalize(string email) => email.Trim().ToLowerInvariant();

    // ---------- 行为(所有状态变更都走方法,保证不变式) ----------

    public void MarkEmailVerified(DateTimeOffset now)
    {
        if (EmailVerifiedAt.HasValue) return;
        EmailVerifiedAt = now;
        Touch();
    }

    /// <summary>注册时设定界面语言(决定验证邮件的文种)。null 保留现值。</summary>
    public void SetLanguage(string? language)
    {
        if (language is null) return;
        PreferredLanguage = language;
        Touch();
    }

    public void ChangePassword(string newHash)
    {
        PasswordHash = newHash;
        HasPassword = true;
        SecurityStamp = Guid.NewGuid().ToString("N"); // 踢掉所有旧 token
        LastPasswordChangedAt = DateTimeOffset.UtcNow;
        MustChangePassword = false;
        RaiseDomainEvent(new UserPasswordChanged(Id, Email));
    }

    /// <summary>
    /// 忘记密码重置成功(S06):设置新哈希(轮换 SecurityStamp、清除强制改密),
    /// 同时清空登录失败计数与锁定;收到重置链接即证明邮箱归属,故顺带标记邮箱已验证。
    /// 刷新令牌的撤销由调用方在同一事务内完成。
    /// </summary>
    public void CompletePasswordReset(string newHash, DateTimeOffset now)
    {
        ChangePassword(newHash);
        FailedLoginAttempts = 0;
        LockedUntil = null;
        MarkEmailVerified(now);
    }

    /// <summary>建号时使用随机占位密码(用户并不知道)时调用。</summary>
    public void MarkPasswordUnknown() => HasPassword = false;

    /// <summary>密码校验通过 = 用户确实掌握密码(纠正迁移回填的误判)。</summary>
    public void MarkPasswordKnown() => HasPassword = true;

    public void Rename(string displayName)
    {
        DisplayName = displayName;
        Touch();
    }

    public void SetAvatar(string? url)
    {
        AvatarUrl = url;
        Touch();
    }

    /// <summary>S15:设置提醒邮件开关。null 保留现值。</summary>
    public void SetReminderEmailEnabled(bool? enabled)
    {
        if (enabled is null) return;
        ReminderEmailEnabled = enabled.Value;
        Touch();
    }

    public void SetPreferences(string? language, string? timeZone)
    {
        PreferredLanguage = language ?? PreferredLanguage;
        TimeZone = timeZone ?? TimeZone;
        Touch();
    }

    public void RecordSuccessfulLogin()
    {
        LastLoginAt = DateTimeOffset.UtcNow;
        FailedLoginAttempts = 0;
        LockedUntil = null;
        Touch();
    }

    public void RecordFailedLogin(int maxAttempts = 8, int lockMinutes = 15)
    {
        FailedLoginAttempts++;
        if (FailedLoginAttempts >= maxAttempts)
            LockedUntil = DateTimeOffset.UtcNow.AddMinutes(lockMinutes);
        Touch();
    }

    public bool IsLockedOut() => LockedUntil.HasValue && LockedUntil > DateTimeOffset.UtcNow;

    /// <summary>
    /// 管理员人工解锁(M2.4)。
    /// 连续登录失败会锁 15 分钟,但真实用户可能就在外地等着用 ——
    /// 没有管理员解锁通道,只能干等,这是运维上不可接受的。
    /// </summary>
    public void Unlock()
    {
        FailedLoginAttempts = 0;
        LockedUntil = null;
        Touch();
    }

    public void Deactivate()
    {
        IsActive = false;
        SecurityStamp = Guid.NewGuid().ToString("N");
        RaiseDomainEvent(new UserDeactivated(Id, Email));
    }

    public void Activate()
    {
        IsActive = true;
        Touch();
    }

    /// <summary>
    /// 申请删除(S08,自助或管理员):进入宽限期并锁定。轮换 SecurityStamp 使旧 token 失效;
    /// 刷新令牌由调用方一并撤销(同一事务)。仅 Active 可进入;其余状态由调用方先行拒绝。
    /// </summary>
    public void RequestDeletion(DateTimeOffset now, DateTimeOffset scheduledFor)
    {
        if (Status != AccountStatus.Active)
            throw new InvalidOperationException($"账号当前状态 {Status} 不允许申请删除");
        Status = AccountStatus.PendingDeletion;
        DeletionRequestedAt = now;
        DeletionScheduledFor = scheduledFor;
        SecurityStamp = Guid.NewGuid().ToString("N");
        Touch();
    }

    /// <summary>宽限期内撤销删除申请(恢复账号)。只允许 PendingDeletion。</summary>
    public void CancelDeletion()
    {
        if (Status != AccountStatus.PendingDeletion)
            throw new InvalidOperationException($"账号当前状态 {Status} 不允许恢复");
        Status = AccountStatus.Active;
        DeletionRequestedAt = null;
        DeletionScheduledFor = null;
        Touch();
    }

    /// <summary>宽限期到期:进入清理中。只允许 PendingDeletion → Purging。</summary>
    public void MarkPurging()
    {
        if (Status != AccountStatus.PendingDeletion)
            throw new InvalidOperationException($"账号当前状态 {Status} 不允许进入清理");
        Status = AccountStatus.Purging;
        Touch();
    }

    public void RequirePasswordChange()
    {
        MustChangePassword = true;
        Touch();
    }

    /// <summary>
    /// 解除强制改密(M2.2)。管理员把开关关掉时调用 ——
    /// 之前处理器只会置位、不会复位,标记一旦设上就永远消不掉
    /// (AdminResetPassword 顺手置位后,没有任何途径关掉)。
    /// </summary>
    public void ClearPasswordChangeRequirement()
    {
        MustChangePassword = false;
        Touch();
    }

    // ---------- 角色管理 ----------

    public void AssignRole(Guid roleId, Guid? assignedBy = null)
    {
        if (_roles.Any(r => r.RoleId == roleId)) return;
        _roles.Add(new UserRole(Id, roleId, assignedBy));
        RaiseDomainEvent(new UserRoleAssigned(Id, roleId, assignedBy));
    }

    public void RemoveRole(Guid roleId)
    {
        var existing = _roles.FirstOrDefault(r => r.RoleId == roleId);
        if (existing is null) return;
        _roles.Remove(existing);
        RaiseDomainEvent(new UserRoleRemoved(Id, roleId));
    }

    public void ReplaceRoles(IEnumerable<Guid> roleIds, Guid? assignedBy = null)
    {
        var target = roleIds.Distinct().ToHashSet();
        foreach (var r in _roles.Where(r => !target.Contains(r.RoleId)).ToList()) RemoveRole(r.RoleId);
        foreach (var id in target) AssignRole(id, assignedBy);
    }
}

/// <summary>用户-角色关联(关联实体,归属 AppUser 聚合)。</summary>
public sealed class UserRole
{
    private UserRole() { }
    internal UserRole(Guid userId, Guid roleId, Guid? assignedBy)
    {
        UserId = userId;
        RoleId = roleId;
        AssignedAt = DateTimeOffset.UtcNow;
        AssignedBy = assignedBy;
    }

    public Guid UserId { get; private set; }
    public Guid RoleId { get; private set; }
    public DateTimeOffset AssignedAt { get; private set; }
    public Guid? AssignedBy { get; private set; }

    public AppUser User { get; private set; } = null!;
    public AppRole Role { get; private set; } = null!;
}

/// <summary>
/// 角色聚合根 + 权限集合。Admin 是系统角色(不可删除)。
/// </summary>
public sealed class AppRole : AuditableAggregateRoot
{
    private readonly List<RolePermission> _permissions = new();

    private AppRole() { }

    public AppRole(string name, string? description, bool isSystemRole = false)
    {
        Name = name;
        Description = description;
        IsSystemRole = isSystemRole;
    }

    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public bool IsSystemRole { get; private set; }

    public IReadOnlyCollection<RolePermission> Permissions => _permissions.AsReadOnly();

    public void Grant(string permission)
    {
        if (_permissions.Any(p => p.Permission == permission)) return;
        _permissions.Add(new RolePermission(Id, permission));
        RaiseDomainEvent(new RolePermissionChanged(Id, permission, true));
    }

    public void Revoke(string permission)
    {
        var existing = _permissions.FirstOrDefault(p => p.Permission == permission);
        if (existing is null) return;
        _permissions.Remove(existing);
        RaiseDomainEvent(new RolePermissionChanged(Id, permission, false));
    }

    public void SetPermissions(IEnumerable<string> permissions)
    {
        var target = permissions.Distinct().ToHashSet();
        foreach (var p in _permissions.Where(p => !target.Contains(p.Permission)).ToList()) Revoke(p.Permission);
        foreach (var p in target) Grant(p);
        Touch();
    }

    public void Rename(string name, string? description)
    {
        if (IsSystemRole) throw new InvalidOperationException("系统内置角色不允许重命名");
        Name = name;
        Description = description;
        Touch();
    }

    /// <summary>
    /// 只改说明文字(M2.4)。
    /// 系统内置角色的名字锁死,但说明文案会随功能迭代过时 ——
    /// 之前处理器里那段"通过 SetPermissions 之外的途径更新描述"是空的,
    /// 等于系统角色的描述永远改不掉,只能改数据库。
    /// </summary>
    public void SetDescription(string? description)
    {
        Description = description;
        Touch();
    }
}

public sealed class RolePermission
{
    private RolePermission() { }
    internal RolePermission(Guid roleId, string permission)
    {
        RoleId = roleId;
        Permission = permission;
    }

    public Guid RoleId { get; private set; }
    public string Permission { get; private set; } = string.Empty;
    public AppRole Role { get; private set; } = null!;
}

/// <summary>刷新令牌(轮转 + 复用检测)。</summary>
public sealed class RefreshToken : Entity
{
    private RefreshToken() { }

    public RefreshToken(Guid userId, string tokenHash, DateTimeOffset expiresAt, string? device, string? ip)
    {
        UserId = userId;
        TokenHash = tokenHash;
        ExpiresAt = expiresAt;
        Device = device;
        CreatedByIp = ip;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? RevokedReason { get; private set; }
    public Guid? ReplacedByTokenId { get; private set; }
    public string? Device { get; private set; }
    public string? CreatedByIp { get; private set; }

    public bool IsActive => RevokedAt is null && ExpiresAt > DateTimeOffset.UtcNow;

    public void Revoke(string reason, Guid? replacedBy = null)
    {
        RevokedAt = DateTimeOffset.UtcNow;
        RevokedReason = reason;
        ReplacedByTokenId = replacedBy;
    }
}

/// <summary>审计日志(PIPEDA / SOC2 需要:谁、何时、对什么、做了什么、从哪个 IP)。</summary>
public sealed class AuditLog : Entity
{
    private AuditLog() { }

    public AuditLog(Guid? userId, string action, string resource, string? resourceId,
        string? detail, string? ip, string? userAgent, bool success)
    {
        UserId = userId;
        Action = action;
        Resource = resource;
        ResourceId = resourceId;
        Detail = detail;
        IpAddress = ip;
        UserAgent = userAgent;
        Success = success;
        OccurredAt = DateTimeOffset.UtcNow;
    }

    public Guid? UserId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string Resource { get; private set; } = string.Empty;
    public string? ResourceId { get; private set; }
    public string? Detail { get; private set; }
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
    public bool Success { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
}

// ---------- 领域事件 ----------
public sealed record UserPasswordChanged(Guid UserId, string Email) : DomainEventBase;
public sealed record UserDeactivated(Guid UserId, string Email) : DomainEventBase;
public sealed record UserRoleAssigned(Guid UserId, Guid RoleId, Guid? AssignedBy) : DomainEventBase;
public sealed record UserRoleRemoved(Guid UserId, Guid RoleId) : DomainEventBase;
public sealed record RolePermissionChanged(Guid RoleId, string Permission, bool Granted) : DomainEventBase;

/// <summary>账号生命周期状态(S08)。以字符串落库,便于排查与部分索引条件。</summary>
public enum AccountStatus
{
    Active = 0,
    PendingDeletion = 1,
    Purging = 2
}

/// <summary>
/// 各服务的账号清理进度(S08)。主键 (UserId, Service)。
/// Identity 在到期时为 7 个服务各播种一行;服务回报 <see cref="YourInterview.SharedContracts.Events.UserDataPurged"/>
/// 后写入 ConfirmedAt。全部确认后才硬删用户行。
/// Attempts 记录已广播的次数(含首次),超过上限后不再自动重发,由管理员手动重试。
/// </summary>
public sealed class UserPurgeStatus
{
    private UserPurgeStatus() { }

    public UserPurgeStatus(Guid userId, string service, DateTimeOffset requestedAt)
    {
        UserId = userId;
        Service = service;
        RequestedAt = requestedAt;
        Attempts = 0;
    }

    public Guid UserId { get; private set; }
    public string Service { get; private set; } = string.Empty;
    public DateTimeOffset RequestedAt { get; private set; }
    public DateTimeOffset? LastRequestedAt { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public int Attempts { get; private set; }
    public int? RowsDeleted { get; private set; }
    public int? FilesDeleted { get; private set; }
    public string? Error { get; private set; }

    public bool IsConfirmed => ConfirmedAt.HasValue;

    public void RecordBroadcast(DateTimeOffset now)
    {
        LastRequestedAt = now;
        Attempts++;
    }

    public void Confirm(DateTimeOffset now, int rowsDeleted, int filesDeleted)
    {
        ConfirmedAt ??= now;
        RowsDeleted = rowsDeleted;
        FilesDeleted = filesDeleted;
        Error = null;
    }

    public void RecordError(string error) => Error = error.Length > 500 ? error[..500] : error;

    /// <summary>管理员手动重试:清零投递次数,下一轮扫描即重新广播。</summary>
    public void ResetAttempts()
    {
        if (IsConfirmed) return;
        Attempts = 0;
        Error = null;
    }
}
