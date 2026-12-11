# S22: Funnel meanings and mastery aggregation

Priority **P2**. Depends on S21.

## 1. Goal and decisions implemented
- The Dashboard and Tracker show how many applications are **currently** in each stage.
- Analytics shows a funnel of how many applications **ever reached** each stage, with conversion percentages.
- Both views read the same base data, so their numbers reconcile (OBS-4).
- Fixes the mastery aggregation, which inflates counts after they drop. This is the remaining part of AN-3.

## 2. Current state
- **`PipelineSnapshot`** (`src/Services.Analytics/Domain/AnalyticsReadModels.cs:52-96`; consumer `EventConsumers.cs:173-204`). Each daily row counts the transitions *into* a status that day. Nothing is subtracted when an application leaves a status.
- **Tracker** counts current state through `GET /api/jobs/stats` (`JobStatsHandlers.cs`).
- **Dashboard mastery** (`AnalyticsHandlers.cs:109-114`) groups by `Topic` and takes `Max(...)` across **all dates**. Counts that go down never show the drop, and topic matching is case-sensitive.
- **`JobApplicationStatusChanged`** (`IntegrationEvents.cs:41`) carries ApplicationId, UserId, CompanyId, FromStatus and ToStatus.

## 3. Model / DB
- **Analytics migration `S22_StageReached`.** New table `application_stage_reached` with columns UserId, ApplicationId, Stage, FirstReachedAt. The primary key is (UserId, ApplicationId, Stage).
- **Backfill.** Jobs needs a history endpoint so Analytics can rebuild this table (see section 4).

## 4. API / backend
- **Analytics consumer.** On `JobApplicationStatusChanged`, insert the `ToStatus` row if it doesn't exist. For forward stages, also insert any implied earlier stages. For example, Interview implies Applied, because walking forward goes through those states anyway.
- **Jobs.** New endpoint `GET /api/jobs/internal/status-history?ownerUserId=`, restricted to the Service role. It returns the `ApplicationStatusChange` rows used for the rebuild.
- **Analytics rebuild.** Extend the existing `reconcile` and `rebuild` endpoints to rebuild `application_stage_reached` from that history. This uses the Jobs client with the service token.
- **Funnel endpoint.** `GET /api/analytics/funnel?from&to` returns stages Applied → Screen → Interview → Offer → Accepted. Each stage has:
  - `reached` (distinct applications)
  - `current` (from Jobs stats, fetched with the user's forwarded JWT, or passed in by the frontend)
  - `conversionFromPrevious` (a percentage)
- **Mastery fix.** For each category (normalised, from S19), take the **latest** row and sum it. The trend uses per-day rows.

## 5. UI
- **Analytics.** The funnel card is renamed "Ever reached (conversion)" and shows percentages between stages. A small "Current" column shows today's counts. Both carry a tooltip explaining the difference.
- **Dashboard and Tracker.** Their labels say "Currently in stage".
- **i18n.** New keys `analytics.funnel.reached`, `.current` and `.conversion`.

## 6. Integration
- The Jobs internal endpoint is blocked at the gateway, using the same internal-deny rule as S03.

## 7. Libraries and assets
None.

## 8. Tests
- **Analytics.Tests**
  - Each stage is reached once per application. Implied earlier stages are inserted.
  - Leaving a status doesn't reduce `reached`.
  - The rebuild produces the same rows as live consumption.
  - Mastery uses the latest row: a count that drops from 5 to 3 shows 3.
- **Jobs.Tests.** The history endpoint is Service-only and scoped to the owner.
- **Jest.** The conversion percentage helper (division by zero, rounding).
- **Playwright.** Seed applications through the API, move one back, and check the funnel shows reached ≥ current with the labels shown.

## 9. Done when
- [ ] The stage-reached read model, its consumer and its rebuild work.
- [ ] The funnel shows reached counts, current counts and conversion percentages, clearly labelled. The Dashboard and Tracker say "current".
- [ ] Mastery aggregation uses the latest row per category.
- [ ] Tests are green.

## 10. Risks and open items
None.
