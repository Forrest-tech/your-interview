# S21 live verification

Status: **NOT RUN.** No end-to-end check was performed against a running stack. Nothing below is a claim of live behaviour.

## Why not run

- The only stack currently running on this machine (`yourinterview-gateway`, `yourinterview-analytics`, `yourinterview-assessment`, and the rest) connects to the **real** database on port 5432. It was not used, because submitting scores through it would write to real user data.
- The test-stack overlay (`docker-compose.test.yml`, S00 / PREREQUISITES P1) is on `develop-new-features`, not on this branch's base (`main` @ `87e9dfe`). Bringing up a test stack from this branch would mean porting that overlay first.
- The test Postgres container `yourinterview-postgres-test` (port 5434) is running and has the service schemas. Only the Assessment publisher harness tests were run against it (see below).

## Substitute evidence (unit and harness level)

| Check | Result |
|---|---|
| Assessment publishes `MockAnswerScored` on scoring; `PracticeTakeScored` on saving a practice score (MassTransit test harness, test DB 5434) | `S21ScorePublisherTests` 3/3 passed |
| Interviews publishes `InterviewAnalysisCompleted` with six dimensions from the analysis-applied event | `S21InterviewAnalysisPublishTests` 2/2 passed |
| Analytics consumers write the right source, skip nulls, skip speaking dimensions for text answers, are idempotent on redelivery, and the radar takes the latest value per source | `S21AbilityEventsTests` (16 test cases) inside Analytics 98/98 |

## Still to do for a live check

1. Bring up a test stack with `docker compose -p yi-test -f docker-compose.yml -f docker-compose.test.yml up -d --build --wait` on this branch, once the S00 overlay is available here.
2. Create a mock session and question for a test user, then score the question with `POST /api/assessment/sessions/{id}/questions/{qid}/score`. Expect `GET /api/analytics/radar?source=mock` to show the six dimensions with `hasData=true`, and expect `pronunciation` and `fluency` to be `hasData=false` (text answer).
3. Save a practice score with `POST /api/assessment/recordings/{id}/score`. Expect `GET /api/analytics/radar?source=practice` to show pronunciation and fluency.
4. Screenshot the Analytics page radar with agent-browser.

The Playwright spec `web/e2e/s21-radar-sources.spec.ts` is written but was **not run**. It mocks the analytics responses and still logs in through the gateway at `E2E_API` (default `127.0.0.1:5200`), so it must not be pointed at the real stack.
