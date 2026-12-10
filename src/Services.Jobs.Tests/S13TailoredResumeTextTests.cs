using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>
/// S13:粘贴定制简历文本(无 PDF)。
/// 校验器边界(空白/上限 ±1,无需库);落库后有效简历为 tailored + 文本即评分输入;
/// 同一投递再次粘贴覆盖同一行(不新增第二份)。DB 门控同 Ticket111 先例。
/// </summary>
public sealed class S13TailoredResumeTextTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";
    private bool _available;
    private readonly List<Guid> _users = [];

    public async Task InitializeAsync()
    {
        await using var db = NewDb(Guid.NewGuid());
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available || _users.Count == 0) return;
        await using var db = NewDb(_users[0]);
        var files = await db.ResumeFiles.Where(f => _users.Contains(f.UserId)).ToListAsync();
        db.ResumeFiles.RemoveRange(files);
        var apps = await db.Applications.IgnoreQueryFilters().Where(a => _users.Contains(a.UserId)).ToListAsync();
        db.Applications.RemoveRange(apps);
        var comps = await db.Companies.IgnoreQueryFilters().Where(c => _users.Contains(c.UserId)).ToListAsync();
        db.Companies.RemoveRange(comps);
        await db.SaveChangesAsync();
    }

    private static JobsDbContext NewDb(Guid currentUser)
    {
        var opts = new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options;
        return new JobsDbContext(opts, new TestCurrentUser(currentUser));
    }

    private Guid NewUser() { var u = Guid.NewGuid(); _users.Add(u); return u; }

    private async Task<Guid> CreateApplicationAsync(Guid user)
    {
        await using var db = NewDb(user);
        var c = await new CreateCompanyCommandHandler(db).Handle(
            new CreateCompanyCommand(user, "S13 Text Co " + Guid.NewGuid().ToString("N")[..8],
                null, null, null, null, null), default);
        c.IsSuccess.Should().BeTrue(c.Error.Description);
        var a = await new CreateApplicationCommandHandler(db).Handle(
            new CreateApplicationCommand(user, c.Value, "Role", null, null, null, null, null, null), default);
        a.IsSuccess.Should().BeTrue(a.Error.Description);
        return a.Value;
    }

    [Theory] // 边界:空/纯空白 拒绝;非空 放行;上限 ±1
    [InlineData("", false)]
    [InlineData("   \n\t", false)]
    [InlineData("x", true)]
    public void Validator_RejectsBlank_AcceptsText(string text, bool valid)
    {
        var v = new SaveTailoredResumeTextCommandValidator()
            .Validate(new SaveTailoredResumeTextCommand(Guid.NewGuid(), Guid.NewGuid(), text));
        v.IsValid.Should().Be(valid);
    }

    [Fact] // 边界:长度上限 200_000 放行,200_001 拒绝
    public void Validator_LengthBoundary()
    {
        var ok = new SaveTailoredResumeTextCommandValidator().Validate(
            new SaveTailoredResumeTextCommand(Guid.NewGuid(), Guid.NewGuid(), new string('r', JdTextLimits.MaxLength)));
        var over = new SaveTailoredResumeTextCommandValidator().Validate(
            new SaveTailoredResumeTextCommand(Guid.NewGuid(), Guid.NewGuid(), new string('r', JdTextLimits.MaxLength + 1)));
        ok.IsValid.Should().BeTrue();
        over.IsValid.Should().BeFalse();
    }

    [Fact] // 粘贴后:有效简历为 tailored,文本即评分输入,且不占 PDF 字段
    public async Task PasteTailoredText_BecomesEffectiveTailoredResume()
    {
        if (!_available) return;
        var user = NewUser();
        var appId = await CreateApplicationAsync(user);

        await using (var db = NewDb(user))
        {
            var r = await new SaveTailoredResumeTextCommandHandler(db)
                .Handle(new SaveTailoredResumeTextCommand(user, appId, "  Senior engineer, C# and Angular.  "), default);
            r.IsSuccess.Should().BeTrue(r.Error.Description);
            r.Value.FileName.Should().Be("tailored-resume.txt");
        }

        await using var read = NewDb(user);
        var eff = await new GetEffectiveResumeQueryHandler(read).Handle(new GetEffectiveResumeQuery(user, appId), default);
        eff.IsSuccess.Should().BeTrue();
        eff.Value.Kind.Should().Be("tailored");
        eff.Value.File!.TextContent.Should().Be("Senior engineer, C# and Angular.");
    }

    [Fact] // 同一投递再次粘贴覆盖同一行,不新增第二份 tailored
    public async Task PasteTailoredText_TwiceReplacesSingleRow()
    {
        if (!_available) return;
        var user = NewUser();
        var appId = await CreateApplicationAsync(user);

        await using (var db = NewDb(user))
            (await new SaveTailoredResumeTextCommandHandler(db)
                .Handle(new SaveTailoredResumeTextCommand(user, appId, "first version"), default)).IsSuccess.Should().BeTrue();
        await using (var db = NewDb(user))
            (await new SaveTailoredResumeTextCommandHandler(db)
                .Handle(new SaveTailoredResumeTextCommand(user, appId, "second version"), default)).IsSuccess.Should().BeTrue();

        await using var read = NewDb(user);
        var rows = await read.ResumeFiles.AsNoTracking()
            .Where(f => f.UserId == user && f.ApplicationId == appId).ToListAsync();
        rows.Should().HaveCount(1);
        rows[0].TextContent.Should().Be("second version");
    }
}
