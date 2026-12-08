# S16: Tracker preferences sync, stale rule and favorites (ticket 73)

Priority **P2**. Depends on S00. Unblocks S24 and S30.

## 1. Goal and decisions implemented
- **One stale threshold.** The list badge and the top alert use the same number. Users set it per account; the default is 14 days since the last status change or communication.
- **Synced preferences.** The stale threshold, the weekly goal and ghosting dismissals are saved to the account. They're edited from a settings popover in the Tracker toolbar.
- **Ticket 73.** Favorites in every view. A mockup must be approved before building.
- **Locked:** the state machine, the 5-column board and the CSV/JSON backup.

## 2. Current state
- **Frontend-only thresholds.** Neither threshold exists on the backend:
  - `STALE_DAYS = 14` covers Applied, Screen and Interview, measured from `updatedAt` (`web/src/app/features/tracker/tracker.component.ts:654-681`).
  - The ghosting banner (`loadGhosting()`, `:755-778`) fetches 200 Applied applications and uses `updatedAt` ≥ **21** days. Dismissals are stored in localStorage `yi.ghostingDismissed` (`:759`).
- **Browser-only preferences.** Weekly goal: localStorage `yi-tracker-weekly-goal`, default 5 (`:702-715`, `tracker-goal.helpers.ts`). View and status keys `yi-tracker-view` and `yi-tracker-status` (`:84-96`, `:603`) stay local because they're per-device UI state.
- **Favorites backend.** `ApplicationFavorite` (`src/Services.Jobs/Domain/TrackerPreferences.cs:16`), with endpoints at `JobsController.cs:854-890`. The single frontend path is `core/api/tracker-preferences.service.ts`.
- **Favorites UI** (`tracker.component.html`):
  - Heart buttons already exist on the board (`:290`), the list (`:384`) and the flow strip (`:512`).
  - The favorites-only toggle is at `:26-30`.
  - **Bug:** `favOnly` filters only the board columns (`:638-645`). The list's `displayItems` ignores it (`:677-681`).
- **Ticket 73.** Ticket text: `docs/fix-program/source/tickets/73-*.md`. It is BLOCKED-DECISION in FIX-STATUS.

## 3. Model / DB
- **Jobs migration `S16_TrackerPreferences`:**
  - `tracker_preferences` with columns UserId (PK), StaleDays (int, default 14, range 3–90), WeeklyGoal (int, default 5, range 1–100), UpdatedAt, and an xmin concurrency token.
  - `ghosting_dismissals` with columns UserId, ApplicationId, DismissedAt. The primary key is (UserId, ApplicationId), with an FK to applications on delete cascade.
- **List DTO:** `ApplicationListItemDto` gains `lastActivityAt`, the latest of `UpdatedAt`, the last `ApplicationStatusChange.ChangedAt` and the last `ApplicationCommunication.OccurredAt`. It is computed in the query projection.

## 4. API / backend
- `GET /api/jobs/preferences` returns `{staleDays, weeklyGoal, version}`, creating defaults on first read.
- `PUT /api/jobs/preferences` validates with FluentValidation.
- `GET /api/jobs/ghosting-dismissals` returns an id list. `PUT` and `DELETE /api/jobs/ghosting-dismissals/{applicationId}` add and remove one.
- `POST /api/jobs/preferences/import {weeklyGoal?, ghostingDismissed[]}` is a one-time localStorage import that only fills missing values. S30 removes it.
- **Optional server-side stale flag:** a `stale=true` filter on the list endpoint uses the user's StaleDays and `lastActivityAt` and applies to Applied, Screen and Interview.

## 5. UI
- **Toolbar popover:** a gear icon in the Tracker toolbar opens a popover with "Mark stale after N days" and "Weekly goal". Changes save immediately with a debounce.
- **Preferences service:** `TrackerPreferencesService` loads the preferences on init and runs the one-time import, guarded by the flag `yi.trackerPrefsImported`.
- **Shared stale helper:** `isStale(app, staleDays, now)` in `tracker-stale.helpers.ts`, using `lastActivityAt`. The list badge, the stale-only filter and the ghosting banner all use it. The banner now uses the same threshold and statuses, with Applied only as the "ghosting" subset (decision: same threshold).
- **Favorites:**
  - Apply `favOnly` in the list (`displayItems`) and in the flow view.
  - Check that the heart appears in all three views.
  - Write `mockups/S16-favorites.html`, a static HTML mockup of the list and flow views with the heart column and favorites-only filter, for Forrest to approve **before** merging any new visual element (ticket 73 gate). If the audit finds the hearts already present, the mockup only documents the current UI plus the filter fix.
- **i18n:** `tracker.prefs.*`.

## 6. Integration
None.

## 7. Libraries and assets
- **Asset:** `docs/plans/2026-12-module-review/mockups/S16-favorites.html`.

## 8. Tests
- **Jobs.Tests:**
  - Preferences CRUD, validation bounds, concurrency.
  - Dismissals CRUD.
  - Import fills only missing values.
  - `lastActivityAt` takes the latest of the three dates.
  - The `stale` filter respects StaleDays.
- **Jest:**
  - `isStale` at the boundary days, across statuses, and with communication newer than the update.
  - Favorites filter applied in each view's selector.
- **Playwright `s16-tracker-prefs.spec.ts`:**
  - Set stale days to 3 and see the badge appear on a seeded 4-day-old application.
  - Reload in a new context: the setting persists.
  - Favorites-only filters the list view.

## 9. Done when
- [ ] Preferences and dismissals are stored per account and imported once from localStorage.
- [ ] One `isStale` rule is used by the badge, the filter and the ghosting banner, with a configurable threshold.
- [ ] The toolbar settings popover works.
- [ ] Ticket 73: the mockup is approved by Forrest, and favorites work in the board, list and flow views.
- [ ] Ticket 73 is moved from BLOCKED-DECISION to VERIFIED.
- [ ] Tests and E2E are green.
- [ ] Settings shows a "Local data status" line saying, for each old browser-storage store, whether it has been imported. Forrest has confirmed it in every browser and device he uses ([PREREQUISITES](PREREQUISITES.md) P9; this gates S30).

## 10. Risks and open items
- **Behaviour change:** the ghosting banner switches from 21 to 14 days by default. Mention this in the release note.
