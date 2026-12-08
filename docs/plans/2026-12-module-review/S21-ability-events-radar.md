# S21: Ability events and radar per source

Priority **P1**. Depends on S00. Unblocks S22 and S23.

## 1. Goal and decisions implemented
- **M0:** repair the event links between services that the radar depends on.
- **M10:** show one radar per source (Interview, Mock, Practice, Knowledge), toggled or overlaid. Dimensions without data show "no data", never 0.
- **Dashboard "weakest areas":** use interview scores first, then mock.
- **M8:** practice pronunciation and fluency feed the radar as their own source.
- **Assumption:** Knowledge stays as a fourth source you can toggle.

## 2. Current state
- **`InterviewAnalysisCompleted` is never published.** Defined at `src/SharedContracts/Events/IntegrationEvents.cs:22`, with int Structure and Fluency and a nullable Pronunciation. It has two consumers:
  - Analytics (`src/Services.Analytics/Application/EventConsumers.cs:210-224`).
  - The Worker (`src/Analysis.Worker/Consumers/InterviewAnalysisConsumer.cs:544-595`), which then POSTs `/api/analytics/ability`. That's a second, dead path.
- **Assessment publishes nothing.** Mock scores and practice scores never reach Analytics.
- **`AbilitySnapshot` already has a `Source` column** (`AnalyticsReadModels.cs:16-45`). It is upserted by (user, date, dimension, source) (`EventConsumers.cs:55-66`).
- **Dashboard query** (`AnalyticsHandlers.cs:85-168`): mixes sources, orders by date only, and has dimension names hard-coded in Chinese. They're duplicated at `:88-96`, `:267-275` and `AbilityTrend.cs:35-43`.
- **Radar query** (`:241-275`): already takes an optional `source` filter.
- **Frontend:**
  - `analytics-api.service.ts` exposes only `getDashboard` and `getAbilityTrend`.
  - The radar is ECharts in `features/analytics/analytics.component.ts:193-250`.
  - `weakestRadarPoints` lives in `core/models/radar.helpers.ts:41-50`.
  - The dashboard shows progress bars (`dashboard.component.html:222-245`).
- **Practice scores** are saved through `POST recordings/{id}/score` (`AssessmentController.cs:625`) into `PracticeRecordingScore` (`PracticeMaterials.cs:289-346`). Mock scores land in `MockQuestion.Scores` through `MockAiOrchestration.cs:207-235`.

## 3. Model / DB
- No schema change in Analytics. `Source` values become `interview`, `mock`, `practice` and `knowledge`.
- A one-time rebuild (S22 adds the history endpoints) is optional. History simply starts from the deploy.

## 4. API / backend
- **Contracts (SharedContracts), versioned change:**
  - `InterviewAnalysisCompleted(InterviewEntryId, UserId, int? Pronunciation, int? Fluency, int? SentenceIntegrity, int? Structure, int? TechnicalDepth, int? Relevance, DateTimeOffset AnalysedAt)`. Remove `AssetId`/`ReportPath`, which have no consumer.
  - `MockAnswerScored(UserId, SessionId, QuestionId, AnswerMode (text|voice), the 6 dimensions as int?, ScoredAt)`.
  - `PracticeTakeScored(UserId, RecordingId, int? Pronunciation (PronScore or AccuracyScore), int? Fluency, ScoredAt)`.
- **Interviews:** publish `InterviewAnalysisCompleted` from the existing `InterviewAnalysisAppliedDomainEvent` handler (`InterviewsIntegrationEventPublisher.cs:59-67`), using the stored entry-level scores.
- **Worker:** delete the dead `InterviewAnalysisCompleted` consumer and its `/ability` POST, plus its registration at `Program.cs:82`.
- **Assessment:**
  - Publish `MockAnswerScored` after scoring, in `MockAiOrchestration` and later in the S23 paths.
  - Publish `PracticeTakeScored` when a recording score is saved.
  - Assessment already references MassTransit.
- **Analytics consumers:** update the interview consumer and add mock and practice consumers. Each writes only non-null dimensions, with its own source. Idempotency goes through `ProcessedEvent`.
- **Queries:**
  - **Dashboard and radar:** for each source and dimension, take the **latest** snapshot (by Date, then RecordedAt). The response becomes `{sources:[{source, points:[{dimension, current, best, hasData}]}]}`. Dimension keys are stable English identifiers; the frontend translates them. Remove the hard-coded Chinese.
  - **Ability trend:** accepts a `source` parameter.
- **`POST /ability`:** keep it for the `analytics.writeback` claim, but nothing in this repo calls it any more. Mark it deprecated.

## 5. UI
- **`analytics-api.service.ts`:** add `getRadar(source?)`, and use the new dashboard shape.
- **Analytics page:**
  - Source chips (Interview, Mock, Practice, Knowledge) toggle ECharts series on one radar, as an overlay. Each source has its own colour, following the dataviz palette in the existing theme.
  - Dimensions with no data are rendered as gaps with the label "no data".
  - The trend chart gets a source selector.
- **Dashboard:** `weakestRadarPoints` picks the interview source if it has any scored dimension, otherwise mock. Its subtitle names the source, for example "from real interviews".
- **i18n:** `dim.*` keys already exist (`mock-session.component.ts:170` uses `dim.pronunciation`). Add `analytics.source.*`.

## 6. Integration
- **Consumers to update:** Analytics only.
- **Deploy order:** Analytics consumers first (they tolerate both old and new shapes), then the publishers.

## 7. Libraries and assets
- ECharts 6 is already a dependency.

## 8. Tests
- **Interviews.Tests:** applying an analysis publishes `InterviewAnalysisCompleted` with all six dimensions.
- **Assessment.Tests:** scoring a mock answer publishes `MockAnswerScored`, and saving a practice score publishes `PracticeTakeScored`. Use the MassTransit test harness.
- **Analytics.Tests:**
  - Each consumer writes the right source and dimensions, and skips nulls.
  - The latest value per source is chosen, not one mixed across sources.
  - Dimensions with no data are flagged.
  - Redelivery is idempotent.
- **Worker.Tests:** the dead consumer has been removed (it is no longer registered).
- **Jest:** `weakestRadarPoints` prefers interview and falls back to mock; nulls are handled.
- **Playwright** `s21-radar-sources.spec.ts`: seed snapshots through the API, toggle the source chips, and check the series count and the "no data" labels.

## 9. Done when
- [ ] Interview, mock and practice scores reach Analytics through events, each with its own source.
- [ ] The dead Worker path and its duplicate POST are removed.
- [ ] Queries return the latest value per source and dimension. The Chinese dimension names in the backend are gone.
- [ ] The radar shows per-source overlays with "no data" handling. The dashboard's weakest areas prefer real interviews.
- [ ] Tests and E2E are green.

## 10. Risks and open items
- **Old typed mock scores.** Mock pronunciation and fluency scores from typed answers are guesses. S23 nulls them, and scores published before S23 are tagged `AnswerMode=text` so Analytics can skip speaking dimensions for text answers. Implement that skip here.
