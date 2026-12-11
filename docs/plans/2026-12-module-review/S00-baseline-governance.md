# S00: Baseline and governance

Priority **P0**. Depends on nothing. Every other slice depends on S00.

## 1. Goal and decisions implemented
- Start every slice from one up-to-date branch. `main` contains PR #12 (RapidOCR), which `develop-new-features` does not.
- Update PROTOCOL to Forrest's 2026-12-08 decisions:
  - Drop the Kimi model lock.
  - Keep the branch flow.
  - Allow merging to `main` once every test suite is green.
- Make CI test what the rest of this plan changes.

## 2. Current state
- **Branches:** `main` @ `87e9dfe` includes PR #12 (`7a355e9`). `origin/develop-new-features` tip is `523bef6`.
- **PROTOCOL v1.0 rules (`docs/fix-program/PROTOCOL.md`):**
  - Executor model locked to Kimi (§10).
  - Push only to `develop-new-features` (§6).
  - Forrest merges `main` (§0, §8).
- **CI triggers:** `.github/workflows/ci.yml` runs only on pushes and PRs to `develop-new-features`.
- **CI backend job:** tests 7 projects (`ci.yml:121-128`). `Services.Identity.Tests` and `Services.AiGateway.Tests` are not run.
- **CI frontend job:** runs `tsc` and `ng build`, but not Jest.
- **Open objection:** objection 11 in `FIX-STATUS.md:419-422` still has tickets 114–117 pending a ruling.

## 3. Model / DB
None.

## 4. API / backend
None.

## 5. UI
None.

## 6. Integration
- **Branch sync:** merge `main` into `develop-new-features`. It should fast-forward or produce a merge commit with no conflicts. Verify the result with `git ls-remote`.
- **PROTOCOL.md v1.2** (approved as v1.1, renumbered because v1.1 was already used on 2026-11-11) (written by Forrest or by the reviewer with Forrest's approval, as §0 requires):
  - §10: remove the model lock.
  - §6: allow `feature/*` branches merged into `develop-new-features`.
  - §8: "merge to `main` is allowed once Backend, Frontend and E2E CI are all green on the PR". Record who merged.
  - Add a §11 that names this plan (`docs/plans/2026-12-module-review/PLAN.md`) as the active queue. FIX-STATUS gets one row per slice, tickets 176–207.
- **ci.yml changes:**
  - Add `main` to the `push` and `pull_request` branches.
  - Add `Services.Identity.Tests` and `Services.AiGateway.Tests` to the backend test list.
  - Add `npx jest --ci` to the frontend job.
  - Add the `aigateway` and `identity` schemas to the schema-creation step if they're missing.
- **FIX-STATUS.md:**
  - Register S00–S31 as tickets 176–207 with status TODO.
  - Close objection 11 by mapping 114 to S10. Tickets 115–117 are already merged; record them as accepted history.

## 7. Libraries and assets
None.

## 8. Tests
- A CI run on the synced `develop-new-features` passes Backend, Frontend and E2E, now including the Identity, AiGateway and Jest suites.
- Record the baseline counts (passed/total per suite) in PLAN.md as the regression floor.

## 9. Done when
- [ ] `develop-new-features` contains `7a355e9`, confirmed with `git ls-remote`.
- [ ] PROTOCOL v1.1 is committed with a version note.
- [ ] CI runs on `main` PRs and covers Identity.Tests, AiGateway.Tests and Jest.
- [ ] A green CI run is recorded with baseline test counts.
- [ ] Tickets 176–207 are registered in FIX-STATUS and objection 11 is closed.
- [ ] Test DB `yourinterview-postgres-test` (port 5434, own volume) and `docker-compose.test.yml` exist, and E2E runs against them ([PREREQUISITES](PREREQUISITES.md) P1).
- [ ] `scripts/dotnet-in-docker.sh` runs build, test and `dotnet ef` in `mcr.microsoft.com/dotnet/sdk:8.0` (P2).
- [ ] Every test project's connection string reads an environment override; no hard-coded `localhost:5432` is left (P2).
- [ ] `scripts/backup-real-db.sh` writes a timestamped `pg_dump` outside the repo, and it has been run once (P1).
- [ ] The test DB is seeded with the admin, the service account, and test users holding copies of Forrest's keys. No key appears in any log (P6).

## 10. Risks and open items
- Identity.Tests and AiGateway.Tests may fail once CI runs them, because they have never run there. Fix them inside this slice before going green. Don't skip them.
- PROTOCOL §0 says only Forrest or the reviewer may edit PROTOCOL. The executor prepares the diff and Forrest approves it.
