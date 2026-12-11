namespace YourInterview.Services.Jobs.Domain;

/// <summary>
/// S24:面试上下文的链接抓取缓存(每条投递一行,24 小时有效)。
///
/// 为什么独立成表而不是塞进 JobApplication:抓取结果是派生数据(可随时重抓),
/// 不参与投递的并发令牌与状态机;独立表让 refresh 只动缓存、不 bump 投递版本。
/// 缓存键含候选 URL 集合:JD 改了链接 → 候选集合变 → 即使未过期也重抓。
/// 归属:UserId 冗余列,查询恒带 (ApplicationId, UserId) 谓词。
/// </summary>
public sealed class ApplicationContextCache
{
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    private ApplicationContextCache() { }

    public ApplicationContextCache(Guid applicationId, Guid userId, string linksJson, DateTimeOffset fetchedAt)
    {
        ApplicationId = applicationId;
        UserId = userId;
        LinksJson = linksJson;
        FetchedAt = fetchedAt;
    }

    public Guid ApplicationId { get; private set; }
    public Guid UserId { get; private set; }
    /// <summary>[{url,title,text,fetchedAt,status}] JSON 数组。</summary>
    public string LinksJson { get; private set; } = "[]";
    public DateTimeOffset FetchedAt { get; private set; }

    public void Replace(string linksJson, DateTimeOffset fetchedAt)
    {
        LinksJson = linksJson;
        FetchedAt = fetchedAt;
    }

    public bool IsFresh(DateTimeOffset now) => now - FetchedAt < Ttl;
}
