using FluentAssertions;
using NSubstitute;
using YourInterview.BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using YourInterview.Services.Interviews.Application;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Persistence;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>S24:GET by-application/{id}/questions —— 本投递 + 同公司条目的历史题,owner-scoped。</summary>
public sealed class S24PastQuestionsTests : IAsyncLifetime
{
    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private bool _available;

    public async Task InitializeAsync()
    {
        await using var db = NewDb(Guid.Empty);
        try { _available = await db.Database.CanConnectAsync(); TestDbGate.Check(_available); }
        catch (Exception ex) { TestDbGate.Check(false, ex); _available = false; }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static InterviewsDbContext NewDb(Guid user)
    {
        var currentUser = Substitute.For<ICurrentUser>();
        currentUser.UserId.Returns(user);
        return new InterviewsDbContext(new DbContextOptionsBuilder<InterviewsDbContext>().UseNpgsql(Cs).Options,
            currentUser);
    }

    [Fact]
    public async Task PastQuestions_ReturnOwnersSameCompanyQuestions_AndHideOtherUsers()
    {
        if (!_available) return;
        var owner = Guid.NewGuid();
        var intruder = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var appId = Guid.NewGuid();

        await using (var db = NewDb(owner))
        {
            var entry = new InterviewEntry(companyId, "S24 Co", "Backend", appId, owner);
            var round = entry.AddRound("Technical");
            entry.AddQuestion("Explain EF Core tracking S24", null, roundId: round.Id);
            db.Entries.Add(entry);

            var sibling = new InterviewEntry(companyId, "S24 Co", "Platform", Guid.NewGuid(), owner);
            sibling.AddQuestion("Design a rate limiter S24", null);
            db.Entries.Add(sibling);

            await db.SaveChangesAsync();
        }

        await using (var db = NewDb(owner))
        {
            var r = await new GetApplicationPastQuestionsQueryHandler(db).Handle(
                new GetApplicationPastQuestionsQuery(owner, appId), default);

            r.IsSuccess.Should().BeTrue();
            r.Value.Questions.Should().HaveCount(2);
            r.Value.Questions.Should().Contain(q => q.Text == "Explain EF Core tracking S24"
                && q.Stage == "Technical" && q.Scope == "application");
            r.Value.Questions.Should().Contain(q => q.Text == "Design a rate limiter S24" && q.Scope == "company");
        }

        await using (var db = NewDb(intruder))
        {
            var r = await new GetApplicationPastQuestionsQueryHandler(db).Handle(
                new GetApplicationPastQuestionsQuery(intruder, appId), default);

            r.IsSuccess.Should().BeTrue();
            r.Value.Questions.Should().BeEmpty("another user's applications must not leak questions");
        }
    }
}
