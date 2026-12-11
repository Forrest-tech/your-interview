# S07: Turnstile bot protection and auth hardening

Priority **P0**. Depends on S01.

## 1. Goal and decisions implemented
- Cloudflare Turnstile on sign-up, login and forgot-password, verified on the server.
- Sign-up and login rate limits.
- Failed logins get an audit entry.

## 2. Current state
- **Fake human check:** `web/src/app/features/auth/human-check.component.ts:126-133` shows a 400 ms spinner and then always sets `verified=true`. There's no token and no server check. It's used only to disable submit (`login.component.html:75,93`, `register.component.html:41,52`).
- **Unused rate-limit policy:** the gateway's `auth` policy (20/min per IP) is defined but never attached (`src/Services.Gateway/Program.cs:104-133`). S01 attaches it.
- **Missing audit entry:** Admin stats count `auth.login.failed` (`AdminHandlers.cs:544`), but nothing ever writes it. Login failures only go to the logger.

## 3. Model / DB
None. Audit entries go into the existing `audit_logs` table.

## 4. API / backend
- **`BuildingBlocks/Security/TurnstileVerifier.cs`**, implementing `ITurnstileVerifier.VerifyAsync(token, remoteIp)`:
  - POSTs form data to `https://challenges.cloudflare.com/turnstile/v0/siteverify` with `secret`, `response` and `remoteip`.
  - Times out after 5 s and fails closed.
  - Config: `Turnstile:SecretKey`, plus `Turnstile:Enabled`, which defaults to true and may only be false in Development.
- **Identity:**
  - The register, login and forgot-password request bodies gain `turnstileToken`.
  - The handlers verify it first. A failure returns 400 ProblemDetails `auth.botCheckFailed`.
  - Register additionally runs `ValidationBehavior` (`src/BuildingBlocks/Behaviors/ValidationBehavior.cs`).
- **`GET /api/auth/client-config`** (anonymous) returns `{turnstileSiteKey, googleEnabled}`, so the frontend doesn't bake keys in at build time. Add it to the S01 allowlist.
- **Failed-login audit:** on a wrong password or a locked account, write `auth.login.failed` (UserId if known, IP, UA) through `AuditLog`. Never write the attempted password.
- **Google sign-in** is exempt from Turnstile, because Google already does bot detection.

## 5. UI
- **New standalone `TurnstileWidgetComponent`** (`web/src/app/shared/turnstile/turnstile-widget.component.ts`):
  - Lazy-loads `https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit` once.
  - Renders with the site key from `client-config`.
  - Emits `(token)`. Resets itself after a failed submit or after the token expires (300 s).
  - Theme follows the app's dark mode.
- **Replace `HumanCheckComponent`** in login and register, and use the widget on forgot-password (S06). Delete `human-check.component.ts` and its i18n keys.
- **Errors:** `auth.botCheckFailed` shows "Verification failed, please retry", and the widget resets.

## 6. Integration
- **Env:** `Turnstile__SiteKey` and `Turnstile__SecretKey`. For dev and CI, use Cloudflare's documented test keys:
  - site key `1x00000000000000000000AA` (always passes)
  - secret `1x0000000000000000000000000000000AA` (always passes)
- **CSP:** if a Content-Security-Policy is added later, allow `challenges.cloudflare.com` in script-src and frame-src.
- **Turnstile site:** create it in the Cloudflare dashboard for the production hostname. This is an external step.

## 7. Libraries and assets
- No new packages. Turnstile is loaded with a script tag.

## 8. Tests
- **BuildingBlocks.Tests:** `TurnstileVerifier` with a stub HTTP handler covering success, failure codes, timeout (fails closed) and a disabled check in Development.
- **Identity.Tests:**
  - Register or login without a token returns 400 `auth.botCheckFailed`. Use the verifier stub.
  - A wrong password writes an `auth.login.failed` audit row.
- **Gateway.Tests:** the 21st call to `/api/auth/login` from one IP within a minute returns 429.
- **Playwright:** the login and register specs run against the always-pass test keys. Update `e2e/helpers.ts` only if it logs in through the UI; it currently uses the API, which then needs a token in the body. Allow `Turnstile:Enabled=false` in the CI compose and say so in the slice evidence.

## 9. Done when
- [ ] The fake human check is gone. Turnstile protects register, login and forgot, and is verified on the server.
- [ ] The client-config endpoint is in place. Keys come from env.
- [ ] The `auth.login.failed` audit entry is written. The admin stats now show real numbers.
- [ ] The auth rate limit is verified.
- [ ] Tests and E2E are green.
- [ ] **Production go-live** (BLOCKED-EXTERNAL until hosting is chosen): the real Turnstile site and keys are set for the production hostname ([PREREQUISITES](PREREQUISITES.md) P5).

## 10. Risks and open items
- **Region:** Turnstile is generally reachable from mainland China. Test it from a CN network before launch.
