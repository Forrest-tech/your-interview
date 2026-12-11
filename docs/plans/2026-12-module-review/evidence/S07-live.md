# S07 live check: Turnstile and auth hardening

Date: 2026-12-10. Branch `feature/s07-turnstile-auth`, implementation commit `9a986bd`.

## Setup (isolated from the real stack)
- Compose project `yi-s07` ran only `identity` and `gateway` (`--no-deps`). The real stack on 5200 and 5432 was not touched.
- Identity used the **test DB** (`yourinterview-postgres-test`, port 5434), set by a scratch override outside the repo.
- Turnstile used Cloudflare's published test keys (site `1x00000000000000000000AA`, secret `1x0000000000000000000000000000000AA`).
- Gateway was published on `127.0.0.1:5201`. The Angular dev server ran on `127.0.0.1:4207` (`ng serve`, proxy to 5201). Port 4201 was already in use.
- The `.env` was passed to compose by path. No values were printed.

## Results

| # | Check | Result |
|---|---|---|
| 1 | `GET /api/auth/client-config` via gateway | 200 `{"turnstileSiteKey":"1x00000000000000000000AA","googleEnabled":false}`. Key read from env. |
| 2 | `/login` and `/register` render the widget | Cloudflare Turnstile widget rendered with the test key and showed "Success!". |
| 3 | Register through the UI (widget token) | `POST /api/auth/register` returned **201 Created**. Test account created in the test DB only. |
| 4 | Wrong-password login through the UI | `POST /api/auth/login` returned **401** with "邮箱或密码不正确". The widget reset to "Verifying" and Sign in stayed disabled until a new token. |
| 4a | `auth.login.failed` row in the test DB | One row: Action `auth.login.failed`, Resource `AppUser`, ResourceId = user id, Detail `wrong_password`, Success `f`, UserId set, IpAddress and UserAgent recorded. The attempted password is not stored. |
| 5 | Login without `turnstileToken` (curl via gateway) | **400** `{"code":"auth.botCheckFailed","detail":"人机验证失败,请重试"}`. The audit count stayed at 1, so a bot-check failure is not recorded as a login failure. |
| 6 | Dashboard after login | "Failed to load" on the widgets. Expected: Jobs, Interviews and the other services are not running in this isolated stack. |

## Automated test evidence
- `Services.Identity.Tests` 100/100 against the test DB (5434, `REQUIRE_TEST_DB=1`). Includes the 7 new `S07TurnstileAuthTests`.
- `BuildingBlocks.Tests` 246/246. Includes the 16 new `TurnstileVerifierTests` (success, failure codes, HTTP error, network error, 0.2 s timeout fails closed, missing token, missing secret, disabled in Development, disabled outside Development, config binding, startup rejection).
- `Services.Gateway.Tests` 7/7. Includes the existing `Login_TwentyFirstAttemptFromOneIp_Returns429`, which covers the auth rate limit.
- Web: `npx tsc --noEmit` 0 errors. `npm test` 69 suites, 1178 tests. `npm run build` passed.

## Blocked / conflicts
- **Production go-live (BLOCKED-EXTERNAL, PREREQUISITES P5):** the real Turnstile site and keys for the production hostname are not created. Compose and `.env.example` default to the public test keys, which always pass. Production must override `TURNSTILE_SITE_KEY` and `TURNSTILE_SECRET_KEY`.
- **Forgot-password (depends on S06):** no `/api/auth/forgot-password` handler exists yet (only the gateway route). The widget and server check for forgot-password are not built. `TurnstileVerifier` is ready for S06 to reuse.
- **Dark mode:** `web/src` has no dark mode. The widget uses the light theme and says so in `turnstile.helpers.ts`.
- **Logto sign-in and sign-up** have their own human verification (Logto hosted pages). They are outside the legacy form and were not changed.
- **`auth.login.failed` for unknown emails:** the spec says "UserId if known". I also write a row for unknown emails (UserId null, Detail `unknown_account`). The email itself is not stored.
- **E2E (Playwright):** `web/e2e/helpers.ts` and `health.setup.ts` now send the dummy token `XXXX.DUMMY.TOKEN.XXXX`. The full E2E suite was not run because it needs the whole stack.
- **Admin stats:** the audit rows exist, but the admin stats endpoint was not checked live.
- **Mainland China reachability** of challenges.cloudflare.com is untested (S07 §10).
- The turnstile script is loaded from `challenges.cloudflare.com`, so the CSP note in S07 §6 applies once a CSP exists. No CSP exists today.
