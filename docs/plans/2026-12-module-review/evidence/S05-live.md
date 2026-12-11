# S05 live check (2026-12-10)

Branch `feature/s05-email-verification` (base `origin/develop-new-features` @ `e8dc07a`). Stack: isolated compose project `yi-s05`, identity + gateway only, gateway on `127.0.0.1:5230`, web dev server on `localhost:4300` (proxy to 5230). Email provider `Log`. Database `yi_s05_live` on the test Postgres (5434). Real DB (5432), gateway 5200 and web 4200 were not touched.

## 1. Identity and gateway containers

- `docker compose -p yi-s05 -f docker-compose.yml -f <scratch override> up -d --no-deps identity gateway` (no dependencies started).
- identity healthy; EF applied the full history on the empty DB (`InitialCreate`, `AddLogtoUserMapping`, `S05_EmailVerification`).
- Templates present in the published image: `Templates/verify-email-{en,fr,zh}.{html,txt}`.

## 2. API round trip through the gateway (Python, `smoke2.py`)

```
1 register: 202 {'status': 'verificationRequired', 'email': '<test address>'}
2 outbox row: verify-email culture=en status=Sent attempts=1 providerMessageId=log-...
   verify link: http://localhost:4300/verify-email?token=<redacted>
3 login before verify: 403 auth.emailNotVerified
4 verify: 200 signed-in=True
5 verify reused token: 400 auth.verificationInvalid
6 login after verify: 200 accessToken=True
7 /me with token: 200
8 resend after verified: 202
   outbox rows for address: 1
9 unknown token: 400 auth.verificationInvalid
```

## 3. Dev route gate

- Default gateway config (`Gateway:AllowDevRoutes` unset): `GET /api/auth/dev/outbox` returned `HTTP 404 {"code":"gateway.routeNotFound"}`.
- Isolated stack (`GATEWAY_ALLOW_DEV_ROUTES=true`): outbox readable, as the E2E spec requires.

## 4. Browser walkthrough (Browser pane, `localhost:4300`)

- Register form: filled, human check ticked, submitted. Result: "Check your inbox" panel with the address and a resend button. No dashboard redirect.
- Login with the unverified account: red notice "Your email is not verified yet. Click the link we sent you, or resend it below." and a resend button. Sign-in blocked.
- Opened the verification link from the outbox. The address bar lost the token (`/verify-email`), the page showed "Verifying your email…", then landed on `/dashboard` with the greeting "Welcome back, <name>". The "Failed to load" card on the dashboard is expected: the business services are not part of this stack.
- `/verify-email?token=not-a-real-token`: "This link is invalid or was already used. Enter your email to get a new one." with an email field. Resend stays disabled until an address is entered.
- Not verified: the zh copy was not checked visually. The UI stayed in English after setting `yi.lang=zh`. The zh/fr strings are present in the dictionary and the Jest and build checks pass.

## 5. Playwright spec (`web/e2e/s05-register-verify.spec.ts`)

```
✓ register, verify through the mailed link, then sign in (7.3s)
1 passed (12.3s)
```

Run with `E2E_WEB=http://localhost:4300 E2E_API=http://127.0.0.1:5230` and a temporary config that skips the shared `globalSetup` (it waits for every business service). The browser was the locally installed Google Chrome; Playwright's bundled browser was not downloaded. The temporary config was deleted after the run.

## 6. Teardown

- `docker compose -p yi-s05 ... down` (no `-v`): containers and network removed. No `yi-s05` containers remain.
- Dev server on 4300 stopped (the process started in this session).
- Database `yi_s05_live` dropped on the test Postgres.

## 7. Side event during the run

The test Postgres container `yourinterview-postgres-test` was not present when the BuildingBlocks/Identity suite was re-run in the same session (the `yi-test` stack had been removed by someone else). I started only its `postgres` service again with `docker compose -p yi-test -f docker-compose.yml -f docker-compose.test.yml up -d postgres` (port 5434, existing volume `yi-test_pgdata_test`). No other `yi-test` services were started.

## Blocked/conflicts

1. **Logto dual track.** `environment.ts` has `logto.enabled=false`, and the legacy register/login is default-on (`Auth:LegacyRegistrationEnabled=true`, `IssuanceEnabled=true`). S05 implements the legacy path. When `logto.enabled` is true, `/register` redirects to Logto's own sign-up, which has its own verification. The two paths are not reconciled.
2. **Resend limit wording.** The spec says "3 per hour" but also "the 4th resend is not enqueued". Implemented: 4 verification mails per hour per user, counting the registration mail, so 3 resends are allowed and the 4th is not queued (`EmailVerificationOptions.MaxVerificationEmailsPerHour=4`). Forrest to confirm.
3. **Accounts treated as verified.** Google sign-ins, existing accounts, seeded accounts, admin-created accounts and Logto-imported accounts are all marked verified. Admin-created and Logto-imported are a product call, not spelled out in the spec. Forrest to confirm.
4. **Backfill on the real DB.** The schema migration adds `users.EmailVerifiedAt` as NULL and does not backfill. The backfill runs only when `EmailVerification:BackfillExistingUsersBefore` is set to an ISO time, and only for accounts created before that time. Until it runs on the real DB, the 14 existing accounts cannot log in. Do not set this on the real DB without Forrest's OK.
5. **Templates beyond verify-email.** Spec §7 lists five templates. Only `verify-email` (zh/en/fr) is delivered. `reset-password` (S06), `account-deletion-*` (S08) and `round-reminder` (S15) belong to those slices.
6. **Two SMTP paths.** Spec §3 says there are no SMTP references in `src/`. `Services.Identity/Application/Logto/RejectionNotifier.cs` (ticket 248) already sends mail with `System.Net.Mail`. S05 does not change it. Consolidation is for S08.
7. **Verification link in the outbox.** The link with the raw token is stored in `email_outbox.ModelJson` so the dev endpoint and E2E can read it. The token is single-use and lasts 24 hours. Open item: scrub `ModelJson` after send, or purge outbox rows, in S08.
8. **Google path not covered by automated tests.** The Google callback needs an external OAuth round trip. The change (`MarkEmailVerified`) is in code and reviewed, but not tested.
9. **Template resource names.** `verify-email.{lang}.html` was dropped in favour of `verify-email-{lang}.html`. The `.{lang}.` suffix is treated by MSBuild as a resource culture and the three languages collapsed into one manifest name, so the image had no templates. Fixed in commit history of this branch; the unit tests cover all three languages.

## BLOCKED-EXTERNAL (Forrest)

- SES domain identity, Easy DKIM (3 CNAMEs), custom MAIL FROM, DMARC (runbook steps 2-4).
- SES configuration set with SNS bounce and complaint topics (step 5).
- Production access request (sandbox exit) (step 6).
- IAM user with `ses:SendEmail` and `ses:SendRawEmail` and the `AWS_*` / `Email__*` values in `.env` (step 7, P3).
- Live send through SES, and the inbox placement test at Gmail, Outlook, Yahoo, iCloud, QQ and 163 (step 8, P4). Nothing was sent during this session.

## Automated results on the final branch

- BuildingBlocks 249/249 (230 baseline + 19 new).
- Identity 106/106 (93 baseline + 13 new; WAF on test DB 5434).
- Gateway 7/7.
- Web Jest 69 suites / 1184 tests; `tsc --noEmit` clean; `npm run build` (includes `check-templates`) succeeds with pre-existing warnings only.
