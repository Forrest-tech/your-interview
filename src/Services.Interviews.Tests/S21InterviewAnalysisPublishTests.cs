using System.Reflection;
using FluentAssertions;
using MassTransit;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using YourInterview.BuildingBlocks.Persistence;
using YourInterview.Services.Interviews.Domain;
using YourInterview.Services.Interviews.Infrastructure.Services;
using YourInterview.SharedContracts.Events;
using Xunit;

namespace YourInterview.Services.Interviews.Tests;

/// <summary>
/// S21(module-review 2026-12):分析结果落库(ApplyAnalysis)→ 发布 InterviewAnalysisCompleted。
/// 六维取自条目级分数;SentenceIntegrity 面试条目不产出 → 恒为 null;
/// 文本模式(pronunciation=null)时发音维度保持 null,交由 Analytics 跳过。
/// </summary>
public sealed class S21InterviewAnalysisPublishTests
{
    private static InterviewAnalysisAppliedDomainEvent AnalyseEntry(Guid owner, int? pronunciation)
    {
        var e = new InterviewEntry(Guid.NewGuid(), "Acme", "Senior .NET Developer", userId: owner);
        e.AttachAsset(AssetKind.Text, "notes.txt", "text/plain", 10, null, null, transcriptText: "hello");
        e.StartAnalysis();
        e.ClearDomainEvents();
        e.ApplyAnalysis(80, pronunciation, 75, 78, 82, 79, null);
        return e.DomainEvents.OfType<InterviewAnalysisAppliedDomainEvent>().Single();
    }

    [Fact] // 主路径:六维全部带出,UserId 与条目 id 正确,SentenceIntegrity 为 null
    public async Task ApplyAnalysis_PublishesInterviewAnalysisCompleted_WithAllSixDimensions()
    {
        var owner = Guid.NewGuid();
        var domain = AnalyseEntry(owner, pronunciation: 70);

        var proxy = DispatchProxy.Create<IPublishEndpoint, OutcomeWritebackTests.CapturePublishProxy>();
        var capture = (OutcomeWritebackTests.CapturePublishProxy)proxy;
        var publisher = new InterviewsIntegrationEventPublisher(proxy,
            NullLogger<InterviewsIntegrationEventPublisher>.Instance);

        await publisher.Handle(new DomainEventNotification<InterviewAnalysisAppliedDomainEvent>(domain), default);

        var sent = capture.Published.OfType<InterviewAnalysisCompleted>().Single();
        sent.InterviewEntryId.Should().Be(domain.EntryId);
        sent.UserId.Should().Be(owner);
        sent.Pronunciation.Should().Be(70);
        sent.Fluency.Should().Be(75);
        sent.Structure.Should().Be(78);
        sent.TechnicalDepth.Should().Be(82);
        sent.Relevance.Should().Be(79);
        sent.SentenceIntegrity.Should().BeNull();
        sent.AnalysedAt.Should().NotBe(default);
    }

    [Fact] // boundary:文本模式无发音 → 发布的 Pronunciation 为 null(不记 0)
    public async Task ApplyAnalysis_TextMode_PronunciationStaysNull()
    {
        var owner = Guid.NewGuid();
        var domain = AnalyseEntry(owner, pronunciation: null);

        var proxy = DispatchProxy.Create<IPublishEndpoint, OutcomeWritebackTests.CapturePublishProxy>();
        var capture = (OutcomeWritebackTests.CapturePublishProxy)proxy;
        var publisher = new InterviewsIntegrationEventPublisher(proxy,
            NullLogger<InterviewsIntegrationEventPublisher>.Instance);

        await publisher.Handle(new DomainEventNotification<InterviewAnalysisAppliedDomainEvent>(domain), default);

        capture.Published.OfType<InterviewAnalysisCompleted>().Single().Pronunciation.Should().BeNull();
    }
}
