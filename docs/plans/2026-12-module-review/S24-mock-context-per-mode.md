# S24: Mock context per mode

Priority **P2**. Depends on S23 and S16 (`lastActivityAt` is not needed; S16 is listed only to keep the Tracker DTOs stable). Uses S21 data.

## 1. Goal and decisions implemented
- Mock questions use the user's own data, chosen per mode:

  | Mode | Context used |
  |---|---|
  | CompanyStyle | The application's JD and the resume, plus questions from past rounds at that company |
  | WeaknessFocus | The weakest radar dimensions, plus Tech Stack cards due for review |
  | TopicDrill | The topic only |
  | FullLoop | Resume + JD + company information + pages fetched from links in the JD and the position posting |

- **Choosing an application:**
  - CompanyStyle and FullLoop **require picking a Tracker application**.
  - A mock can also be started from the application drawer or from Playbook, which fills in the application.
- **Privacy:** all context is sent only to the user's own LLM key.

## 2. Current state
- **Generation prompt** (`src/Services.Assessment/Application/MockAiOrchestration.cs:134-151`). It uses only Title, Mode, Topic/CompanyStyle and Language.
- **`MockSession`** (`AssessmentAggregates.cs:151-196`). It has no ApplicationId.
- **Context sources that already exist:**
  - **JD:** `JobApplication.JdText` and `JdSourceUrl` (`src/Services.Jobs/Domain/JobAggregates.cs:163-166`).
  - **Effective resume:** `GET applications/{id}/resume` (`JobsController.cs:630`).
  - **Company:** `Company.Profile` (`JobAggregates.cs:48-51`) and `CompanyProfileFetcher` (Wikipedia, then the company's About pages, with a private-IP guard) (`Infrastructure/Services/CompanyProfileFetcher.cs:69-115`).
  - **Page fetching:** `IJobPageFetcher.FetchPageTextAsync(url)` (`Infrastructure/Services/JobPageFetcher.cs:18-22,80+`). It accepts http and https only, blocks LinkedIn, Indeed and Glassdoor, times out after 15 s, and strips HTML. **It has no private-IP guard.**
  - **Search:** AiGateway `prep-sources/search` (Tavily or Serper) through `AiGatewayClient.SearchPrepSourcesAsync` (`src/BuildingBlocks/Ai/AiGatewayClient.cs:101`).
  - **Weakness focus:** `GET suggest` (`AssessmentHandlers.cs:587-631`) already picks the most frequent weak dimension. Knowledge `due` exists (`KnowledgeController`).
- **Service-to-service pattern:** there is no Jobs client today. The existing practice is that the frontend passes JD and resume text in the body (`InterviewPrepPlanHandlers.cs:30-33`).

## 3. Model / DB
- **Assessment migration `S24_MockSessionApplication`.** Adds `mock_sessions.ApplicationId uuid NULL` and `ContextSnapshotJson text NULL`. The snapshot stores the context actually used, for transparency and so regenerations are repeatable.
- **Jobs migration `S24_ApplicationContextCache`.** Adds table `application_context_cache` with columns ApplicationId (PK), UserId, LinksJson ([{url, title, text, fetchedAt, status}]), FetchedAt. Entries live for 24 hours.

## 4. API / backend
- **Jobs: `GET /api/jobs/applications/{id}/interview-context`** (owner only) returns `{company:{name, profile}, role, jdText, jdSourceUrl, resumeText, links:[{url,title,text,status}]}`.
  - **Links:** extract URLs from the JD text, add `JdSourceUrl` and the company website, de-duplicate, and keep at most 5.
  - **Fetching:** each link goes through `JobPageFetcher`, **hardened** with the private-IP and reserved-range check from `CompanyProfileFetcher`, redirects capped at 3, and a 1 MB size cap. Text is truncated to 8,000 characters per link.
  - **Caching:** results are cached in `application_context_cache`. `?refresh=true` forces a refetch.
- **Interviews: `GET /api/interviews/by-application/{applicationId}/questions`** returns the past question texts and stages for that application's entry, plus other entries at the same company.
- **Assessment:**
  - Create-session validation: CompanyStyle and FullLoop require `applicationId`, otherwise 400 `mock.applicationRequired`.
  - Generation builds a context bundle by mode:
    - **CompanyStyle / FullLoop:** call Jobs `interview-context` and Interviews `by-application/questions` with typed clients that **forward the user's JWT**. These are new `JobsClient` and `InterviewsClient` classes in `BuildingBlocks/ServiceClients/`, using `IHttpContextAccessor` for the bearer token and service base URLs from config `Services:Jobs` and `Services:Interviews`.
    - **WeaknessFocus:** call Analytics `/radar` with the user's JWT and take the 2 lowest dimensions from interview, or mock if interview has none. Call Knowledge `due?limit=10` for the questions.
    - **TopicDrill:** no extra context.
  - **`MockPromptBuilder`:**
    - Sections are ordered by priority with a character budget (default 24,000 characters, configurable).
    - Truncation order: link texts first, then the company profile, then the resume tail, then the JD tail.
    - The prompt tells the model to ground its questions in the JD and resume and to avoid repeating past questions.
  - The context used is saved in `ContextSnapshotJson`.
- **Compose:** Assessment needs `Services__Jobs`, `Services__Interviews`, `Services__Analytics` and `Services__Knowledge` URLs.

## 5. UI
- **Mock create dialog** (`web/src/app/features/mock/mock.component.ts`): when the mode is CompanyStyle or FullLoop, a required application picker appears (search by company or role; recent and Interview-stage applications first).
- **Context preview** (collapsible): shows which sources will be used, for example "JD ✓, Resume ✓, 3 links fetched, 2 failed", with a "Refresh links" option.
- **"Start mock" buttons:** in the Tracker application drawer and in the Playbook entry header. They open the dialog with the application filled in and the mode set to CompanyStyle.
- **Session page:** shows a "Based on: {company} · {role}" chip, and the context snapshot is viewable.
- **i18n:** `mock.context.*`, `mock.applicationRequired`.

## 6. Integration
- Service URLs must be set in compose and local config.
- Gateway: the new endpoints are ordinary authenticated routes.

## 7. Libraries and assets
- No new packages.

## 8. Tests
- **Jobs.Tests:**
  - `interview-context` returns 404 for another user.
  - URL extraction and de-duplication, capped at 5.
  - The private-IP guard blocks `127.0.0.1`, `10.x` and `169.254.x`, using a stub DNS resolver.
  - The cache is used within 24 hours, and `refresh` bypasses it.
- **Interviews.Tests:** `by-application/questions` is scoped to the owner.
- **Assessment.Tests:**
  - CompanyStyle without an `applicationId` returns 400.
  - The prompt builder respects the budget and the truncation order.
  - Each mode includes the right sections (stub the clients).
  - The snapshot is saved.
- **Playwright** `s24-mock-context.spec.ts`: from the Tracker drawer, Start mock → the dialog is prefilled → create → the session shows the "Based on" chip. Generation is mocked with `page.route`.

## 9. Done when
- [ ] CompanyStyle and FullLoop require an application, and the drawer and Playbook entry points work.
- [ ] Context per mode works, including fetching JD links with SSRF protection and a 24-hour cache.
- [ ] The prompt builder has a budget, and the context used is stored and viewable.
- [ ] Tests are green.

## 10. Risks and open items
- **Fetch quality.** Some job sites block bots. Each link's status shows in the preview, so users know what was used.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #59, `c559353f`, 2026-12-11).
- The spec table is followed: CompanyStyle does not fetch links or the company profile, and FullLoop does not read past questions.
- WeaknessFocus (the two weakest radar dimensions and knowledge cards due in 7 days) and TopicDrill (topic only) are implemented.
- Downstream calls forward the caller's JWT, not a service account, so reads stay scoped to the caller.
- The link fetcher uses a pinned, non-redirecting client with per-hop SSRF checks, a 1 MB cap, a 15 s timeout and an 8000-char text cap. The cache is 24 h and is invalidated when the candidate URL set changes.
- The prompt budget is `Mock:ContextBudgetChars` (default 24000). Truncation order: link texts, company profile, resume.
- Not done: the Playwright spec, an HTTP-level test for the 400 response, a DB-level snapshot test, and any live run against job boards or an LLM.
- Known gap: concurrent first-time cache inserts for the same application can hit the primary key. Not handled.
