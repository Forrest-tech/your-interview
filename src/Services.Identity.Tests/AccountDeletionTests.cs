using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YourInterview.BuildingBlocks.Results;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Identity.Application.Account;
using YourInterview.Services.Identity.Application.Admin;
using YourInterview.Services.Identity.Application.Auth;
using YourInterview.Services.Identity.Domain;
using YourInterview.Services.Identity.Infrastructure.Persistence;
using YourInterview.Services.Identity.Infrastructure.Security;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Identity.Tests;

/// <summary>
/// S08 账号删除(真测试库 5434,门控同 Ticket101 先例):
/// 申请删除 → 撤销全部刷新令牌、登录 409 + 到期日、宽限期内恢复;
/// 到期扫描 → Purging + 七服务播种 + 广播;收齐确认才硬删、邮箱可重新注册、审计邮箱被匿名化;
/// 管理员删除走同一路径;确认重复投递幂等。
/// </summary>
[Collection("IdentityAccountDeletion")]
public sealed class AccountDeletionTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private const string Password = "Passw0rd-S08-test!";
    private const string JwtKey = "identity-s08-test-signing-key-0123456789abcdef";

    private bool _available;
    private readonly List<Guid> _userIds = [];
    private readonly List<string> _emails = [];
    private readonly RecordingPublisher _publisher = new();
    private readonly Argon2PasswordHasher _hasher = new();

    public async Task InitializeAsync()
    {
        await using var db = NewDb();
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await using var db = NewDb();
        await db.AuditLogs.Where(a => a.UserId != null && _userIds.Contains(a.UserId.Value)).ExecuteDeleteAsync();
        await db.UserPurgeStatuses.Where(s => _userIds.Contains(s.UserId)).ExecuteDeleteAsync();
        await db.RefreshTokens.Where(t => _userIds.Contains(t.UserId)).ExecuteDeleteAsync();
        await db.EmailVerificationTokens.Where(t => _userIds.Contains(t.UserId)).ExecuteDeleteAsync();
        await db.UserRoles.Where(r => _userIds.Contains(r.UserId)).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(u => _userIds.Contains(u.Id)).ExecuteDeleteAsync();
        await db.EmailOutbox.Where(m => _emails.Contains(m.To)).ExecuteDeleteAsync();
    }

    private static IdentityDbContext NewDb()
        => new(new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(Cs).Options);

    private static string Uq(string p) => $"{p}-{Guid.NewGuid():N}";

    private static AccountDeletionOptions Opts() => new();

    private static AccountDeletionMailer Mailer(IdentityDbContext db) =>
        new(db, Options.Create(new AppPublicOptions { PublicBaseUrl = "https://test.local" }));

    private AuthResponseBuilder AuthBuilder(IdentityDbContext db) =>
        new(db, new JwtTokenService(Options.Create(new JwtOptions { SigningKey = JwtKey }), TimeProvider.System),
            new UserPermissionResolver(db), Options.Create(new JwtOptions { SigningKey = JwtKey }), TimeProvider.System);

    /// <summary>建一个已验证、带两枚活动刷新令牌的用户。</summary>
    private async Task<(Guid Id, string Email)> SeedUserAsync()
    {
        await using var db = NewDb();
        var email = Uq("s08") + "@test.local";
        var user = new AppUser(email, "S08 User", _hasher.Hash(Password));
        user.MarkEmailVerified(DateTimeOffset.UtcNow);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.RefreshTokens.Add(new RefreshToken(user.Id, TokenHasher.Hash(Guid.NewGuid().ToString()), DateTimeOffset.UtcNow.AddDays(14), "t", null));
        db.RefreshTokens.Add(new RefreshToken(user.Id, TokenHasher.Hash(Guid.NewGuid().ToString()), DateTimeOffset.UtcNow.AddDays(14), "t", null));
        await db.SaveChangesAsync();
        _userIds.Add(user.Id);
        _emails.Add(email);
        return (user.Id, email);
    }

    private async Task<AppUser> LoadAsync(Guid id)
    {
        await using var db = NewDb();
        return await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == id);
    }

    private async Task ForceDueAsync(Guid id)
    {
        await using var db = NewDb();
        await db.Users.IgnoreQueryFilters().Where(u => u.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletionScheduledFor, DateTimeOffset.UtcNow.AddMinutes(-1)));
    }

    private async Task<Result<DateTimeOffset>> RequestDeletionAsync(Guid id, string? password, string? confirmEmail = null)
    {
        await using var db = NewDb();
        var handler = new RequestAccountDeletionCommandHandler(db, _hasher, Mailer(db),
            Options.Create(Opts()), new StubCurrentUser(id), TimeProvider.System);
        return await handler.Handle(new RequestAccountDeletionCommand(id, password, confirmEmail), default);
    }

    /// <summary>人机验证桩:本测试不关心 Turnstile,恒通过(S07 的拒绝路径在 S07TurnstileAuthTests 覆盖)。</summary>
    private sealed class PassTurnstile : YourInterview.BuildingBlocks.Security.ITurnstileVerifier
    {
        public Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct = default) => Task.FromResult(true);
    }

    private async Task<Result<AuthResult>> LoginAsync(string email, string password)
    {
        await using var db = NewDb();
        var handler = new LoginCommandHandler(db, _hasher, AuthBuilder(db), new StubCurrentUser(null),
            new PassTurnstile(), NullLogger<LoginCommandHandler>.Instance);
        return await handler.Handle(new LoginCommand(email, password), default);
    }

    private async Task<Result<AuthResult>> RestoreAsync(string email, string password)
    {
        await using var db = NewDb();
        var handler = new RestoreAccountCommandHandler(db, _hasher, AuthBuilder(db), new StubCurrentUser(null), TimeProvider.System,
            new PassTurnstile());
        return await handler.Handle(new RestoreAccountCommand(email, password), default);
    }

    private async Task<AccountPurgeSweepResult> SweepAsync()
    {
        await using var db = NewDb();
        var sweeper = new AccountPurgeSweeper(db, _publisher, new AccountPurgeFinalizer(db, Mailer(db),
            NullLogger<AccountPurgeFinalizer>.Instance),
            Options.Create(Opts()), TimeProvider.System, NullLogger<AccountPurgeSweeper>.Instance);
        return await sweeper.RunOnceAsync(default);
    }

    private async Task ConfirmAsync(Guid userId, string service)
    {
        await using var db = NewDb();
        var consumer = new UserDataPurgedConsumer(
            new AccountPurgeFinalizer(db, Mailer(db), NullLogger<AccountPurgeFinalizer>.Instance),
            db, NullLogger<UserDataPurgedConsumer>.Instance);
        await consumer.HandleAsync(new UserDataPurged(userId, service, 3, 1), default);
    }

    // ---------- 申请删除 / 撤销令牌 / 登录 409 / 恢复 ----------

    [Fact] // 同一账号并发登录不得因乐观并发冲突而失败
    public async Task Concurrent_sign_ins_to_one_account_all_succeed()
    {
        if (!_available) return;
        var (_, email) = await SeedUserAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => LoginAsync(email, Password)));

        results.Should().OnlyContain(r => r.IsSuccess);
    }

    [Fact] // 恢复接口与登录同样防撞库:错密码计数并记审计
    public async Task Restore_WrongPassword_CountsAsFailedLogin()
    {
        if (!_available) return;
        var (id, email) = await SeedUserAsync();

        var result = await RestoreAsync(email, "wrong-" + Guid.NewGuid().ToString("N"));

        result.IsFailure.Should().BeTrue();
        await using var db = NewDb();
        (await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == id)).FailedLoginAttempts.Should().Be(1);
        (await db.AuditLogs.CountAsync(a => a.UserId == id && a.Success == false)).Should().Be(1);
    }

    [Fact]
    public async Task RequestDeletion_RevokesTokens_LoginReturns409_RestoreWorks()
    {
        if (!_available) return;
        var (id, email) = await SeedUserAsync();

        var req = await RequestDeletionAsync(id, Password);
        req.IsSuccess.Should().BeTrue(req.Error.Description);
        req.Value.Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(30), TimeSpan.FromMinutes(2));

        var user = await LoadAsync(id);
        user.Status.Should().Be(AccountStatus.PendingDeletion);

        await using (var db = NewDb())
        {
            var live = await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAt == null).CountAsync();
            live.Should().Be(0, "刷新令牌须立即全部撤销");
            var audit = await db.AuditLogs.AnyAsync(a => a.UserId == id && a.Action == AccountDeletionFlow.SelfAction);
            audit.Should().BeTrue();
            (await db.EmailOutbox.AnyAsync(m => m.To == email && m.Template == "account-deletion-scheduled")).Should().BeTrue();
        }

        var login = await LoginAsync(email, Password);
        login.IsSuccess.Should().BeFalse();
        login.Error.Code.Should().Be(LoginCommandHandler.PendingDeletionCode);
        login.Error.Description.Should().NotBeNullOrWhiteSpace();

        var wrong = await RestoreAsync(email, "wrong-password-x1");
        wrong.IsSuccess.Should().BeFalse();

        var restored = await RestoreAsync(email, Password);
        restored.IsSuccess.Should().BeTrue(restored.Error.Description);
        restored.Value.Profile.Id.Should().Be(id);
        (await LoadAsync(id)).Status.Should().Be(AccountStatus.Active);

        var again = await RestoreAsync(email, Password);
        again.Error.Code.Should().Be(RestoreAccountCommandHandler.NotPendingCode);
    }

    [Fact] // 有密码的账号:只能凭密码删除,邮箱确认不算数
    public async Task RequestDeletion_PasswordAccount_RequiresPassword_EmailAloneRejected()
    {
        if (!_available) return;
        var (id, email) = await SeedUserAsync();

        (await RequestDeletionAsync(id, "not-the-password-1A!")).IsSuccess.Should().BeFalse();
        var byEmail = await RequestDeletionAsync(id, null, email.ToUpperInvariant());
        byEmail.Error.Code.Should().Be(RequestAccountDeletionCommandHandler.ConfirmationRequiredCode);
        (await LoadAsync(id)).Status.Should().Be(AccountStatus.Active);

        var byPassword = await RequestDeletionAsync(id, Password);
        byPassword.IsSuccess.Should().BeTrue(byPassword.Error.Description);
        var twice = await RequestDeletionAsync(id, Password);
        twice.Error.Code.Should().Be("Account.AlreadyScheduled");
    }

    [Fact] // 无密码账号(Google 等):用账号邮箱确认
    public async Task RequestDeletion_PasswordlessAccount_AcceptsOwnEmailOnly()
    {
        if (!_available) return;
        var (id, email) = await SeedUserAsync();
        await SetHasPasswordAsync(id, false);

        (await RequestDeletionAsync(id, null, null)).Error.Code.Should().Be(RequestAccountDeletionCommandHandler.ConfirmationRequiredCode);
        (await RequestDeletionAsync(id, null, "someone-else@test.local")).IsSuccess.Should().BeFalse();

        var byEmail = await RequestDeletionAsync(id, null, email.ToUpperInvariant());
        byEmail.IsSuccess.Should().BeTrue(byEmail.Error.Description);
        (await LoadAsync(id)).Status.Should().Be(AccountStatus.PendingDeletion);
    }

    [Fact] // 被误判为无密码的账号,密码登录成功即纠正
    public async Task PasswordLogin_MarksAccountAsHavingPassword()
    {
        if (!_available) return;
        var (id, email) = await SeedUserAsync();
        await SetHasPasswordAsync(id, false);

        (await LoginAsync(email, Password)).IsSuccess.Should().BeTrue();
        (await LoadAsync(id)).HasPassword.Should().BeTrue();
    }

    [Fact]
    public void AppUser_HasPassword_DefaultsTrue_AndSettingAPasswordRestoresIt()
    {
        var user = new AppUser("x@test.local", "X", "hash");
        user.HasPassword.Should().BeTrue();
        user.MarkPasswordUnknown();
        user.HasPassword.Should().BeFalse();
        user.ChangePassword("new-hash");
        user.HasPassword.Should().BeTrue();
    }

    private async Task SetHasPasswordAsync(Guid id, bool value)
    {
        await using var db = NewDb();
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.HasPassword, value));
    }

    // ---------- 到期扫描 ----------

    [Fact]
    public async Task Sweeper_DueUser_BecomesPurging_SeedsSevenServices_AndBroadcasts()
    {
        if (!_available) return;
        var (due, _) = await SeedUserAsync();
        var (notDue, _) = await SeedUserAsync();
        (await RequestDeletionAsync(due, Password)).IsSuccess.Should().BeTrue();
        (await RequestDeletionAsync(notDue, Password)).IsSuccess.Should().BeTrue();
        await ForceDueAsync(due);

        await SweepAsync();

        (await LoadAsync(due)).Status.Should().Be(AccountStatus.Purging);
        (await LoadAsync(notDue)).Status.Should().Be(AccountStatus.PendingDeletion);

        await using (var db = NewDb())
        {
            var rows = await db.UserPurgeStatuses.Where(s => s.UserId == due).Select(s => s.Service).ToListAsync();
            rows.OrderBy(x => x).Should().BeEquivalentTo(PurgeServices.All.OrderBy(x => x));
        }
        _publisher.Sent.Should().Contain(due);
        _publisher.Sent.Should().NotContain(notDue);

        // 再扫一轮:刚广播过,不在 24 小时内重发
        _publisher.Sent.Clear();
        await SweepAsync();
        _publisher.Sent.Should().NotContain(due);
    }

    /// <summary>
    /// 并发安全回归(CI 偶发 PK_user_purge_status 重复键):两轮扫描同时处理同一到期用户,
    /// 只能有一个把它转入清理中并播种,进度行恰好七行,清理事件恰好广播一次。
    /// </summary>
    [Fact]
    public async Task Sweeper_TwoConcurrentSweeps_SameDueUser_SeedsSevenRowsOnce_AndBroadcastsOnce()
    {
        if (!_available) return;
        var (due, _) = await SeedUserAsync();
        (await RequestDeletionAsync(due, Password)).IsSuccess.Should().BeTrue();
        await ForceDueAsync(due);

        var gate = new TaskCompletionSource();
        async Task<AccountPurgeSweepResult> Racer()
        {
            await gate.Task;
            return await SweepAsync();
        }
        var t1 = Task.Run(Racer);
        var t2 = Task.Run(Racer);
        gate.SetResult();
        var results = await Task.WhenAll(t1, t2);

        results.Sum(r => r.ScheduledForPurge).Should().Be(1, "同一到期用户只能被一个扫描者认领");
        (await LoadAsync(due)).Status.Should().Be(AccountStatus.Purging);
        await using (var db = NewDb())
        {
            var rows = await db.UserPurgeStatuses.Where(s => s.UserId == due).Select(s => s.Service).ToListAsync();
            rows.Should().HaveCount(PurgeServices.All.Count);
            rows.OrderBy(x => x).Should().BeEquivalentTo(PurgeServices.All.OrderBy(x => x));
        }
        _publisher.Sent.Count(id => id == due).Should().Be(1, "同一用户只能广播一次");
        results.Sum(r => r.Broadcasts).Should().Be(1);
    }

    [Fact]
    public async Task Purging_UserCannotLogin_AndHardDeleteOnlyAfterAllSevenConfirm_ThenEmailReusable()
    {
        if (!_available) return;
        var (id, email) = await SeedUserAsync();
        (await RequestDeletionAsync(id, Password)).IsSuccess.Should().BeTrue();
        await ForceDueAsync(id);
        await SweepAsync();

        (await LoginAsync(email, Password)).IsSuccess.Should().BeFalse("清理中的账号不可登录");

        // 六个服务确认 → 仍保留用户行
        foreach (var svc in PurgeServices.All.Where(s => s != PurgeServices.Worker))
            await ConfirmAsync(id, svc);
        (await CountUserRowsAsync(id)).Should().Be(1, "尚有服务未确认");

        // 重复投递的确认幂等
        await ConfirmAsync(id, PurgeServices.Jobs);

        await ConfirmAsync(id, PurgeServices.Worker);
        (await CountUserRowsAsync(id)).Should().Be(0, "全部确认后硬删");

        await using (var db = NewDb())
        {
            (await db.EmailOutbox.AnyAsync(m => m.To == email && m.Template == "account-deleted")).Should().BeTrue();
        }

        // 邮箱可以重新注册
        await using (var db = NewDb())
        {
            var reg = new RegisterUserCommandHandler(db, _hasher, new VerificationMailer(db,
                Options.Create(new AppPublicOptions()), Options.Create(new EmailVerificationOptions())),
                TimeProvider.System, new StubCurrentUser(null), new PassTurnstile(),
                NullLogger<RegisterUserCommandHandler>.Instance);
            var r = await reg.Handle(new RegisterUserCommand(email, "Again", Password), default);
            r.IsSuccess.Should().BeTrue(r.Error.Description);
            await using var check = NewDb();
            _userIds.Add((await check.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == email)).Id);
        }
    }

    [Fact]
    public async Task HardDelete_AnonymisesAuditEmail_KeepsActorGuid()
    {
        if (!_available) return;
        var (id, email) = await SeedUserAsync();
        await using (var db = NewDb())
        {
            db.AuditLogs.Add(new AuditLog(id, "auth.login.success", "AppUser", id.ToString(),
                $"target: {email}", null, null, true));
            await db.SaveChangesAsync();
        }
        (await RequestDeletionAsync(id, Password)).IsSuccess.Should().BeTrue();
        await ForceDueAsync(id);
        await SweepAsync();
        foreach (var svc in PurgeServices.All) await ConfirmAsync(id, svc);

        await using var check = NewDb();
        var logs = await check.AuditLogs.Where(a => a.UserId == id).ToListAsync();
        logs.Should().NotBeEmpty();
        logs.Should().OnlyContain(a => a.Detail == null || !a.Detail.Contains(email));
        logs.Should().Contain(a => a.Detail != null && a.Detail.Contains($"deleted-user-{id:N}"));
    }

    // ---------- 管理员删除:同一路径 ----------

    [Fact]
    public async Task AdminDelete_UsesSameFlow_RevokesTokens_AuditsScheduled()
    {
        if (!_available) return;
        var (admin, _) = await SeedUserAsync();
        var (target, targetEmail) = await SeedUserAsync();

        await using (var db = NewDb())
        {
            var handler = new AdminDeleteUserCommandHandler(db, new StubCurrentUser(admin), Mailer(db),
                Options.Create(Opts()), TimeProvider.System);
            var r = await handler.Handle(new AdminDeleteUserCommand(target), default);
            r.IsSuccess.Should().BeTrue(r.Error.Description);
        }

        (await LoadAsync(target)).Status.Should().Be(AccountStatus.PendingDeletion);
        await using var check = NewDb();
        (await check.RefreshTokens.CountAsync(t => t.UserId == target && t.RevokedAt == null)).Should().Be(0);
        (await check.AuditLogs.AnyAsync(a => a.Action == AccountDeletionFlow.AdminAction && a.ResourceId == target.ToString()))
            .Should().BeTrue();
        (await check.EmailOutbox.AnyAsync(m => m.To == targetEmail && m.Template == "account-deletion-scheduled")).Should().BeTrue();
    }

    [Fact]
    public async Task AdminDelete_Self_IsRefused()
    {
        if (!_available) return;
        var (admin, _) = await SeedUserAsync();
        await using var db = NewDb();
        var handler = new AdminDeleteUserCommandHandler(db, new StubCurrentUser(admin), Mailer(db),
            Options.Create(Opts()), TimeProvider.System);
        var r = await handler.Handle(new AdminDeleteUserCommand(admin), default);
        r.IsSuccess.Should().BeFalse();
        r.Error.Code.Should().Be("Admin.SelfDelete");
    }

    private async Task<int> CountUserRowsAsync(Guid id)
    {
        await using var db = NewDb();
        return await db.Users.IgnoreQueryFilters().CountAsync(u => u.Id == id);
    }

    /// <summary>记录广播的替身(不连总线)。</summary>
    private sealed class RecordingPublisher : IUserPurgePublisher
    {
        public List<Guid> Sent { get; } = [];

        public Task BroadcastAsync(Guid userId, DateTimeOffset requestedAt, CancellationToken ct)
        {
            lock (Sent) Sent.Add(userId);
            return Task.CompletedTask;
        }
    }
}
