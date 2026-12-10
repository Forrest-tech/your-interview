# S14 live check: calendar by month including past rounds

Status: **PASSED** on an isolated stack (compose project `s14live`, gateway `5320`, web dev server `4320`). Nothing was run against 4200, 5200, 5432 or 5434, and the `yi-test` project was not touched.

## Stack

- Bring-up: `docker compose -p s14live --env-file <scratch>/s14.env -f docker-compose.yml -f <scratch>/s14-live.override.yml up -d --wait postgres rabbitmq identity jobs interviews gateway knowledge assessment analytics aigateway`
- Override (scratchpad, not committed): containers renamed `s14-*`, Postgres and RabbitMQ publish no host ports, all `ConnectionStrings__*` point at `Host=postgres` on the project network, gateway publishes `5320:8080`, Postgres volume `s14pgdata`.
- Web: `ng serve --port 4320 --proxy-config <scratch>/s14-proxy.json` (`/api` and `/hubs` proxied to 5320).
- Checks: `GET /health/live` on 5320 returned 200; `http://127.0.0.1:4320/` returned 200.
- Seeded admin login worked (credentials read from the scratch env file, not recorded here).

## User actions and results

Playwright drove the real UI in Chromium. Command:

`E2E_WEB=http://127.0.0.1:4320 E2E_API=http://127.0.0.1:5320 S14_EVIDENCE_DIR=<repo>/docs/plans/2026-12-module-review/evidence npx playwright test e2e/s14-calendar-month.spec.ts --reporter=list`

Result: `1 passed (2.9s)`.

Steps (`web/e2e/s14-calendar-month.spec.ts`):

1. The admin creates an entry. Round 1 is set to last month's 15th with outcome Rejected. Round 2 ("Final") is added with no date.
2. The Calendar opens. The side panel "Rounds without a date (1)" lists `E2eS14Co` / `E2eS14Role · Final`.
3. "Previous month" (November 2026) shows the chip `E2eS14Co` / Technical on the 15th, with the outcome chip (Rejected). Evidence: `S14-01-past-month.png`.
4. The undated panel is still visible after the month change.
5. "Today" returns to the current month, and the November chip is no longer in the grid.
6. Cleanup deletes the entry.

## API checks (isolated stack, admin token)

| Request | Result |
|---|---|
| `GET /api/interviews/rounds?from=2026-11-01&to=2026-12-12` | 200 |
| `GET /api/interviews/rounds?from=2026-11-01&to=2027-01-01` (62 days inclusive) | 200 |
| `GET /api/interviews/rounds?from=2026-11-01&to=2027-01-02` (63 days) | 400 `Rounds.RangeTooLong` |
| `GET /api/interviews/rounds?from=2026-12-05&to=2026-12-01` | 400 `Rounds.RangeReversed` |
| `GET /api/interviews/rounds?from=bad&to=2026-12-01` | 400 `Rounds.RangeInvalid` |
| `GET /api/interviews/rounds/undated` | 200 |
| `GET /api/interviews/rounds/upcoming?days=30` (Dashboard) | 200 |
| `GET /api/interviews/rounds/upcoming?days=0` | 200 (clamped to 1) |

## Evidence files

- `docs/plans/2026-12-module-review/evidence/S14-01-past-month.png`

## Teardown

`docker compose -p s14live --env-file <scratch>/s14.env -f docker-compose.yml -f <scratch>/s14-live.override.yml down` (no `-v`). The Angular dev server on 4320 was stopped afterwards.

## Notes

- The first bring-up failed because the connection strings hard-coded `postgres` while the Postgres container used `PGPASSWORD_LOCAL` from the env file. The override was changed to interpolate `${PGPASSWORD_LOCAL}`, and the stack was then recreated. The data is unaffected.
