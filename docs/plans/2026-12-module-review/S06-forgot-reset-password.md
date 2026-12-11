# S06: Forgot and reset password

Priority **P0**. Depends on S05 (email) and S07 (Turnstile on the forgot form).

## 1. Goal and decisions implemented
- M1: forgot-password by email for a public app.
- The forgot form is protected by Turnstile.

## 2. Current state
- **No forgot or reset flow.** Only `POST change-password`, which needs a login (`src/Services.Identity/Api/AuthController.cs:85`).
- **Change-password already does the right clean-up:** it revokes every refresh token (`AuthHandlers.cs:315-317`). Reuse that logic.
- **Google-only users** have a random, unusable hash (`GoogleAuthController.cs:114-128`).

## 3. Model / DB
- Identity migration `S06_PasswordReset` adds table `password_reset_tokens`:
  - Columns: Id, UserId, TokenHash (unique), ExpiresAt (30 minutes), UsedAt, CreatedAt, RequestedIp.

## 4. API / backend
- **`POST /api/auth/forgot-password {email, turnstileToken}`**
  - Verifies the Turnstile token (S07).
  - Always returns 202, whether or not the account exists.
  - If the user exists and is active, it invalidates earlier unused tokens, creates a new one, and enqueues the `reset-password` email with the link `{PublicBaseUrl}/reset-password?token=`.
  - Limit: 3 per hour per email.
- **`POST /api/auth/reset-password {token, newPassword}`**
  - Runs the same password validator as register (`AuthHandlers.cs:49-68`).
  - On success it:
    - sets the hash
    - sets `LastPasswordChangedAt`
    - clears `MustChangePassword`
    - resets `FailedLoginAttempts` and `LockedUntil`
    - rotates `SecurityStamp`
    - revokes all refresh tokens
    - marks the token used
    - writes the audit entry `auth.password_reset`
  - It returns 204, and the user then signs in normally.
  - It also marks the email as verified: receiving the reset link proves the user owns the address.
  - An expired token returns 410 `auth.resetExpired`; an invalid one returns 400.
- **Google-only accounts:** the same flow sets a first password, so the account can then sign in either way.
- **Gateway:** add both routes to the anonymous allowlist with the `auth` rate policy.

## 5. UI
- **Login page:** add a "Forgot password?" link.
- **`/forgot-password`** (public): an email field and the Turnstile widget. The success message is always the same.
- **`/reset-password?token=`** (public): new password and confirm, with password-rule hints matching the backend validator. On success it goes to `/login?reset=1` with a toast.
- **i18n:** keys `auth.forgot.*` and `auth.reset.*` in zh, en and fr.

## 6. Integration
- Uses the `reset-password` email template from S05.

## 7. Libraries and assets
None.

## 8. Tests
- **Identity.Tests:**
  - An unknown email returns 202 and sends no email.
  - A known email returns 202 and puts one row in the outbox.
  - Reset works, and the old refresh token is rejected afterwards.
  - A reused token returns 400.
  - An expired token (with a clock-shifted `ExpiresAt`) returns 410.
  - A weak password returns 400.
  - A Google-only user can set a password and log in.
- **Playwright `s06-forgot-reset.spec.ts`:** forgot → read the outbox → reset → log in with the new password.

## 9. Done when
- [ ] The forgot and reset endpoints are built, enumeration-safe and rate-limited.
- [ ] A reset revokes every session and is audited.
- [ ] The UI pages work in all 3 languages.
- [ ] Identity tests and E2E are green.

## 10. Risks and open items
None.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #57, `db49c8b8`, 2026-12-11). Decisions taken where the spec was open:
- Forgot-password mail limit: at most 3 per user per hour, counted from `password_reset_tokens`. Over the limit it returns 202 and queues nothing.
- A new request invalidates older unused links, so only the newest one works.
- Lifetime is 30 minutes (`PasswordReset:TokenLifetimeMinutes`), shorter than the verify token.
- Pending-deletion, purging and disabled accounts: forgot sends nothing, and reset returns 400.
- A reset revokes all refresh tokens, rotates the SecurityStamp and writes audit `auth.password_reset`.
- Password rules moved into `PasswordPolicy.Apply`, shared by register and reset. Rules and messages are unchanged.
- The new backend error codes are English.
- Playwright `s06-forgot-reset.spec.ts` is written, not run.
