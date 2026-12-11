# S14: Calendar by month, including past rounds

Priority **P2**. Depends on S12 (display states and outcome chips).

## 1. Goal and decisions implemented
- The Calendar loads data for whichever month you are viewing, including past rounds and their outcomes.
- The Dashboard keeps its 30-day "upcoming" list.
- Fixes CONF-CAL-1: today, months beyond the loaded window show empty with no explanation.

## 2. Current state
- **Frontend.** `web/src/app/features/playbook/playbook-calendar.component.ts`:
  - Calls `getUpcomingRounds(60)` (`:124`).
  - Builds a 42-cell grid starting on Monday.
  - Skips rounds with no date (`:55-62`).
- **Backend.** `GET /api/interviews/rounds/upcoming?days=30` (`InterviewsController.cs:422`), handled by `GetUpcomingRoundsQueryHandler` (`InterviewCommandHandlers.cs:517-542`):
  - Returns dates from today (UTC) to today + days.
  - Doesn't clamp `days`.
- **Other callers:** `playbook.component.ts:230` and `dashboard.component.ts:179`, both using the default of 30.
- **Reminder banner.** `playbook-calendar.component.html:16-26`.

## 3. Model / DB
- None. Consider adding an index on `rounds (ScheduledDate)` together with the entry's UserId. Check the existing indexes in `InterviewsDbContext.cs`.

## 4. API / backend
- **New range endpoint.** `GET /api/interviews/rounds?from=yyyy-MM-dd&to=yyyy-MM-dd`:
  - Validates `to >= from` and a span of at most 62 days (covers the 42-cell grid plus padding). Otherwise returns 400.
  - Returns the same DTO as `upcoming`, plus `outcome`, `entryId`, `company` and `role`.
  - Filters to the current user and excludes deleted entries.
  - Includes past rounds.
- **Clamp `upcoming`.** `upcoming?days` is clamped to 1–365.

## 5. UI
- **Calendar loading.** The calendar computes the visible grid's first and last day and calls the range endpoint on every month change. Results are cached per month in a signal map.
- **Past rounds.** Past cells use muted styling and show an outcome chip (Passed / Rejected / Awaiting), using S12's `roundDisplayState`.
- **Navigation.** Add a "Today" button.
- **Undated rounds.** A side list titled "Rounds without a date (n)" links to each entry. Today these rounds are silently skipped.
- **Weekday headers.** Already localised (CAL-4). Check they still are.
- **i18n.** New keys `cal.undated`, `cal.today`.

## 6. Integration
None.

## 7. Libraries and assets
None.

## 8. Tests
- **Interviews.Tests:**
  - The range includes past rounds and excludes other users' rounds.
  - A span over 62 days returns 400.
  - `upcoming` clamps `days`.
- **Jest:** grid range helper (Monday start, 42 cells, month edges).
- **Playwright** `s14-calendar-month.spec.ts`:
  - Seed a round last month.
  - Navigate back one month: the round shows with its outcome.
  - The undated list shows the undated round.

## 9. Done when
- [x] The range endpoint works and has tests.
- [x] The Calendar shows any month, past rounds included.
- [x] Undated rounds are listed instead of hidden.
- [x] The Dashboard still shows its 30-day upcoming list.
- [x] E2E is green.

## 10. Risks and open items
None.
