# Prerequisites for building and verifying the plan end to end

Decided with Forrest on 2026-12-08. Linked from [PLAN.md](PLAN.md) §0.

## What the machine already has (read-only check, 2026-12-08)
- **Docker 29.9:** the full stack runs in 13 containers. Postgres is published on `5432`.
- **Frontend tooling:** Node 26, npm 11, and Playwright with Chromium.
- **GitHub:** `gh` is logged in as `Forrest-tech` with push access.
  - `develop-new-features` = `523bef6`
  - `main` = `87e9dfe`
- **`.env`** contains: `AZURE_SPEECH_KEY/REGION`, `SERVICE_ACCOUNT_*`, `JWT_SIGNING_KEY`, `ADMIN_PASSWORD`, `DEMO_PASSWORD`, `VIEWER_*`, `PGPASSWORD_LOCAL`.
- **Real DB:** 2 saved LLM settings (openai-compatible), 1 Speech setting, 14 users.
- **Missing on the host:**
  - **.NET 8 SDK.** Tests run in a Docker SDK container instead (P2).
  - **psql.** Use `docker exec` instead.
  - **ffmpeg.** It goes in the Assessment image instead (S23).
- **Not configured anywhere:** Google OAuth client, search-provider key, CI repo secrets.

## Decisions

| # | Prerequisite | Decision | Who | Blocks |
|---|---|---|---|---|
| P1 | Protect real data | All tests and E2E run against a **separate test DB**: container `yourinterview-postgres-test` on port 5434 with its own volume. The real DB gets a `pg_dump` before every data migration (S03, S10, S19, S23, S30). Migrations reach it only after they pass on the copy **and Forrest says OK**. | Claude | S00 onward |
| P2 | .NET without a host SDK | `scripts/dotnet-in-docker.sh` runs `mcr.microsoft.com/dotnet/sdk:8.0` with the repo mounted and points it at the test DB via `host.docker.internal:5434`. It is used for build, test and `dotnet ef`. Test connection strings currently hard-coded to `localhost:5432` (for example `Ticket111DeleteTests.cs:17-50`) are changed in S00 to read an environment override. | Claude | S00 |
| P3 | SES and domain | Forrest owns both. He follows [runbooks/ses-setup.md](runbooks/ses-setup.md) and types `AWS_*` and `Email__*` into `.env` **himself**. Automated tests use `Email__Provider=Log`. | Forrest | live parts of S05, S06, S08, S15 |
| P4 | Inbox test mailboxes | Gmail, Outlook/Hotmail, QQ/163 and Yahoo/iCloud, with addresses supplied by Forrest. While SES is in sandbox they are added as verified identities. Forrest reports inbox or spam for each, and the result is recorded as S05 evidence. | Forrest and Claude | S05 evidence |
| P5 | Deployment target | **Local only for now.** Turnstile uses Cloudflare's test keys, `App__PublicBaseUrl=http://localhost:4200`, and CORS stays on localhost. The real Turnstile site, production CORS and hosting are a later **production go-live** step, marked BLOCKED-EXTERNAL in S07 and S26. | Claude | – |
| P6 | Paid AI and Speech keys | Forrest's existing Azure Speech key and saved LLM key are copied into test accounts in the **test DB only**, encrypted after S03. They are never printed or committed. Automated suites use stubs. Live checks are limited to a handful per slice, a few dollars in total. | Claude | live parts of S04, S20, S23, S24 |
| P7 | Google OAuth | Forrest creates a dev OAuth client with redirect `http://localhost:5200/api/auth/google/callback` and puts `Google__ClientId` and `Google__ClientSecret` in `.env`. Live sign-in uses a test Google account, and Forrest completes the Google login step himself. | Forrest | live parts of S05, S06, S08 |
| P8 | GitHub rights | Claude may push slice branches, open PRs and merge them into `develop-new-features` once CI is green, and merge `develop-new-features` into `main` once every suite is green (PROTOCOL v1.1). Every push is confirmed with `git ls-remote`. | Claude | – |
| P9 | Old local data before S30 | S16 adds a "Local data status" line in Settings. Forrest opens the app once in every browser and device he has used, and confirms that each one shows "imported". | Forrest | S30 |

## Forrest's setup checklist
- [ ] **P3:** SES domain identity, DKIM, MAIL FROM and DMARC are set up, and the sandbox exit has been requested (see the runbook). `AWS_REGION`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `Email__FromAddress` and `Email__ConfigurationSet` are typed into `.env`.
- [ ] **P4:** test mailbox addresses for Gmail, Outlook, QQ/163 and Yahoo/iCloud are put in `.env` as `E2E_MAILBOXES` (comma-separated), not in chat. Forrest clicks the SES identity verification mail in each one.
- [ ] **P7:** Google dev OAuth client is created, and `Google__ClientId` and `Google__ClientSecret` are in `.env`.
- [ ] Back up `Credentials__MasterKey` (Claude generates it in S03) to your password manager.
- [ ] **P9:** before S30, open the app in every browser and device you've used.
- [x] Approve the [ticket 73 mockup](mockups/S16-favorites.html) (2026-12-14) and the PROTOCOL v1.1 diff (S00).

## Claude's setup checklist (done as part of S00)
- [ ] Create the `yourinterview-postgres-test` container (port 5434, its own volume) and a `docker-compose.test.yml` override that points the services at it for E2E runs.
- [ ] Add `scripts/dotnet-in-docker.sh` (build, test, ef) and `scripts/backup-real-db.sh` (a timestamped `pg_dump` into `../recordings/db-backups/`, outside the repo).
- [ ] Make every test project's connection string configurable through environment variables.
- [ ] Seed the test DB with the admin, the service account, and test users who get copies of Forrest's keys (P6).
- [ ] Generate `Credentials__MasterKey` into `.env` without printing it, and set the Turnstile test keys and `Email__Provider=Log` for local and CI.

## Rules for secrets
- Every real key is typed into `.env` by Forrest. `.env` is gitignored.
- Claude never echoes `.env` values, and never puts keys in commits, logs, PR text, evidence files or chat.
- Evidence files may say that a key was used, but never show any part of it.

## Not needed
- **Search key (Tavily/Serper).** S24 fetches links through the Jobs fetcher. Prep-source search stays unverified in live use unless Forrest adds a key.
- **CI repo secrets.** CI keeps using Log email, Turnstile test keys, stubbed AI and its fallback JWT key.
