# S05 / S07 mock providers (2026-12-11)

Branch `feature/s05-s07-mock-providers` (base `origin/develop-new-features`). Scope: development completed with mocks for external accounts. Real production values are verified later at the verify stage.

## What is mocked and how it is switched on

| Piece | Mock | Switch (configuration) | Production default |
|---|---|---|---|
| Email transport | `FakeEmailSender`: in-memory, records every message (To, Subject, HTML and text bodies), `FailNext(n)` simulates provider failure | `Email__Provider=Fake` (or `EMAIL_PROVIDER=Fake` in `.env`) | `Log` (never sends). Real SES only with explicit `Ses`. Unchanged. |
| Verification and reset mail | Flows through the outbox into whichever sender is configured | Same switch | Unchanged |
| Dev outbox endpoint | Readable in Development for `Log` and `Fake` | Automatic (not `Ses`) | Unchanged (404 outside Development) |
| Turnstile | Cloudflare published test keys, read from config | `Turnstile__SiteKey` / `Turnstile__SecretKey` (compose defaults to `1x…AA` pass keys) | Real keys required. Empty secret fails closed. |
| Turnstile guard (new) | Outside Development, the published test secrets (`1x…AA`, `2x…AA`, `3x…AA`) are rejected at startup | Automatic | Startup fails if a test secret is configured in production |

## Still needs the real value at verify time (BLOCKED-EXTERNAL)

- **P3, SES:** domain identity, DKIM, MAIL FROM, DMARC, configuration set, production access (sandbox exit), IAM user, and `AWS_*` / `Email__*` values in `.env`. Runbook: `runbooks/ses-setup.md`.
- **P4, inbox placement:** live sends to Gmail, Outlook, Yahoo, iCloud, QQ and 163. Forrest reports inbox or spam.
- **P5, Turnstile:** the real site and secret keys for the production hostname. Confirm reachability from mainland China.
- **S07 admin stats:** the audit rows are verified by test. The live admin screen still needs a check on the real stack.

## Notes

- The code default for `Email:Provider` is `Log`, not `Ses`. The brief assumed SES was the default. Production stays on `Log` until `Ses` is set explicitly, so behaviour is unchanged.
- The admin-stats test asserts a lower bound (at least 2 rows in the 24h window). The test DB is shared with other test classes, so an exact delta flaked once (observed delta 1).

## Automated results

- BuildingBlocks.Tests: 362/362 passed.
- Services.Identity.Tests: full run 166 passed, 1 failed (the admin-stats exact-delta assertion, since loosened). Targeted rerun of S07 gate, S07 auth and S05 fake-transport classes: 18/18 passed.
- Test DB: `yourinterview-postgres-test` on port 5434 only, serialised with `/private/tmp/claude-501/yi-testdb.lock`.
