# S22 live check: funnel meanings and mastery aggregation

Date: 2026-12-10. Branch `feature/s22-funnel-mastery`, based on `origin/develop-new-features` @ `c20bca1`.

## Setup (isolated from the real stack)
- Compose project `yi-s22` ran `rabbitmq identity jobs analytics gateway` only (`--no-deps`). No real container (`yourinterview-*`, `yi-test`) was touched. Containers were named `yi-s22-*`.
- Own RabbitMQ on 127.0.0.1:5680 (management 15680). Gateway on 127.0.0.1:5231. The real gateway on 5200 and the real DB on 5432 were not used.
- Services used the test DB server (`yourinterview-postgres-test`, 5434), database `yourinterview` (shared with the S07 precedent). Migration `S22_StageReached` applied on analytics startup.
- Override file kept outside the repo. `.env` was passed by path (`--env-file`); no values printed.
- Angular dev server on 127.0.0.1:4217, proxy to 5231 (outside the repo, stopped afterwards).

## Results

| # | Check | Result |
|---|---|---|
| 1 | `GET /api/jobs/internal/status-history` via gateway (no Service token) | 404 `gateway.routeNotFound` (internal path not forwarded) |
| 2 | Admin login via gateway | 200 |
| 3 | Scenario: company + 2 applications created as Applied, both moved to Interview, app A moved back (Interview → Paused → Applied) | all transitions 200/204 |
| 4 | `GET /api/analytics/funnel` after events were consumed (run 2, after the consumer fix) | Applied reached 4 / current 2; Screen reached 4 / current 0 / conversion 100%; Interview reached 4 / current 2 / conversion 100%; Offer 0 / 0 / 0%; Accepted 0 / 0 |
| 5 | Tracker stats `byStatus` (same moment) | Applied 2, Interview 2 (matches funnel current) |
| 6 | reached ≥ current for every stage | holds |
| 7 | Playwright `e2e/s22-funnel-mastery.spec.ts` (scratch config without the global health gate, because the isolated stack has no interviews/knowledge services) | 1 passed. Asserts the funnel API invariant, the analytics card header "曾到达 / 转化率 / 当前" and note, and the dashboard `.band-current` label "当前在各阶段的投递数" |

Note on the run-1 result: before the fix below, the first run showed Interview reached 1. The events were still being retried, so the read happened early. The RabbitMQ log showed all 6 `JobApplicationStatusChanged` events recorded in `analytics.processed_events`, and both applications had Interview rows once retries finished.

## Defect found and fixed during the live check
- Symptom: `23505 duplicate key ... PK_application_stage_reached` and MassTransit retries (3 per message).
- Cause: two status events for the same application (for example a create event and an implied Applied) were consumed concurrently. Both passed the `AnyAsync` check and inserted the same (user, application, stage) row.
- Fix: `UseConcurrentMessageLimit(1)` on `JobApplicationStatusChangedConsumer` (Analytics `Program.cs`). Result after the rebuild: 0 occurrences of `23505` and 0 `R-RETRY` lines in the analytics log for the second scenario run.

## Container stability note
`yi-s22-analytics` restarted 8 times while the test DB was briefly missing (coordinator report) and during a force-recreate. It was healthy at the end of the run with no new restarts after the DB was restored.

## Teardown
`docker compose -p yi-s22 -f docker-compose.yml -f <override> down` (no `-v`, volumes kept). Result is recorded in the final report.

## Automated test evidence
- `Services.Analytics.Tests` 121/121 (includes the new `S22FunnelMasteryTests`).
- `Services.Jobs.Tests` 518/518 (`S22StatusHistoryTests` 3 new cases; DB-gated cases ran against test DB 5434).
- `Services.Identity.Tests` 100/100 (Service role gains `jobs.internal.read`).
- `Services.Gateway.Tests` 9/9 (2 new internal-path cases).
- Web: `npx tsc --noEmit` 0 errors. `npm test` 70/70 suites, 1191/1191 tests (incl. 6 `funnel.helpers.spec.ts`). `npx ng build` passed. `node tools/check-templates.mjs` passed.
