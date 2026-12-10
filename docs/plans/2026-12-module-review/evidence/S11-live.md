# S11 live evidence: automatic Playbook entry and backfill

Date: 2026-12-10. Branch `feature/s11-auto-playbook-entry` (based on `origin/develop-new-features` @ `e587643`).

## A. Isolated live stack (compose project `s11live`)

**Run 3 (current, commit 883f279):** fresh database `s11live`; migration `AddInvitationRoundCount` applied at Jobs startup. The second invite is now `roundNo: 1`, the entry holds one round with order 1, and there is still one entry. Result: all steps pass (entries 1, rounds 0 then 1, backfill replay 1/1, user 403). Teardown with `down`, no `-v`. Runs 1-2 (before the migration) are described below for history.


- Started only `rabbitmq jobs interviews gateway` with `docker compose -p s11live -f docker-compose.yml -f <overlay> up -d --build --wait`.
- Gateway on `127.0.0.1:5210`. No host ports for Jobs, Interviews or RabbitMQ.
- Every connection string in the overlay points to database `s11live` on the TEST server (host port 5434). Nothing reads or writes 5432.
- The `yi-test` project, the real stack (5200 / 5432) and the shared test DB were not touched.
- Tokens were minted locally with the overlay's test signing key. The script was `s11_live_check.py` in the session scratchpad.
- Teardown: `docker compose -p s11live -f docker-compose.yml -f <overlay> down` (no `-v`). All `s11live-*` containers were removed. Database `s11live` was left on the test server.

### Run output (condensed)

Run 2 was made on the final code (lookup uses the newest entry, as in the single-application query). The database was reset first. Its output matched run 1 step for step. Run 2 was torn down the same way (`down`, no `-v`).

| Step | Action | Result |
|---|---|---|
| 1-2 | Create company, create application (status Applied) | 201, 201 |
| 3 | Move application to Interview (plain status change, `POST /status`) | 204 |
| 4 | `GET /api/interviews/by-application/{id}` after the move | entry `38abd80e-...` exists, `rounds: []` |
| 4b | DB: entries for the application | **1 entry, 0 rounds** (expected 1 / 0) |
| 5 | Second round invite `POST /applications/{id}/invite` (Final, 2027-03-01) | 200, `roundNo: 2` |
| 6 | DB after the invite | **still 1 entry**, **1 round** (order 2, stage Final, notes kept) |
| 7 | `GET /api/interviews/by-applications?ids={id}` (Tracker chip data) | `[{applicationId, entryId}]` with the same entry id |
| 8 | Admin `POST /api/jobs/maintenance/republish-interview-invites` | 200, `{eligible: 1, published: 1}` |
| 9 | DB after the backfill replay | **still 1 entry**, **1 round** (no duplicate round, no duplicate entry) |
| 10 | Normal user on the maintenance endpoint | **403** |

Step 5 shows the numbering issue recorded in section C. The round is attached to the existing entry as required, but the Jobs round number is 2 because the plain move to Interview already counts as one history entry.

## B. Real database (5432), read-only and backup

- Backup: `scripts/backup-real-db.sh` ran successfully. It writes `yourinterview-20261210-121117.dump` (576K) to `.claude/worktrees/recordings/db-backups/`, outside the repo. The script is read-only against the real DB (`pg_dump` via `docker exec`).
- Real DB state before the backfill (read-only `SELECT`):
  - `jobs.applications` with status `Interview`: **9**.
  - Of those, **3** have no entry: `5868637c-eb94-405b-8763-717947cef32e`, `9487f7eb-93c9-4efa-a461-871bb0ee6c0c`, `9ba5e02c-2bea-4f22-b933-98000cbdeb39`.
  - Existing duplicate, from the old round-2 bug: application `5e4710f8-05ef-4c30-8460-7da8d14b4659` has **2 live entries** (`5f0f50c7-7d6a-47a0-8b32-bcda3530c1fc` created 2026-10-18 13:24 UTC and `ec7273a6-fa4d-4111-9602-bee0aadfc27a` created 2026-10-18 16:10 UTC). Merging or deleting is out of scope. The Tracker chip and the single-application lookup both resolve to the newest entry (16:10 UTC), matching the S10 reconciliation rule. Duplicate cleanup is still the user's decision.
- **Backfill NOT run on the real DB.** The running real `yourinterview-jobs` and `yourinterview-interviews` containers were built before this change. The backfill endpoint does not exist there, and the old consumer would create a round for RoundNo 0. The backfill must run only after this code is deployed. Ready command, after deploy and an admin token:
  `POST /api/jobs/maintenance/republish-interview-invites` (permission `admin.system.write`). Then re-run the read-only count above. Expected: the 3 applications gain an entry and the 9 applications have entries.

## C. Blocked/conflicts

1. **Round numbering after a plain move: RESOLVED (approved).** Jobs now keeps a persisted `InvitationRoundCount` (migration `20261210171638_AddInvitationRoundCount`); a plain move does not count, so the first real round is RoundNo 1. Earlier text follows for history. Original issue: Jobs numbers an invite as `InterviewEntryCount() + 1` (S10 rule), and that count includes the plain move to Interview. The first round added after a plain move is therefore numbered 2, and the entry holds one round with order 2 (step 5/6 above). S11 keeps the S10 numbering and does not change it. Options: (A) keep as is; (B) number invites from the rounds Interviews actually holds. Recommendation: B, because the number then matches the Playbook. Not decided here.
2. **Backfill not run on the real DB.** The running real Jobs and Interviews containers predate this change. The endpoint is missing there, and the old consumer would create a round for RoundNo 0. Run it only after this PR is deployed (see section B).
3. **Partial unique index not added.** The spec lists it as optional. It needs a migration on the real DB and the duplicate above resolved first. Single-entry creation is enforced by the consumer lookup, not by the index, so a concurrent double event could still create two entries.
4. **Real duplicate kept.** Application `5e4710f8-05ef-4c30-8460-7da8d14b4659` has two entries. Merging or deleting is the user's decision (spec section 10).
5. **Tracker chip not checked in a browser live.** The chip is covered by Jest (helpers), `tsc`, `ng build`, and the live API calls in steps 7 and 8. The Playwright spec `web/e2e/s11-auto-entry.spec.ts` was written but not run, because the E2E stack needs the web app and the real 5200 gateway.
6. **E2E deviation.** The spec's drag-to-Interview step is replaced by an API status change in the Playwright spec. Drag coordinates are brittle, and the drag path is covered by the same status endpoint.

## D. Real-DB runbook (NOT run; needs deploy and Forrest's go)

1. Run `scripts/backup-real-db.sh` (pg_dump, outside the repo) and confirm the dump exists.
2. Deploy the Jobs and Interviews images built from commit 883f279 or later. Jobs runs `MigrateAsync` at startup, which applies `AddInvitationRoundCount` and backfills `InvitationRoundCount` from the old history rule. Do not drop `interview_rounds` (that is a separate, Forrest-approved migration).
3. Check: `SELECT count(*) FROM jobs.applications WHERE "InvitationRoundCount" <> (history Interview count)` returns 0.
4. Run `POST /api/jobs/maintenance/republish-interview-invites` with an admin token (`admin.system.write`).
5. Read-only check: the 9 Interview applications each have exactly one entry (3 were missing; application `5e4710f8-...` still has 2 entries until the user decides).
