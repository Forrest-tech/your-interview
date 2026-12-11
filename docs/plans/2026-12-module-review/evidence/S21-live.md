# S21 live verification

Status: **PARTIAL.** The API-level live flows ran against an isolated compose stack and passed for the mock and practice sources. The browser flows (Analytics radar screenshots) did not run. The interview source did not run. Playwright cannot run locally, so `web/e2e/s21-radar-sources.spec.ts` was not run.

## Environment

- Compose project `yi-s21live` with an overlay that is kept outside the repo. Every container is named `s21live-*`. Nothing is published except the gateway on `127.0.0.1:5210`. Postgres and RabbitMQ publish no host ports.
- Every service's `ConnectionStrings__*` points at the project's own `postgres` (internal network). The owner's 5432 database and the 5434 test database were not touched.
- The gateway's `/api/...` was reached from the host on port 5210. Login used the test admin from the environment file, through `/api/auth/login`. Logto was not started.
- Images were built from this branch. Platform: linux/arm64 on Docker 29.
- Teardown: `docker compose -p yi-s21live down` (no `-v`). The project containers and network were removed. Named volumes `yi-s21live_*` remain on disk, and can be removed with `docker volume rm` if the owner wants them gone.

## Defect found and fixed during the live check

- **Assessment published nothing in the compose stack.** `src/Services.Assessment/appsettings.json` sets `Messaging:Enabled=false` (a default for bare-host runs without RabbitMQ). Compose did not override it. The shared extension then registers a no-op `IPublishEndpoint`, so `MockAnswerScored` and `PracticeTakeScored` were silently dropped. Evidence before the fix: the Assessment container had no RabbitMQ connection, `analytics.processed_events` stayed at 0, and the mock radar stayed empty after a scored question.
- **Fix:** `docker-compose.yml`, assessment service: `Messaging__Enabled: "true"`, with a comment. Verified in the merged config and in the running container after recreate.
- Interviews and Knowledge already set `Messaging:Enabled=true` in their appsettings. AiGateway also sets it to false, but it does not publish any S21 event, so it was left alone.

## Live results (API, isolated stack)

| Flow | Request | Result |
|---|---|---|
| Mock score | `POST /api/assessment/sessions` (TopicDrill), `POST .../questions`, `POST .../answer` (text), `POST .../score` (sentenceIntegrity 70, structure 80, technicalDepth 60, relevance 75) | 201 / 200 / 204 / 204 |
| Mock radar | `GET /api/analytics/radar?source=mock` after the event | sentenceIntegrity 70, structure 80, technicalDepth 60, relevance 75, all `hasData=true`. pronunciation and fluency `hasData=false` (text answer, as specified) |
| Practice score | `PUT /api/assessment/materials` (one material), `POST /api/assessment/materials/{id}/recordings` (1 s WAV), `POST /api/assessment/recordings/{id}/score` (pron 82, fluency 74) | 200 / 201 / 200 |
| Practice radar | `GET /api/analytics/radar?source=practice` | pronunciation 82 and fluency 74 `hasData=true`. Other dimensions `hasData=false` |
| Source separation | `GET /api/analytics/radar` (all sources) | mock and practice values are kept apart. Interview and knowledge are empty |

## Not run, with substitutes

- **Interview source.** `InterviewAnalysisCompleted` needs a real audio analysis, which needs Azure Speech and an LLM key. Neither is available here. The substitute is the earlier harness test (`S21InterviewAnalysisPublishTests`, 2/2) and the Analytics consumer tests. The live path was not exercised.
- **Browser flows and screenshots.** The Analytics page (source chips, "no data" labels, radar overlay) was not checked live. The test admin password could not be supplied to the built-in browser, so no UI login was done and no `evidence/S21-live-*.png` was captured. The Angular dev server ran on `127.0.0.1:4310` with a proxy to 5210 and was stopped at teardown.
- **Playwright** `web/e2e/s21-radar-sources.spec.ts` was not run. Playwright cannot run locally.
- **Mock question generation** (`/generate`) uses the LLM and was not run. Manual question creation was used instead.

## Checks on the branch

- `web`: `npx tsc --noEmit`, `npx jest`, `node tools/check-templates.mjs`, `npx ng build` (run for the S20 change on the same branch).
- Backend: no C# code changed. The only backend-adjacent change is `docker-compose.yml`.
