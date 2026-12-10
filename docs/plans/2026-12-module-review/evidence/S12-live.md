# S12 live check: round state and source labels

Status: **PASSED** on an isolated stack (own compose project `s12live`). No shared or real data was used.

## Stack

- Compose project `s12live`: `docker compose -p s12live --env-file <scratch>/s12.env -f docker-compose.yml -f <scratch>/s12-live.override.yml up -d --build --wait postgres rabbitmq identity jobs interviews gateway knowledge assessment analytics aigateway`
- Containers suffixed `s12-` (`s12-postgres`, `s12-rabbit`, `s12-identity`, `s12-jobs`, `s12-interviews`, `s12-gateway`, `s12-knowledge`, `s12-assessment`, `s12-analytics`, `s12-aigateway`). Nothing published on 5432 or 5434, and no shared containers touched.
- Database: `s12-postgres` inside the project network (`Host=postgres`), no host port. The override and env file live in the scratchpad and are not committed.
- Gateway: `http://127.0.0.1:5310`. Web: Angular dev server on `http://127.0.0.1:4310`, proxying `/api` to 5310.
- `GET /health/live` returns 200 once the four unstarted-by-default clusters are up. The gateway health check covers all seven business clusters, so a partial stack reports 503 (`Unhealthy`).
- Login as the seeded admin returns 200.
- Real-stack containers (`yourinterview-*`, port 5200 and 5432) and the test DB (`yourinterview-postgres-test`, 5434) were not used or stopped.

## Run

Command: `E2E_WEB=http://127.0.0.1:4310 E2E_API=http://127.0.0.1:5310 S12_EVIDENCE_DIR=<repo>/docs/plans/2026-12-module-review/evidence npx playwright test e2e/s12-awaiting-result.spec.ts --reporter=list`

- Run 1 (after the spec fixes): `1 passed (2.7s)`
- Run 2 (clean re-run): `1 passed (3.7s)`; afterwards no `E2eS12Role` application is left in Tracker.

The spec steps (`web/e2e/s12-awaiting-result.spec.ts`):

1. The seeded admin creates an entry and a Tracker application (`Applied`) and links them (`link-application`).
2. Round 1 (the auto-created first round) is dated three days ago with no outcome. Round 2 is added undated.
3. Playbook detail shows Round 1 as "Awaiting result" with the awaiting bar and the Passed / Rejected / Still waiting buttons. Round 2 shows "Date TBD" and "Unscheduled". The next step reads "Record the result of Round 1". Evidence: `S12-01-awaiting-result.png`, `S12-02-undated-round.png`.
4. Clicking Rejected saves the round (`outcome = Rejected`) and removes the bar.
5. The Tracker application status becomes `Rejected` (asserted via `GET /api/jobs/applications/{id}` with polling, which covers the async event path). This was observed on the second run.
6. Tracker list drawer for that application: screenshot `S12-04-tracker-outcome.png`.
7. Round 2 shows the date-TBD bar. "Set date" with a date ten days ahead saves; the bar disappears, the timeline node shows the date without the `tbd` class, and the outcome stays `Pending`. Evidence: `S12-03-date-set.png`.

## Findings

- **Tracker drawer status select (pre-existing, Tracker-owned, not changed):** the Tracker drawer's status `<select>` (`application-detail-dialog.component.ts:445`) lists only the five pipeline stages. A `Rejected` application therefore shows "Saved" in the select (first option), and the timeline shows the furthest stage reached. The API status is `Rejected`. S12 did not change Tracker files, per the slice scope. Raise as a follow-up for the Tracker owner.
- **Entry creation auto-creates a first round** (already true before S12; noted in t183). The spec uses it as Round 1.

## Evidence files

- `docs/plans/2026-12-module-review/evidence/S12-01-awaiting-result.png`
- `docs/plans/2026-12-module-review/evidence/S12-02-undated-round.png`
- `docs/plans/2026-12-module-review/evidence/S12-03-date-set.png`
- `docs/plans/2026-12-module-review/evidence/S12-04-tracker-outcome.png`

## Teardown

`docker compose -p s12live --env-file <scratch>/s12.env -f docker-compose.yml -f <scratch>/s12-live.override.yml down` (no `-v`). The project volumes are kept, so a re-run is possible. The Angular dev server on 4310 was started by this run and stopped afterwards.
