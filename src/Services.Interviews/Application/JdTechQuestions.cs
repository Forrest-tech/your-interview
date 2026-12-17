using System.Text.RegularExpressions;

namespace YourInterview.Services.Interviews.Application;

/// <summary>
/// 2026-12:从 JD 里识别技术栈词,生成"概念题"(进 Tech Stack 的候选)。
/// 背景:备考报告技术问答节在没有机经/弱点题时,只给 6 道与 JD 无关的通用题(HashMap、WHERE vs HAVING…),
/// 用户"把 JD 的技术栈加进 Tech Stack"的诉求落空。这里是规则式(不依赖 AI 在线),
/// 词表命中才出题,不编造:JD 没写的技术不会出现。
/// </summary>
public static class JdTechQuestions
{
    public sealed record Item(string Tech, string Question, string Points);

    private static readonly (string Tech, string Pattern, string Question, string Points)[] Catalog =
    [
        ("React", @"\breact(?:js|\.js)?\b", "How does React decide when to re-render a component, and how do you prevent unnecessary renders?", "State/props changes trigger render; reconciliation diffs the virtual tree; memo, useMemo, useCallback and stable keys limit work; lifting state vs context trade-offs."),
        ("Redux", @"\bredux\b", "Why use Redux, and when is it the wrong tool?", "Single store, pure reducers, unidirectional flow, time-travel debugging; overkill for local or server state — prefer component state or a query library."),
        ("TypeScript", @"\btypescript\b|\bTS\b", "What does TypeScript give you over JavaScript, and where do its types stop protecting you?", "Static structural typing, generics, narrowing, utility types; types are erased at runtime so API boundaries still need validation; any/assertions defeat checking."),
        ("JavaScript", @"\bjavascript\b|\bES6\b", "Explain the JavaScript event loop and what happens with async/await under the hood.", "Call stack, microtask vs macrotask queues, promises resolve in microtasks; await suspends the function and resumes after the promise settles; unhandled rejections."),
        ("Python", @"\bpython\b", "How does Python handle concurrency, and when do you choose asyncio, threads or processes?", "GIL limits CPU-bound threads; threads for blocking I/O; asyncio for many concurrent I/O tasks; multiprocessing for CPU-bound work."),
        ("Node.js", @"\bnode(?:\.js|js)?\b", "How does Node.js handle many concurrent requests on a single thread?", "Event loop + non-blocking I/O via libuv; offload CPU work to worker threads or services; avoid blocking the loop."),
        ("Express", @"\bexpress(?:\.js|js)?\b", "How does Express middleware ordering work, and where do you put error handling and auth?", "Middleware runs in registration order; auth early, routes next, error handler last with four arguments; next(err) skips to the error handler."),
        ("Java", @"\bjava\b(?!script)", "How does the JVM manage memory, and how do you diagnose a memory leak?", "Heap generations, GC cycles, references that outlive their scope; heap dumps and profilers; common leaks: static caches, listeners, thread locals."),
        ("REST APIs", @"\brest(?:ful)?\b|\bapis?\b", "What makes an API RESTful, and how do you version and paginate one safely?", "Resources, verbs, status codes, idempotency; versioning in URL or header; cursor pagination for stable ordering; consistent error format."),
        ("Microservices", @"\bmicroservices?\b", "When do microservices help and when do they hurt? How do you handle data consistency across them?", "Independent deploys and scaling vs operational complexity; avoid distributed monolith; sagas/outbox and idempotent consumers instead of distributed transactions."),
        ("SQL", @"\bsql\b|\brelational databases?\b", "How do you find and fix a slow SQL query?", "EXPLAIN plans, missing or unused indexes, N+1 queries, selectivity, covering indexes; measure before and after."),
        ("Azure", @"\bazure\b", "How would you choose between Azure Functions, App Service and AKS for a new workload?", "Functions for event-driven bursts; App Service for simple web apps; AKS for many containers needing orchestration; weigh cost, cold starts, ops burden."),
        ("Kubernetes", @"\bAKS\b|\bkubernetes\b|\bk8s\b", "Explain how a Kubernetes deployment rolls out and how you debug a CrashLoopBackOff.", "Deployment → ReplicaSet → pods, rolling update with readiness probes; kubectl describe/logs, config/secret errors, resource limits, failing probes."),
        ("Containers", @"\bdocker\b|\bcontaineri[sz]ation\b|\bcontainers?\b", "What is the difference between a container and a VM, and how do you keep images small and safe?", "Shared kernel and namespaces vs full OS; multi-stage builds, minimal base images, non-root user, pinned versions, vulnerability scanning."),
        ("CI/CD", @"\bci/cd\b|\bcontinuous (?:integration|delivery|deployment)\b", "Describe a CI/CD pipeline you would trust for production, including rollback.", "Build → test → scan → deploy stages; trunk-based flow, feature flags, blue/green or canary, automated rollback on health signals."),
        ("OAuth / Entra ID", @"\boauth\b|\bentra\b|\bmanaged identit|\bOBO\b|\bOIDC\b|\bopenid\b", "Walk through OAuth 2.0 authorization code flow and where the on-behalf-of flow fits.", "Auth code + PKCE, tokens, scopes, refresh; OBO exchanges a user's token for a downstream API token; validate audience and issuer."),
        ("Generative AI / LLMs", @"\bgenerative ai\b|\bllms?\b|\blarge language models?\b|\bgenai\b", "How do you integrate an LLM into an enterprise application safely and reliably?", "Prompt design, grounding, structured outputs, timeouts/retries, PII controls, evaluation sets, cost and latency budgets, human fallback."),
        ("RAG", @"\brag\b|\bretrieval[- ]augmented\b|\bembeddings?\b|\bsemantic search\b", "Explain how a RAG pipeline works and how you would measure its quality.", "Chunk → embed → index → retrieve top-k → ground the prompt; reranking; measure recall of retrieval and groundedness/faithfulness of answers."),
        ("AI agents / MCP", @"\bagentic\b|\bagents?\b|\bmodel context protocol\b|\bMCP\b|\bfunction calling\b|\btool calling\b", "What is an AI agent, and how does tool/function calling work?", "LLM plans and chooses tools; the app executes them and returns results; loop until done; guard with permissions, step limits and logging; MCP standardizes tool exposure."),
        ("Copilot Studio", @"\bcopilot studio\b", "What is Microsoft Copilot Studio used for, and how do you connect it to enterprise data and APIs?", "Low-code conversational agents; topics, actions, custom connectors, knowledge sources such as SharePoint; authentication and data-loss-prevention policies."),
        ("Testing / TDD", @"\btdd\b|\btest-driven\b|\bautomated testing\b|\bunit tests?\b", "How do you decide what to unit test versus integration test, and what does TDD change?", "Fast isolated unit tests for logic, integration tests for boundaries, few end-to-end tests; TDD drives small designs and safe refactoring."),
        ("Agile", @"\bagile\b|\bscrum\b|\bkanban\b", "How do you handle a mid-sprint scope change?", "Clarify impact and priority with the product owner, trade scope not quality, make the change visible, adjust the sprint goal if needed."),
        ("Redis / caching", @"\bredis\b|\bcach(?:e|ing)\b", "How do you design a caching layer and avoid stale data?", "Cache-aside, TTLs, invalidation on writes, stampede protection, key design; know what must never be cached."),
        ("Microsoft Graph", @"\bmicrosoft graph\b|\bsharepoint\b", "How would you read SharePoint content for an application through Microsoft Graph?", "Register an app, request least-privilege scopes (delegated vs application), call Graph endpoints, handle paging and throttling."),
        ("Algorithms", @"\bdata structures?\b|\balgorithms?\b", "Pick a data structure for fast lookups with ordered iteration and justify the trade-offs.", "Hash map O(1) lookup but unordered; balanced tree gives ordered iteration O(log n); consider memory and concurrency needs."),
    ];

    private static readonly Regex[] Compiled = Catalog
        .Select(c => new Regex(c.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)))
        .ToArray();

    /// <summary>按 JD 里出现的先后顺序取最多 <paramref name="max"/> 条;JD 为空或无命中 → 空列表。</summary>
    public static IReadOnlyList<Item> From(string? jd, int max = 8)
    {
        if (string.IsNullOrWhiteSpace(jd)) return [];
        var hits = new List<(int Pos, Item Item)>();
        for (var i = 0; i < Catalog.Length; i++)
        {
            Match m;
            try { m = Compiled[i].Match(jd); } catch (RegexMatchTimeoutException) { continue; }
            if (!m.Success) continue;
            var c = Catalog[i];
            hits.Add((m.Index, new Item(c.Tech, c.Question, c.Points)));
        }
        // 特异性优先:JD 里的具体技术(React/Azure/RAG…)排在泛词(REST APIs/Agile/Algorithms)之前
        var generic = new HashSet<string> { "REST APIs", "Agile", "Algorithms", "Testing / TDD", "JavaScript" };
        return hits.OrderBy(h => generic.Contains(h.Item.Tech) ? 1 : 0).ThenBy(h => h.Pos)
            .Select(h => h.Item).Take(max).ToList();
    }
}
