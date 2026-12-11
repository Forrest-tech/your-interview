using System.Net;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using YourInterview.BuildingBlocks.Results;
using YourInterview.Services.Jobs.Application;
using YourInterview.Services.Jobs.Domain;
using YourInterview.Services.Jobs.Infrastructure.Persistence;
using YourInterview.Services.Jobs.Infrastructure.Services;
using Xunit;

namespace YourInterview.Services.Jobs.Tests;

/// <summary>S24:投递上下文 —— URL 提取/去重/上限、SSRF 守卫、24 小时缓存、owner-only。</summary>
public sealed class S24InterviewContextTests
{
    // ---------------- 纯规则 ----------------

    [Fact]
    public void ExtractUrls_FindsLinksAndTrimsTrailingPunctuation()
    {
        var urls = InterviewContextRules.ExtractUrls(
            "Apply at https://jobs.example.test/a. Also see (https://info.example.test/b), thanks.");
        urls.Should().Equal("https://jobs.example.test/a", "https://info.example.test/b");
    }

    [Fact]
    public void CollectCandidates_OrdersSourceThenWebsiteThenJd_DedupesAndCapsAtFive()
    {
        var jd = string.Join(" ", Enumerable.Range(1, 7).Select(i => $"https://jd.example.test/{i}"));
        var list = InterviewContextRules.CollectCandidates(
            "https://jobs.example.test/posting#top", "example.test", jd);

        list.Should().HaveCount(InterviewContextRules.MaxLinks);
        list[0].Should().Be("https://jobs.example.test/posting");
        list[1].Should().Be("https://example.test/");
    }

    [Fact]
    public void CollectCandidates_DeduplicatesCaseInsensitively()
    {
        var list = InterviewContextRules.CollectCandidates(
            "https://Jobs.Example.test/x", null, "see https://jobs.example.test/x and https://JOBS.example.test/x");
        list.Should().ContainSingle();
    }

    [Theory]
    [InlineData("ftp://files.example.test/a")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    [InlineData(null)]
    public void NormalizeHttpUrl_RejectsNonHttpSchemes(string? raw)
        => InterviewContextRules.NormalizeHttpUrl(raw).Should().BeNull();

    [Fact]
    public void NormalizeHttpUrl_AddsHttpsToBareHost()
        => InterviewContextRules.NormalizeHttpUrl("example.test/careers").Should().Be("https://example.test/careers");

    [Fact]
    public void Cache_IsFreshWithin24Hours_AndStaleAfter()
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var cache = new ApplicationContextCache(Guid.NewGuid(), Guid.NewGuid(), "[]", t0);
        cache.IsFresh(t0.AddHours(23)).Should().BeTrue();
        cache.IsFresh(t0.AddHours(25)).Should().BeFalse();
    }

    // ---------------- SSRF 守卫(无网络:解析用桩) ----------------

    private static Task<IPAddress[]> Resolve(params string[] ips)
        => Task.FromResult(ips.Select(IPAddress.Parse).ToArray());

    [Theory]
    [InlineData("http://127.0.0.1/x")]
    [InlineData("http://10.1.2.3/x")]
    [InlineData("http://169.254.169.254/latest")]
    public async Task Guard_BlocksLiteralPrivateAddresses(string url)
    {
        var status = await InterviewLinkGuard.CheckAsync(new Uri(url), null, default);
        status.Should().Be("unsafe");
    }

    [Fact]
    public async Task Guard_BlocksDomainThatResolvesToPrivateAddress()
    {
        var status = await InterviewLinkGuard.CheckAsync(new Uri("https://evil.test/x"),
            _ => Resolve("10.0.0.5"), default);
        status.Should().Be("unsafe");
    }

    [Fact]
    public async Task Guard_BlocksWhenAnyResolvedAddressIsPrivate()
    {
        var status = await InterviewLinkGuard.CheckAsync(new Uri("https://mixed.test/x"),
            _ => Resolve("93.184.216.34", "127.0.0.1"), default);
        status.Should().Be("unsafe");
    }

    [Fact]
    public async Task Guard_AllowsPublicAddress()
    {
        var status = await InterviewLinkGuard.CheckAsync(new Uri("https://public.test/x"),
            _ => Resolve("93.184.216.34"), default);
        status.Should().BeNull();
    }

    [Fact]
    public async Task Guard_BlocksJobBoardsThatCannotBeFetched()
    {
        var status = await InterviewLinkGuard.CheckAsync(new Uri("https://www.linkedin.com/jobs/view/1"), null, default);
        status.Should().Be("blocked");
    }

    [Fact]
    public async Task Fetcher_ReturnsUnsafeForPrivateLiteral_WithoutNetwork()
    {
        var fetcher = new InterviewLinkFetcher(new ThrowingFactory(), TimeProvider.System);
        var r = await fetcher.FetchAsync("http://127.0.0.1:5263/api", default);
        r.Status.Should().Be("unsafe");
        r.Text.Should().BeNull();
    }

    private sealed class ThrowingFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("must not be called");
    }

    // ---------------- 归属与缓存(需测试库;不可达时门控跳过) ----------------

    private static readonly string Cs =
        Environment.GetEnvironmentVariable("TEST_DB_CONNECTION")
        ?? "Host=localhost;Port=5434;Database=yourinterview;Username=postgres;Password=postgres";

    private sealed class CountingFetcher : IInterviewLinkFetcher
    {
        public int Calls;
        public Task<InterviewLinkFetchResult> FetchAsync(string url, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new InterviewLinkFetchResult(url, "T", "Body text", "ok", DateTimeOffset.UtcNow));
        }
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>仅服务 GetEffectiveResumeQuery(本测试不挂简历);其他请求不应出现。</summary>
    private sealed class ResumeOnlySender : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct = default)
        {
            if (request is GetEffectiveResumeQuery)
                return Task.FromResult((TResponse)(object)Result.Success(new EffectiveResumeDto("none", null)));
            throw new NotSupportedException(request.GetType().Name);
        }
        public Task Send<TRequest>(TRequest request, CancellationToken ct = default) where TRequest : IRequest
            => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task Publish(object notification, CancellationToken ct = default) => throw new NotSupportedException();
        public Task Publish<TNotification>(TNotification notification, CancellationToken ct = default)
            where TNotification : INotification => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request,
            CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private static JobsDbContext NewDb(Guid user)
        => new(new DbContextOptionsBuilder<JobsDbContext>().UseNpgsql(Cs).Options, new TestCurrentUser(user));

    private static async Task<(Guid AppId, Guid CompanyId)> SeedApplicationAsync(Guid user, string jdText)
    {
        await using var db = NewDb(user);
        var c = await new CreateCompanyCommandHandler(db).Handle(
            new CreateCompanyCommand(user, "S24 Co " + Guid.NewGuid().ToString("N")[..6], "example.test",
                null, null, null, null), default);
        c.IsSuccess.Should().BeTrue(c.Error.Description);
        var a = await new CreateApplicationCommandHandler(db).Handle(
            new CreateApplicationCommand(user, c.Value, "Backend", null, "https://jobs.example.test/1",
                null, null, null, null, JdText: jdText), default);
        a.IsSuccess.Should().BeTrue(a.Error.Description);
        return (a.Value, c.Value);
    }

    [Fact]
    public async Task InterviewContext_OtherUsersApplication_IsNotFound()
    {
        var owner = Guid.NewGuid();
        var intruder = Guid.NewGuid();
        var (appId, _) = await SeedApplicationAsync(owner, "JD https://jobs.example.test/1");
        await using var db = NewDb(intruder);
        var handler = new GetInterviewContextQueryHandler(db, new ResumeOnlySender(), new CountingFetcher(),
            new MutableClock(DateTimeOffset.UtcNow));

        var r = await handler.Handle(new GetInterviewContextQuery(intruder, appId), default);

        r.IsFailure.Should().BeTrue();
        r.Error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task InterviewContext_UsesCacheWithin24Hours_AndRefreshBypassesIt()
    {
        var user = Guid.NewGuid();
        var (appId, _) = await SeedApplicationAsync(user, "JD https://jobs.example.test/1 and https://info.example.test/2");
        var fetcher = new CountingFetcher();
        var clock = new MutableClock(DateTimeOffset.UtcNow);
        await using var db = NewDb(user);
        var handler = new GetInterviewContextQueryHandler(db, new ResumeOnlySender(), fetcher, clock);

        var first = await handler.Handle(new GetInterviewContextQuery(user, appId), default);
        first.IsSuccess.Should().BeTrue();
        first.Value.Links.Should().HaveCount(3); // source + website + one distinct JD URL
        var callsAfterFirst = fetcher.Calls;

        clock.Now = clock.Now.AddHours(2);
        await handler.Handle(new GetInterviewContextQuery(user, appId), default);
        fetcher.Calls.Should().Be(callsAfterFirst, "fresh cache must be reused");

        await handler.Handle(new GetInterviewContextQuery(user, appId, Refresh: true), default);
        fetcher.Calls.Should().BeGreaterThan(callsAfterFirst, "refresh must bypass the cache");

        clock.Now = clock.Now.AddHours(30);
        var before = fetcher.Calls;
        await handler.Handle(new GetInterviewContextQuery(user, appId), default);
        fetcher.Calls.Should().BeGreaterThan(before, "an expired cache must be refetched");
    }

    [Fact]
    public async Task InterviewContext_WithoutLinks_NeverFetches()
    {
        var user = Guid.NewGuid();
        var (appId, _) = await SeedApplicationAsync(user, "JD https://jobs.example.test/1");
        var fetcher = new CountingFetcher();
        await using var db = NewDb(user);
        var handler = new GetInterviewContextQueryHandler(db, new ResumeOnlySender(), fetcher,
            new MutableClock(DateTimeOffset.UtcNow));

        var r = await handler.Handle(new GetInterviewContextQuery(user, appId, IncludeLinks: false), default);

        r.IsSuccess.Should().BeTrue();
        r.Value.Links.Should().BeEmpty();
        fetcher.Calls.Should().Be(0);
    }
}
