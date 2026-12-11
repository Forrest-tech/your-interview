# S10: Single owner for rounds

Priority **P1**. Depends on S00. Unblocks S11, S12, S13 and S14.

## 1. Goal and decisions implemented
- **M5 round ownership.** Interviews (Playbook) is the only owner of interview rounds. Tracker only reads them.
- **Scheduling a round moves the application forward** to Interview, using allowed transitions only and never backward.
- **Locked and must stay unchanged:** the 10-status state machine and the 5-column board.
- **Closes ticket 114 and objection 11**, which this slice replaces.

## 2. Current state
- **Jobs keeps its own copy of rounds.**
  - Entity `InterviewRound` (`src/Services.Jobs/Domain/JobAggregates.cs:608-661`), table `interview_rounds` (`JobsDbContext.cs:167-180`).
  - `RoundOutcome` values: Pending, Passed, **Failed**, Cancelled, NoShow, Ghosted (`:676`).
- **Writers of that copy:**
  - `AddRound` (`:449`), called by `AddInterviewRoundCommandHandler` (`JobApplicationHandlers.cs:382`) and by smart-add `LinkInviteCommandHandler` (`SmartAddHandlers.cs:447`).
  - `UpdateRound` (`:469`).
  - Event consumers `InterviewOutcomeRecordedConsumer` (`EventConsumers.cs:22-79`, which calls `RecordRoundOutcome` `:498`) and `InterviewRoundScheduledConsumer` (`:94-123`, which calls `RecordRoundSchedule` `:559-605`).
- **Readers of that copy:**
  - Application detail DTO (`JobMapping.cs:26`, `JobDtos.cs:29`).
  - Stats, which count "interviewed" as `Rounds.Count > 0` (`JobStatsHandlers.cs:44-45,124-125`).
  - The Tracker drawer (`web/src/app/features/tracker/application-detail-dialog.component.ts:350-372`).
- **Unused write endpoints.** `POST/PUT applications/{id}/rounds` (`JobsController.cs:254,265`) have no frontend caller.
- **Interviews owns the real round.** `InterviewRound` (`InterviewAggregates.cs:1031-1150`) has `InterviewRoundOutcome` values Pending, Passed, **Rejected**, Ghosted, Cancelled, NoShow (`:1155`).
- **Bugs found:**
  - The drawer reads `r.interviewers`, but the Jobs DTO sends `interviewer`, so the interviewer never shows.
  - The frontend outcome select sends `Failed`, but the backend parses `Enum.TryParse<InterviewRoundOutcome>` (`InterviewCommandHandlers.cs:736`), which only knows `Rejected`, so the request returns 400.
  - The same Failed/Rejected mismatch appears in `round-card.component.ts:114-121`, `playbook-detail.component.ts:297,613` and `playbook.component.ts:192,475`.

## 3. Model / DB
- **Data reconciliation, migration step 1 (`S10_ReconcileRounds`).** A one-time job in Interviews runs on startup behind the flag `Migrations:ReconcileJobsRounds=true`.
  - It reads `jobs.interview_rounds` through raw SQL (same database).
  - For each Jobs round whose application has an Interviews entry but no round with that order:
    - It creates the round in Interviews: Stage, ScheduledDate, Interviewers←Interviewer, Format, Notes, Feedback, and Outcome mapped Failed→Rejected.
    - If there is no entry yet, it creates one by calling the S11 logic. That puts S11's helper ahead of this step, or both run in S10's job.
  - It logs counts and is idempotent.
- **Drop step, Jobs migration `S10_DropInterviewRoundsProjection`.**
  - Drops `interview_rounds` and the `RoundOutcome` enum mapping.
  - Ships one release after the reconcile, with evidence of the reconcile counts.

## 4. API / backend
- **Jobs domain changes.**
  - Delete `InterviewRound`, `AddRound`, `UpdateRound`, `RecordRoundOutcome`'s projection part and `RecordRoundSchedule`'s projection part.
  - Keep the status effects, now driven only by event data:
    - `RoundOutcome` Failed/Rejected → status Rejected.
    - Passed → walk forward to Interview if earlier.
    - Ghosted → `TryWalkToStatus(Ghosted)`.
    - Scheduled with a date while status is Saved/Applied/Screen → walk to Interview with `fromAddRound: true`.
  - Never roll back.
- **Jobs endpoint and handler changes.**
  - Delete the POST/PUT rounds endpoints and their handlers.
  - Smart-add `LinkInviteCommandHandler` no longer adds a Jobs round. It raises the `InterviewInvitationRecordedDomainEvent` with the parsed round details, so Interviews creates the round through its consumer.
- **Stats.** "Interviewed" becomes "the application has reached Interview or later at any time", read from `ApplicationStatusChange` history.
- **Interviews.** Accept the outcome alias `Failed` as `Rejected` when parsing, so older clients don't break.
- **Contract.** `InterviewOutcomeRecorded` (`IntegrationEvents.cs:93`) is unchanged.

## 5. UI
- **Tracker drawer** (`application-detail-dialog.component.ts:350-372`) gets a read-only "Rounds" section.
  - It reads from Interviews through `InterviewsApiService`. There's no by-application lookup today, so add `GET /api/interviews/by-application/{applicationId}`, which returns the entry with its rounds.
  - It shows date or "Date TBD", stage, interviewers and an outcome chip, plus an "Open in Playbook" button that goes to `/playbook/{entryId}`.
- **Outcome option values.** Change every outcome select from `Failed` to `Rejected`, keeping the label "Failed" in i18n so users see no change. Files: round-card, playbook-detail, playbook list.
- **Types.** `api.models.ts` `Application.rounds` is removed. Add `PlaybookRoundSummary` for the drawer.

## 6. Integration
- Jobs keeps consuming `InterviewOutcomeRecorded` and `InterviewRoundScheduled` for status only.
- `InterviewInviteRecorded` is still consumed by Interviews; S11 changes its idempotency.

## 7. Libraries and assets
None.

## 8. Tests
- **Jobs.Tests**
  - Status effects for each outcome and schedule event, with no projection rows.
  - A scheduled event with a null date doesn't roll back.
  - Stats count "interviewed" from history.
  - Smart-add link-invite raises the domain event and creates no round.
  - Update or remove existing tests that reference the projection.
- **Interviews.Tests**
  - The reconcile job copies missing rounds, maps Failed→Rejected, and running it twice changes nothing.
  - The outcome alias "Failed" is accepted.
  - `by-application` returns the entry, and returns 404 for another user's application.
- **Playwright** `s10-tracker-rounds-readonly.spec.ts`
  - Set a round outcome in Playbook. The Tracker drawer shows it read-only, and the status moved.
- **Regression:** `t80-badge-group-consistency.spec.ts` stays green.

## 9. Done when
- [ ] The reconcile has run on Forrest's DB and its counts are recorded as evidence.
- [ ] The Jobs round projection, its endpoints and its handlers are removed. The table is dropped.
- [ ] Status advancement works from events only. Stats use history.
- [ ] The Tracker drawer shows Playbook rounds read-only with "Open in Playbook".
- [ ] The Failed/Rejected mismatch and the interviewer field bug are fixed.
- [ ] Ticket 114 and objection 11 are closed in FIX-STATUS.

## 10. Risks and open items
- **Forrest's data.** Real data has 7 rounds, 6 of them undated. The reconcile runs on a DB backup first, and the database is snapshotted before the drop.
