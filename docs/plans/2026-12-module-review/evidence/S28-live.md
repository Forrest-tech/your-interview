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
