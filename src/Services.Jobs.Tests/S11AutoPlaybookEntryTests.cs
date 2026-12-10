using System.Reflection;
using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Security;
using YourInterview.Services.Jobs.Api;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using YourInterview.SharedContracts.Security;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>
/// S11(自动 Playbook 条目):进入面试即发邀请(RoundNo=0),以及管理员回填。
/// 纯聚合用例不依赖数据库;回填用例需要测试库(TEST_DB_CONNECTION,宿主 5434),不可用时整组失败,不静默跳过。
/// </summary>
public sealed class S11AggregateInterviewInviteTests
{
    private static JobApplication Applied()
    {
        var app = new JobApplication(Guid.NewGuid(), "Senior .NET Developer", userId: Guid.NewGuid());
        app.MarkApplied();
        return app;
    }

    [Fact]
    public void DirectStatusChange_ToInterview_RaisesInvite_WithRoundNoZero_AndNoRoundDetails()
    {
        var app = Applied();

        app.ChangeStatus(ApplicationStatus.Interview);

        app.Status.Should().Be(ApplicationStatus.Interview);
        var evt = app.DomainEvents.OfType<InterviewInvitationRecordedDomainEvent>().Should().ContainSingle().Subject;
        evt.RoundNo.Should().Be(0);
        evt.Stage.Should().BeNull();
        evt.ScheduledDate.Should().BeNull();
        evt.Interviewer.Should().BeNull();
        evt.Format.Should().BeNull();
        evt.ApplicationId.Should().Be(app.Id);
        evt.UserId.Should().Be(app.UserId);
    }

    [Fact]
    public void AddRound_StillRaisesInvite_WithRoundNumber()
    {
        var app = Applied();

        var roundNo = app.RegisterInvitation("Technical", null, null, null);

        roundNo.Should().Be(1);
        app.DomainEvents.OfType<InterviewInvitationRecordedDomainEvent>().Should().ContainSingle()
            .Which.RoundNo.Should().Be(1);
    }

    [Fact]
    public void PlainMove_ThenFirstRound_IsRoundOne_AndOnlyRealRoundsAreCounted()
    {
        // 直接切到面试中不占轮次号:第一条真实轮次是第 1 轮,计数只数真实轮次
        var app = Applied();
        app.ChangeStatus(ApplicationStatus.Interview);
        app.InvitationRoundCount.Should().Be(0);

        var first = app.RegisterInvitation("Technical", null, null, null);

        first.Should().Be(1);
        app.InvitationRoundCount.Should().Be(1);
        app.RegisterInvitation("Final", null, null, null).Should().Be(2);
        app.InvitationRoundCount.Should().Be(2);
    }

    [Fact]
    public void StatusChange_ToOffer_DoesNotRaiseInvite()
    {
        var app = Applied();
        app.ChangeStatus(ApplicationStatus.Interview);
        app.ClearDomainEvents();

        app.ChangeStatus(ApplicationStatus.Offer);

        app.DomainEvents.OfType<InterviewInvitationRecordedDomainEvent>().Should().BeEmpty();
    }

    [Fact]
    public void RoundSchedule_Writeback_ToInterview_DoesNotRaiseInvite()
    {
        // 排期回写来自 Interviews 已有轮次,条目已存在,不得再发邀请(否则重复建稿)。
        var app = Applied();

        app.RecordRoundSchedule(1, "Technical", new DateOnly(2027, 2, 1));

        app.Status.Should().Be(ApplicationStatus.Interview);
        app.DomainEvents.OfType<InterviewInvitationRecordedDomainEvent>().Should().BeEmpty();
    }
}

/// <summary>S11:回填端点的策略矩阵(纯反射,无数据库)。</summary>
public sealed class S11RepublishPolicyTests
{
    [Fact]
    public void RepublishEndpoint_RequiresAdminSystemWrite_SoUserRoleGets403()
    {
        var method = typeof(JobsController).GetMethod(nameof(JobsController.RepublishInterviewInvites))!;

        var policies = method.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), inherit: false)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .Select(a => a.Policy)
            .ToList();

        policies.Should().ContainSingle().Which.Should().Be(PermissionPolicy.Prefix + Permissions.AdminSystemWrite);
        Roles.DefaultPermissions[Roles.User].Should().NotContain(Permissions.AdminSystemWrite);
    }
}

/// <summary>S11:回填命令对符合条件的投递逐条发出 RoundNo=0 的邀请;数据库用例,测试库不可用时整组失败。</summary>
public sealed class S11RepublishInterviewInvitesTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private static readonly Guid Owner = Guid.NewGuid();
    private JobsDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _db = NewDb(Owner);
        try
        {
            if (!await _db.Database.CanConnectAsync())
                throw new InvalidOperationException(TestDbUnavailable);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(TestDbUnavailable, ex);
        }
    }

    private const string TestDbUnavailable =
        "S11 测试库不可达:请设置 TEST_DB_CONNECTION 指向测试库(宿主 5434)。本组测试不允许静默跳过;禁止使用 5432 真实库。";

    public async Task DisposeAsync()
    {
        var apps = await _db.Applications.IgnoreQueryFilters().Where(a => a.UserId == Owner).ToListAsync();
        _db.Applications.RemoveRange(apps);
        var companies = await _db.Companies.IgnoreQueryFilters().Where(c => c.UserId == Owner).ToListAsync();
        _db.Companies.RemoveRange(companies);
        await _db.SaveChangesAsync();
        await _db.DisposeAsync();
    }

    private static JobsDbContext NewDb(Guid user)
    {
        var opts = new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options;
        return new JobsDbContext(opts, new TestCurrentUser(user));
    }

    [Fact]
    public async Task Republish_PublishesRoundZeroInvite_ForEachInterviewStageApplication_Only()
    {
        var companyId = await CreateCompanyAsync("S11 Co");
        var inInterview = await AddAppAsync(companyId, "Backend", ApplicationStatus.Interview);
        var inOffer = await AddAppAsync(companyId, "Lead", ApplicationStatus.Offer);
        var onlyApplied = await AddAppAsync(companyId, "Intern", ApplicationStatus.Applied);

        var proxy = DispatchProxy.Create<IPublishEndpoint, CapturingPublish>();
        var capture = (CapturingPublish)(object)proxy;
        var handler = new RepublishInterviewInvitesCommandHandler(_db, proxy);
        var r = await handler.Handle(new RepublishInterviewInvitesCommand(), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.Published.Should().Be(r.Value.Eligible);
        capture.Events.Should().Contain(e => e.ApplicationId == inInterview);
        capture.Events.Should().Contain(e => e.ApplicationId == inOffer);
        capture.Events.Should().NotContain(e => e.ApplicationId == onlyApplied);

        var mine = capture.Events.Where(e => e.UserId == Owner).ToList();
        mine.Should().HaveCount(2);
        mine.Should().OnlyContain(e => e.RoundNo == 0 && e.CompanyName == "S11 Co" && e.Stage == null);
    }

    private async Task<Guid> CreateCompanyAsync(string name)
    {
        var company = new Company(name, userId: Owner);
        _db.Companies.Add(company);
        await _db.SaveChangesAsync();
        return company.Id;
    }

    private async Task<Guid> AddAppAsync(Guid companyId, string role, ApplicationStatus status)
    {
        var app = new JobApplication(companyId, role, userId: Owner);
        app.MarkApplied();
        if (status is ApplicationStatus.Offer or ApplicationStatus.Accepted)
            app.ChangeStatus(ApplicationStatus.Interview); // 状态机:Applied → Interview → Offer/Accepted
        if (status != ApplicationStatus.Applied) app.ChangeStatus(status);
        _db.Applications.Add(app);
        await _db.SaveChangesAsync();
        return app.Id;
    }

    /// <summary>
    /// 捕获 IPublishEndpoint.Publish 的消息体(用 DispatchProxy 避开 MassTransit 接口的多重重载)。
    /// </summary>
    public class CapturingPublish : DispatchProxy
    {
        public List<InterviewInviteRecorded> Events { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IPublishEndpoint.Publish) && args?[0] is InterviewInviteRecorded evt)
                Events.Add(evt);
            return Task.CompletedTask;
        }
    }
}
