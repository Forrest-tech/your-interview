# S28 live check (isolated stack)

## Isolation
- Compose project: `s28live` (not `yi-test`, not the real `your-interview` stack).
- Gateway: `127.0.0.1:5290`. Frontend dev server: `127.0.0.1:4390` (proxy `/api` and `/hubs` to 5290).
- No host ports for Postgres or RabbitMQ. All service connection strings point at the in-network `postgres` host. The real Postgres on 5432 and the gateway on 5200 were not touched.
- Backend images: existing local `yi-test-*` images (built 3 hours earlier from the workspace). S28 changes no backend code, so they were reused rather than rebuilt.
- Overrides used for the live stack: `Credentials__AllowDevKey=true` on aigateway (Development, empty DB), `GATEWAY_AUTH_PERMIT_PER_MINUTE=1000` on the gateway (rate limit between test logins). Both are isolated-stack only.
- Overrides file and env file are kept outside the repo (scratchpad), not committed.

## Page load (`S28-live.png` set, headless Chromium, signed-in test user)
Script: seeded one application (`POST /api/jobs/applications/smart-add`, 200) and one interview entry (`POST /api/interviews`, 201), then opened each page.

| Page | Final path | Heading | /api calls | Non-2xx /api | Error banner |
|---|---|---|---|---|---|
| Tracker | /tracker | Tracker | 200 auth/me, 200 jobs/applications, 200 jobs/favorites, 200 jobs/stats | 404 interviews/by-applications | none |
| Playbook | /playbook | Playbook | 200 interviews, companies, rounds/upcoming, star-stories, stats | none | none |
| Analytics | /analytics | Analytics | 200 analytics/dashboard, ability/trend, auth/me | 404 analytics/funnel | none |

Screenshots: `S28-live-tracker.png`, `S28-live-playbook.png`, `S28-live-analytics.png` (this directory).

The two 404s are on endpoints whose client methods S28 did not change (`getEntryLinksByApplications`, `AnalyticsApiService.funnel`). The route exists in source but returns 404 on this stack, consistent with unmerged feature branches. Not caused by S28; not fixed here.

## Existing Playwright suite against the stack
Command: `E2E_API=http://127.0.0.1:5290 E2E_WEB=http://127.0.0.1:4390 npx playwright test --reporter=list` (web/).
- First run: 17 passed, 1 skipped, 8 failed. Seven failures were gateway HTTP 429 (auth rate limit, environmental). Raised the isolated gateway limit and reran.
- Final run: **23 passed, 1 skipped, 2 failed**.
  - `s11-auto-entry` (auto Playbook entry on Interview): requires the S11 backend, not on this base.
  - `s22-funnel-mastery`: `/api/analytics/funnel` 404 (see above).
- Both failing specs are outside the API paths S28 moved.

## Scope of this evidence
The page-load and Playwright results above were taken on the S28 commit before merging `develop-new-features` (2752d972). After that merge, tsc, `ng build`, check-templates and Jest were rerun and pass. The live page-load was not repeated on the merged tree.

## Teardown
`docker compose -p s28live down` (without `-v`), run after this file was written.

---

## 2026-12-11 re-run: s11-auto-entry and s22-funnel-mastery (branch `fix/s28-s11-live`)

### Root cause
Both failures were a stale live stack, not missing code.
- **s11-auto-entry.** The S11 code is on `develop-new-features` (commit `bc1b140c`, an ancestor of `origin/develop-new-features`). The Jobs raise for status → Interview with `RoundNo=0` is present (`JobAggregates.cs:338`). The Interviews consumer `InterviewInviteRecordedConsumer` (`Services.Interviews/Application/EventConsumers.cs`) creates the entry, and `GET /api/interviews/by-applications` exists (`InterviewsController.cs:73`). The S28 stack predates S11.
- **s22-funnel-mastery.** `[HttpGet("funnel")]` is at `Services.Analytics/Api/AnalyticsController.cs:63`. The 404 came from an image built before S22. The route answers 401 without a token and 200 with one on a fresh build.

### Isolated stack
- Compose project `yi-s28live`, built from this branch (`fix/s28-s11-live`, based on `origin/develop-new-features` at `cc8ebc4c`). Overrides in a scratchpad copy of `docker-compose.yml`, outside the repo: container names prefixed `yi-s28live-`, all `ConnectionStrings__*` pointed at the in-network `postgres` host (not the host's 5432), Postgres and RabbitMQ not published on the owner's ports, gateway on `127.0.0.1:5390`.
- Frontend: `ng serve` on `127.0.0.1:4390`, proxying `/api` and `/hubs` to `127.0.0.1:5390` through a scratchpad proxy file.
- Env: `GATEWAY_ALLOW_DEV_ROUTES=true`, `GATEWAY_AUTH_PERMIT_PER_MINUTE=1000`.
- Not started: logto, ocr-service, analysis-worker (not needed for these flows).
- Owner stack (`yourinterview-postgres`, `yourinterview-gateway`, `yourinterview-rabbit`, `yourinterview-postgres-test`) was not touched. Teardown: `docker compose -p yi-s28live down -v`, which removed only the project's volumes and network.

### Results
- `npx playwright test e2e/s11-auto-entry.spec.ts e2e/s22-funnel-mastery.spec.ts`: **2 passed, 0 failed** (the full suite was not rerun in this pass).
- curl on the same stack: `GET /api/analytics/funnel` → 200 with auth (stages Applied, Screen, Interview, Offer, Accepted). A new application moved to Interview → `204`. `GET /api/interviews/by-application/{id}` → 200 with a new entry id. `GET /api/interviews/by-applications?ids=` → `[{applicationId, entryId}]`, the same entry.

### Code change
None. Nothing in the source needed fixing. The fix is to rebuild the live stack from the current branch before running the S28 suite.

### Not verified
- The S28 full-suite run (23 passed, 1 skipped, 2 failed) was not repeated. Its page-load evidence still reflects the earlier stack.
- The S11 backfill (`POST /api/jobs/maintenance/republish-interview-invites`) and the real database were not checked. This was an isolated, empty database.
