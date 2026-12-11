using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using YourInterview.Services.Jobs.Application;

namespace YourInterview.Services.Jobs.Infrastructure.Services;

// ============================================================================
//  S24:面试上下文的外链抓取(JD 链接 / 投递来源页 / 公司官网)。
//
//  与 JobPageFetcher 的区别是安全加固:
//  - 每一跳(含重定向)都做 scheme / 屏蔽域名 / 内网与保留 IP 校验;
//  - 自动重定向关闭,手动跟随,最多 3 跳;
//  - 客户端走 resolve-then-connect pinning(见 Program.cs),只连校验过的公网地址;
//  - 响应体上限 1 MB,单链接 15 秒,正文截断到 8000 字符;
//  - 任何失败都返回带 status 的结果,不抛异常。
// ============================================================================

public sealed record InterviewLinkFetchResult(string Url, string? Title, string? Text, string Status,
    DateTimeOffset FetchedAt);

public interface IInterviewLinkFetcher
{
    Task<InterviewLinkFetchResult> FetchAsync(string url, CancellationToken ct);
}

/// <summary>每一跳的目标校验(无 IO 之外的副作用;resolver 仅供单测注入)。</summary>
public static class InterviewLinkGuard
{
    /// <summary>通过返回 null;否则返回 status:blocked(屏蔽站点) / unsafe(内网或保留地址) / failed(非法 scheme)。</summary>
    public static async Task<string?> CheckAsync(Uri uri, Func<string, Task<IPAddress[]>>? resolver, CancellationToken ct)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "failed";
        if (JobPageFetcher.IsBlockedHost(uri.Host)) return "blocked";
        if (!await CompanyLogoRules.IsSafeHostAsync(uri.Host, ct, resolver)) return "unsafe";
        return null;
    }
}

public sealed class InterviewLinkFetcher(IHttpClientFactory httpFactory, TimeProvider clock)
    : IInterviewLinkFetcher
{
    public const string ClientName = "InterviewLinkFetcher";
    private const int MaxRedirects = 3;
    private const int MaxBodyBytes = 1_000_000;
    private static readonly TimeSpan PerLinkTimeout = TimeSpan.FromSeconds(15);

    private static readonly Regex TitleTag = new(@"<title[^>]*>(.*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    public async Task<InterviewLinkFetchResult> FetchAsync(string url, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var current))
            return Failed(url, "failed", now);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(PerLinkTimeout);
        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                var guard = await InterviewLinkGuard.CheckAsync(current, null, cts.Token);
                if (guard is not null) return Failed(url, guard, now);

                var client = httpFactory.CreateClient(ClientName);

                using var resp = await client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                var code = (int)resp.StatusCode;
                if (code is >= 300 and < 400 && resp.Headers.Location is { } location)
                {
                    if (hop == MaxRedirects) return Failed(url, "failed", now);
                    current = new Uri(current, location);
                    continue;
                }
                if (!resp.IsSuccessStatusCode) return Failed(url, "failed", now);

                var media = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (media.Length > 0 && !media.Contains("html", StringComparison.OrdinalIgnoreCase)
                    && !media.Contains("text", StringComparison.OrdinalIgnoreCase))
                    return Failed(url, "failed", now);

                var html = await ReadCappedAsync(resp, MaxBodyBytes, cts.Token);
                var text = JobPageFetcher.ExtractText(html);
                if (string.IsNullOrWhiteSpace(text)) return Failed(url, "failed", now);

                var title = TitleTag.Match(html).Success
                    ? WebUtility.HtmlDecode(TitleTag.Match(html).Groups[1].Value).Trim() : null;
                if (title is { Length: > 200 }) title = title[..200];
                return new InterviewLinkFetchResult(url, string.IsNullOrWhiteSpace(title) ? null : title,
                    InterviewContextRules.Truncate(text), "ok", now);
            }
            return Failed(url, "failed", now);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failed(url, "timeout", now);
        }
        catch
        {
            return Failed(url, "failed", now);
        }
    }

    private static InterviewLinkFetchResult Failed(string url, string status, DateTimeOffset now)
        => new(url, null, null, status, now);

    private static async Task<string> ReadCappedAsync(HttpResponseMessage resp, int max, CancellationToken ct)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (ms.Length < max)
        {
            var want = (int)Math.Min(buffer.Length, max - ms.Length);
            var n = await stream.ReadAsync(buffer.AsMemory(0, want), ct);
            if (n == 0) break;
            ms.Write(buffer, 0, n);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }
}
