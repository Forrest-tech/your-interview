# S18: Remove hidden and dead parts

Priority **P3**. No dependencies. Unblocks S19, S28 and S30.

## 1. Goal and decisions implemented
M6 removes every hidden part. Stored data is kept. For these items this replaces the HANDOVER rule "never hide or replace, only add".
- Review & to-dos (ticket 166).
- Prep read-back blocks (ticket 174).
- Tech Stack heatmap (ticket 138), along with the review-activity recording.
- Interviews endpoints the frontend never calls.
- Dialogs that nothing opens.

## 2. Current state
- **Ticket 166.**
  - `hideReviewTodos = true` at `web/src/app/features/playbook/playbook-detail.component.ts:138`.
  - Template gate at `playbook-detail.component.html:273-300`.
  - `addAction`, `toggleAction` and `saveDebrief` at `.ts:672-693`.
  - API wrappers at `core/api/interviews-api.service.ts:48-57`.
  - Backend `GET/POST {id}/actions` and `PATCH/DELETE {id}/actions/{aid}` (`InterviewsController.cs:343-375`), with handlers in `InterviewPlaybookHandlers.cs:51-133`.
  - The overall-review (debrief) save path uses the same section.
- **Ticket 174.**
  - `hidePrepInputs = true` at `redesign/round/prep-report.component.ts:331`.
  - Gate at `:81`.
- **Ticket 138.**
  - `showReviewHeatmap = false` at `features/techstack/techstack.component.ts:149`.
  - Gate at `techstack.component.html:105-106`.
  - `recordReview()` (`:1410`) calls `core/api/techstack-local.service.ts:222-227`, which posts to `POST /api/knowledge/review-activity/record` (`KnowledgeController.cs:321`). That reaches `RecordReviewActivityCommandHandler` (`TechStackLocalDataHandlers.cs:339-360`).
  - Import endpoint `review-activity/import` at `:333`.
- **Endpoints with no frontend caller** (`InterviewsController.cs`):

  | Endpoint | Route | Handler |
  |---|---|---|
  | `analysis/trend` | `:386` | `InterviewPlaybookHandlers.cs:136` |
  | `questions/{qid}/history` | `:404` | `:182` |
  | `rounds/{rid}/pass-probability` | `:458` | `InterviewCommandHandlers.cs:554` |
  | `{id}/offer-probability` | `:467` | `:648` |
  | `{id}/question-candidates` | `:687` | `InterviewGuidanceHandlers.cs:186` |

- **Unused dialogs.** `features/playbook/guidance-input-dialog.component.ts` and `paste-text-dialog.component.ts` aren't imported anywhere.
- **E2E specs that only assert the hidden state.** `web/e2e/t81-playbook-round-todo.spec.ts` (ticket 175) and `t81-techstack-review-heatmap.spec.ts` (ticket 145).
- **Unit tests that touch these areas.** `src/Services.Interviews.Tests/InterviewActionTests.cs`, `JsonFieldDbCharacterizationTests.cs` and `ValidatorMessageSplitTests.cs`.

## 3. Model / DB
- **No table drops.** Data is kept: `actions` (`InterviewAction`), `review_activities`, the analysis snapshots and the debrief fields stay.
- Mark the domain types as read-only legacy with an `[Obsolete]` comment, or keep them if a cascade or export still needs them. The S08 purge still deletes these rows.

## 4. API / backend
- Delete the action endpoints and their handlers. Keep the `InterviewAction` entity mapping for the S08 purge.
- Delete the 5 uncalled endpoints and their handlers, request types and validators.
- Delete `review-activity/record` and `review-activity` GET. Keep `review-activity/import` until S30 removes it with the other import endpoints.
- Remove now-unused helper code. The `pass-probability` and `offer-probability` calculators can go entirely if they have no other callers.

## 5. UI
- Remove the `hideReviewTodos` and `hidePrepInputs` flags along with the template blocks they gate.
- Remove the heatmap panel and component code. Remove the `recordReview()` call and the `TechStackLocalService` methods behind it.
- Delete the 2 unused dialog files.
- Remove the matching wrappers from `interviews-api.service.ts`.
- Remove i18n keys that are no longer referenced. Check with a script that greps every key in `i18n.service.ts` against `web/src`.

## 6. Integration
- Update the playbook-redesign spec and the tech-stack spec docs (S31) to mark these sections "removed 2026-12 by decision".

## 7. Libraries and assets
None.

## 8. Tests
- Delete the two E2E specs.
- Update or delete backend unit tests for removed handlers. Characterization tests on the JSON fields stay if those fields stay.
- `tsc --noEmit`, `ng build` and Jest must be green.
- Every backend test project must be green, and the coverage gate (`scripts/coverage-baseline.txt`) must still pass. If removing covered code lowers coverage, record the new baseline with the reason.

## 9. Done when
- [ ] The ticket 166, 174 and 138 UI and code paths are removed. No hide-flags remain.
- [ ] The 5 dead endpoints, the action endpoints and the review-activity record and read endpoints are removed.
- [ ] The 2 unused dialogs are deleted.
- [ ] The E2E specs are retired. The i18n keys are cleaned up.
- [ ] Stored data is untouched (show row counts before and after as evidence).
- [ ] CI is green, with the coverage gate handled.

## 10. Risks and open items
- **Hidden-only rule.** HANDOVER's "never hide" rule is explicitly overridden by Forrest's Step 1 decision. Record that in FIX-STATUS for the reviewer.
