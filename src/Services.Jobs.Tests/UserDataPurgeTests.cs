using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>
/// S08 账号清理(Jobs,真测试库 5434):一名用户的申请、公司、简历、求职信、问答库、收藏、沟通记录等全部清空,
/// 另一用户不受影响;重复投递幂等;回报 UserDataPurged(jobs)。
/// </summary>
public sealed class UserDataPurgeTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private bool _available;

    public async Task InitializeAsync()
    {
        await using var db = NewDb(null);
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        await using var db = NewDb(null);
        var ids = new[] { _owner, _other };
        await db.Favorites.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.ApplicationQuestions.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.Communications.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.AnswerTemplates.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.ResumeFiles.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.CoverLetters.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.Resumes.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.Applications.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
        await db.Companies.IgnoreQueryFilters().Where(x => ids.Contains(x.UserId)).ExecuteDeleteAsync();
    }

    private static JobsDbContext NewDb(Guid? currentUser)
        => new(new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options,
            currentUser is null ? null : new TestCurrentUser(currentUser.Value));

    private async Task SeedAsync(Guid user)
    {
        await using var db = NewDb(user);
        var company = new Company("S08-" + Guid.NewGuid().ToString("N")[..8], userId: user);
        db.Companies.Add(company);
        await db.SaveChangesAsync();
        var app = new JobApplication(company.Id, "S08 Role", userId: user);
        db.Applications.Add(app);
        db.Favorites.Add(new ApplicationFavorite(user, app.Id));
        db.ApplicationQuestions.Add(new ApplicationQuestion(user, app.Id, "Why us?", 0));
        db.AnswerTemplates.Add(new ApplicationAnswerTemplate(user, "general", "Tell me", "About me", 0));
        db.Communications.Add(new ApplicationCommunication(app.Id, "email", "subj", "body",
            null, null, DateTimeOffset.UtcNow, user));
        db.Resumes.Add(new UserResume(user, "resume body"));
        await db.SaveChangesAsync();
        db.ResumeFiles.Add(new ResumeFile(user, "r.pdf", "application/pdf", new byte[] { 1, 2, 3 }, "text"));
        await db.SaveChangesAsync();
    }

    private async Task<int> CountAsync(Guid user)
    {
        await using var db = NewDb(null);
        return await db.Companies.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.Applications.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.Favorites.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.ApplicationQuestions.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.AnswerTemplates.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.Communications.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.Resumes.IgnoreQueryFilters().CountAsync(x => x.UserId == user)
             + await db.ResumeFiles.IgnoreQueryFilters().CountAsync(x => x.UserId == user);
    }

    [Fact]
    public async Task Purge_RemovesOnlyTargetUser_AndIsIdempotent()
    {
        if (!_available) return;
        await SeedAsync(_owner);
        await SeedAsync(_other);
        var otherBefore = await CountAsync(_other);
        (await CountAsync(_owner)).Should().BeGreaterThan(0);

        var publish = Substitute.For<IPublishEndpoint>();
        await using var db = NewDb(null);
        var consumer = new JobsUserDataPurgeConsumer(db, publish, NullLogger<JobsUserDataPurgeConsumer>.Instance);

        var first = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        first.Service.Should().Be(PurgeServices.Jobs);
        first.RowsDeleted.Should().BeGreaterThan(0);
        (await CountAsync(_owner)).Should().Be(0);
        (await CountAsync(_other)).Should().Be(otherBefore);

        var second = await consumer.HandleAsync(new UserDataPurgeRequested(_owner, DateTimeOffset.UtcNow), default);
        second.RowsDeleted.Should().Be(0);
        await publish.Received(2).Publish(Arg.Any<UserDataPurged>(), Arg.Any<CancellationToken>());
    }
}
