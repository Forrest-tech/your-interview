# S11: Automatic Playbook entry and backfill

Priority **P1**. Depends on S10.

## 1. Goal and decisions implemented
- An application reaching Interview, or getting its first round, automatically creates a Playbook entry. Creation is idempotent per application.
- The manual "Prepare interview" button still works at earlier stages.
- Backfill the 3 existing Interview applications that have no entry.

## 2. Current state
- **Invite event.** `InterviewInviteRecorded` (`src/SharedContracts/Events/IntegrationEvents.cs:54`) already carries ApplicationId, UserId, CompanyId, CompanyName, Role, JdSummary, RoundNo, Stage, InterviewDate, Format and Interviewers.
- **Raised only from `AddRound`.** The domain event is raised only in `JobApplication.AddRound` (`src/Services.Jobs/Domain/JobAggregates.cs:449-465`, `RaiseInvitation` `:467-470`), never on a plain status change to Interview. Forwarded by `JobStatusChangedPublisher.cs:51`.
- **Consumer idempotency bug.** The Interviews consumer `InterviewInviteRecordedConsumer` (`src/Services.Interviews/Application/EventConsumers.cs:21-82`) is idempotent on `(JobApplicationId, RoundNo)` (`:31`). A round-2 invite can therefore create a second entry.
- **Create endpoint is already idempotent.** `CreateEntryCommandHandler` (`InterviewCommandHandlers.cs:20-41`) is idempotent per (UserId, JobApplicationId) and returns the oldest existing entry. It always creates at least one round.
- **Tracker callers:**
  - `prepareInterview` (`web/src/app/features/tracker/tracker.component.ts:486-505`)
  - `maybeGeneratePrepPlan` on status → Interview (`:206,227-258`)
- **Real data:** 9 applications are in Interview, but only 6 have an entry.

## 3. Model / DB
- No schema change.
- An optional partial unique index on `interviews.entries (UserId, JobApplicationId) WHERE JobApplicationId IS NOT NULL AND NOT IsDeleted` enforces one entry per application. First check for existing duplicates. If any exist, the index waits until they're merged (see Risks).

## 4. API / backend
- **Jobs.**
  - In `ChangeStatusCore`, when the target is `Interview` and the change didn't come from `AddRound`, raise `InterviewInvitationRecordedDomainEvent` with `roundNo: 0` and no round details.
  - The existing smart-add and status paths need no other change.
- **Interviews consumer.**
  - Look up the entry by `(UserId, JobApplicationId)`. If none exists, create it from the event fields (company, role, JdSummary).
  - Create a round only if `RoundNo > 0` and no round with that order exists on the entry. This is the idempotency check inside the entry.
  - Never create a second entry for the same application.
- **Backfill.**
  - New `POST /api/jobs/maintenance/republish-interview-invites` (permission `admin.system.write`).
  - For every application at Interview or later status with no known entry, it publishes `InterviewInviteRecorded` with `RoundNo=0`. Jobs doesn't know which ones have entries, so it publishes for all of them; the consumer is idempotent.
  - It returns a count.
  - Run it once on Forrest's DB and record the evidence.
- **Tracker calls.** Both `prepareInterview` and `maybeGeneratePrepPlan` call `POST /api/interviews`, which is already idempotent, so the frontend needs no change except to stop creating anything when an entry already exists.

## 5. UI
- **Tracker list and board.** Applications at Interview show a small "Playbook" link chip when an entry exists. The data comes from a new batch call, `GET /api/interviews/by-applications?ids=` (comma-separated, maximum 200), which returns `{applicationId, entryId}[]`.
- **i18n:** `tracker.openPlaybook`.

## 6. Integration
- Event contract unchanged. `RoundNo=0` is the new convention, documented in the contract's XML comment.

## 7. Libraries and assets
None.

## 8. Tests
- **Jobs.Tests**
  - Status → Interview through a direct change raises the invite with RoundNo 0.
  - `AddRound` still raises the invite with N.
  - The maintenance endpoint publishes for each eligible application and returns 403 for the User role.
- **Interviews.Tests**
  - RoundNo 0 creates an entry with no round.
  - A repeated event does nothing.
  - A round-2 invite after an existing entry adds the round to the same entry.
  - Two applications produce two entries.
- **Playwright** `s11-auto-entry.spec.ts`: drag a card to Interview on the board. The Playbook list shows the new entry and the chip link works.

## 9. Done when
- [ ] Moving to Interview by any path creates exactly one entry.
- [ ] A later round's invite adds the round to the existing entry.
- [ ] The backfill has run, and every Interview application on Forrest's DB has an entry (evidence recorded).
- [ ] Tracker shows the Playbook chip.
- [ ] Tests are green.

## 10. Risks and open items
- **Existing duplicate entries.** If duplicates already exist from the old bug, list them in evidence. The user decides whether to merge or delete them manually, and that is out of scope.
