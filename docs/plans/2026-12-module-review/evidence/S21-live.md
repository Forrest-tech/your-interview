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

---

## 2026-12-11 · S21 finish (branch `feature/s21-radar-finish`)

Status after this section: **PARTIAL, with the interview source marked EXTERNAL.** The browser flows and the Playwright spec now ran against a live stack. The interview source still needs real Azure Speech and LLM keys, which this environment does not have. The 2026-11 section above stays as the record of the earlier API run.

### Isolated stack

- Compose project `yi-s21finish`, with the overlay kept outside the repo at `/private/tmp/claude-501/s/106071475701/scratchpad/s21finish-overlay.yml`. It resets the fixed container names and the owner's host ports (5432, 5672, 15672, 5200). The gateway is published only on `127.0.0.1:5210`. Dev server on `127.0.0.1:4310`, proxying to 5210.
- Every service's `ConnectionStrings__*` is overridden to the project's own `postgres` service. The base file's anchor points all services at `host.docker.internal:5432`, which is the owner's real database. This is by design in `docker-compose.yml` (ticket 93), but it means a plain `docker compose up` writes to the host Postgres. The overlay prevents that for this run.
- Started services: postgres, rabbitmq, identity, jobs, interviews, knowledge, assessment, analytics, aigateway, gateway. Not started: logto, ocr-service, analysis-worker.
- Ports 5432, 5434, 5672, 15672, 5200 and 4200 belong to the owner's stack. They were not used or stopped.
- Teardown: `docker compose -p yi-s21finish ... down -v` completed with exit 0. Its volumes and network are removed. The owner's `yourinterview-*` containers were left running.

### Seed and API check (live, isolated)

- Text mock answer scored (sentenceIntegrity 70, structure 80, technicalDepth 60, relevance 75). Practice recording scored (pronunciation 82, fluency 74).
- `GET /api/analytics/radar` after the events:
  - interview: all six dimensions `hasData=false` (not run, EXTERNAL).
  - mock: the four text dimensions `hasData=true`. Pronunciation and fluency `hasData=false`, as specified for text answers.
  - practice: pronunciation and fluency `hasData=true`. The other four `hasData=false`.
  - knowledge: all `hasData=false`.

### Playwright `web/e2e/s21-radar-sources.spec.ts`

- Run with `E2E_API=http://127.0.0.1:5210 E2E_WEB=http://127.0.0.1:4310`. Result: **1 passed** (1.4 s). Playwright is runnable here because `npm ci` installed it. The bundled Chromium was not downloaded. The run used the local Google Chrome through a temporary config, which was deleted afterwards.
- The spec mocks the dashboard response. The live capture below covers the unmocked data.

### Browser live capture (`/analytics`, real API data, admin account)

- Source chips: Interview ("no data", disabled), Mock (pressed), Practice (pressed), Knowledge ("no data", disabled).
- No-data list: "Mock: Pronunciation · Fluency — no data", "Practice: Sentence Integrity · Structure · Technical Depth · Relevance — no data".
- Overlay: Mock and Practice are drawn on one radar with the legend. Screenshots:
  - `evidence/S21-live-2026-12-11-analytics-default-fixed.png`
  - `evidence/S21-live-2026-12-11-analytics-overlay-fixed.png`
  - `evidence/S21-live-2026-12-11-radar-canvas-fixed.png`
- Pre-fix captures are kept as records: `...-pre-fix.png` (three files).

### Defects found in the live capture and fixed

1. **Legend colours did not match the polygons.** The legend used ECharts' default palette (Mock blue, Practice green), but the polygons used the source colours. Fix: `itemStyle` and `lineStyle` are now set at series level in `analytics.component.ts` `buildOption`.
2. **Dimensions with no data were drawn at the centre (0-like).** A null radar value goes to the centre in ECharts 6.1. This was checked on a scratch page with `null`, `undefined`, `NaN` and `'-'`; all four drew the centre point. The spec says no-data dimensions must be gaps, never 0, so the polygon itself cannot meet that requirement. **Deviation:** the polygon still has a centre vertex for each no-data dimension. Mitigations: the tooltip shows "no data", the no-data list is shown, and an axis label gets the suffix "· no data" when no selected source has data for that dimension.

### Analytics backend (c)

- The Chinese `NameZh` field had already been removed from the Analytics radar on this branch (commit `dd510502`). The frontend keeps an optional `nameZh` fallback for zh only. The backend no longer sends it, so the fallback is inert.
- Added `RadarContractTests` in `src/Services.Analytics.Tests`, pinning: no `Zh` or `Name` property on the radar DTOs, the six stable English dimension keys in order, and an empty radar still carrying every key. Result: Analytics.Tests 138/138 passed.

### Frontend checks (after the change in `analytics.component.ts`)

- `npm test`: 92 suites, 1427 tests passed.
- `npx tsc --noEmit`: clean.
- `node tools/check-templates.mjs`: 34 templates passed.
- `npx ng build`: exit 0. The build prints the existing NG8102 and NG8107 warnings for `intake-panel`, `comm-log` and `mailbox-setting`. These predate this change.

### Not verified

- **Interview source (EXTERNAL).** `InterviewAnalysisCompleted` needs real Azure Speech and LLM keys for an audio analysis. Neither key is available here. The earlier harness test and the Analytics consumer tests cover the code path, but the live path was not run.
- **All-sources-empty state.** The stack has only the admin account, which has mock and practice data. The fully empty state was not captured live. Creating a second account needs the owner's permission.
## 2026-12-11 补充:面试来源事件与模拟提供方

分支 `feature/s23-s21-mock-speech-llm`。

- **已用模拟提供方覆盖**:模拟口述作答路径(`Speech:Provider=Fake` 与 `Llm:Provider=Fake`,见 evidence/S23-live.md 的同日补充)。`S23FakeProvidersTests` 验证假语音 → 假 LLM 评分 → 发布 `MockAnswerScored`(AnswerMode=voice,发音为 null,内容三维为夹具值)。打字作答的事件中口述三维为 null。
- **未覆盖(面试来源)**:`InterviewAnalysisCompleted` 由 Interviews 在 Worker 回写分析结果后发布。Worker 的分析路径直接依赖 `AzureSpeechClient`(转写、逐词发音),未提供模拟实现;因此面试来源的事件**没有**用模拟提供方端到端验证。已有的 `S21InterviewAnalysisPublishTests`(Interviews.Tests)只覆盖"分析应用后发布事件"这一步。
- **需 verify 阶段真实密钥**:面试音频分析需要真实 Azure Speech(转写与发音评估);Worker 不调用 LLM,因此面试来源无需 LLM 密钥。
- **后续建议**:为 Worker 增加语音识别接口与假实现(Worker 的 TranscribeStage / MeasureStage 共用),再用真实 WAV 输入做 Worker 管线测试,并补一条 Interviews 端的事件发布测试。
