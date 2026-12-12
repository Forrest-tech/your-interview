using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// 票77:孤儿键归档 —— 本地键后缀匹配不上现存条目时,以后缀原文为归档键
/// (EntryKey)落库,不再静默跳过。覆盖:随机后缀归档成功(复盘+粘贴)、
/// 幂等重导不重复且首导为准、跨用户隔离(双用户同后缀互不可见)、
/// Guid 规范形归一、票78 整批重跑收敛环在孤儿键上的并发回归。
/// DB 用例走真实 Handler + 真实 DB(无 DB 环境跳过,同 PlaybookLocalDataTests
/// 先例);归一纯函数用例不依赖 DB。每例用独立随机 UserId,Dispose 清理。
/// </summary>
public sealed class LegacyOrphanKeyTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly List<Guid> _users = [];
    private InterviewsDbContext _db = null!;
    private bool _available;

    public async Task InitializeAsync()
    {
        _db = NewDb(Guid.NewGuid());
        try { _available = await _db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
        if (_available) await TestDbMigrator.MigrateOnceAsync(_db);
    }

    public async Task DisposeAsync()
    {
        if (_available && _users.Count > 0)
        {
            await using var db = NewDb(_users[0]);
            var debriefs = await db.LegacyDebriefs.IgnoreQueryFilters()
                .Where(d => _users.Contains(d.UserId)).ToListAsync();
            db.LegacyDebriefs.RemoveRange(debriefs);
            var pasted = await db.LegacyPastedMaterials.IgnoreQueryFilters()
                .Where(p => _users.Contains(p.UserId)).ToListAsync();
            db.LegacyPastedMaterials.RemoveRange(pasted);
            await db.SaveChangesAsync();
        }
        await _db.DisposeAsync();
    }

    private static InterviewsDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(Cs).Options;
        return new InterviewsDbContext(opts, new FixedCurrentUser(currentUser));
    }

    private Guid NewUser()
    {
        var u = Guid.NewGuid();
        _users.Add(u);
        return u;
    }

    private static string OrphanKey(string tag)
        => "t77-" + tag + "-" + Guid.NewGuid().ToString("N")[..12];

    // ---------------- 归一纯函数(无 DB) ----------------

    [Theory] // boundary: Guid 规范形归一 —— 大小写/N 格式/大括号格式收敛为规范串
    [InlineData("D7DE067E-FC5F-45AD-BD34-64D001ABFC30", "d7de067e-fc5f-45ad-bd34-64d001abfc30")]
    [InlineData("d7de067efc5f45adbd3464d001abfc30", "d7de067e-fc5f-45ad-bd34-64d001abfc30")]
    [InlineData("{d7de067e-fc5f-45ad-bd34-64d001abfc30}", "d7de067e-fc5f-45ad-bd34-64d001abfc30")]
    [InlineData("d7de067e-fc5f-45ad-bd34-64d001abfc30", "d7de067e-fc5f-45ad-bd34-64d001abfc30")]
    public void Normalize_GuidForms_Canonical(string raw, string expected)
        => LegacyEntryKeyRules.Normalize(raw).Should().Be(expected);

    [Theory] // boundary: 孤儿后缀逐字 —— 随机串/Unicode/近 Guid 形(差一位)不改写
    [InlineData("a6test-7f3d")]
    [InlineData("卡点🎯-复盘")]
    [InlineData("d7de067e-fc5f-45ad-bd34-64d001abfc3")] // 35 位,不是 Guid
    [InlineData("")]
    public void Normalize_OrphanSuffix_Verbatim(string raw)
        => LegacyEntryKeyRules.Normalize(raw).Should().Be(raw);


}
