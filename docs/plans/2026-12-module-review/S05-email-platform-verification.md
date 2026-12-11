# S05: Email platform and email verification

Priority **P0**. Depends on S01. Unblocks S06, S08 and S15.

## 1. Goal and decisions implemented
- Amazon SES sends transactional email and must reach the inbox at Gmail, Outlook/Hotmail, Yahoo, iCloud, QQ and 163.
- Email verification is required before an account can be used:
  - Login shows "check your email" until the link is clicked.
  - The link expires after 24 hours.
  - Resend is rate-limited.
- Google sign-ins and existing accounts count as verified.

## 2. Current state
- **No email code anywhere.** No SMTP, MailKit or SES references in `src/`, `web/src` or `Directory.Packages.props`.
- **Register** (`src/Services.Identity/Application/Auth/AuthHandlers.cs:167-195`) creates the user and immediately issues tokens through `AuthResponseBuilder.BuildAsync` (`:134-163`).
- **AppUser** (`src/Services.Identity/Domain/AppUser.cs:12-43`) has no verification field.
- **Google callback** (`src/Services.Identity/Api/GoogleAuthController.cs:68-144`) requires `EmailVerified` from Google and auto-registers new users at `:114-128`.
- **Outbox template:** `AnalysisJobDispatcher` (`src/Services.Interviews/Infrastructure/Services/AnalysisJobDispatcher.cs:23-120`). It is a DB ledger with states Pending → Dispatched → Succeeded/Failed/Dead, polls every 10s, has backoff and MaxAttempts, and uses an idempotency key.

## 3. Model / DB
- **`BuildingBlocks/Email/EmailOutboxMessage.cs`**: an entity mapped by each service that sends email.
  - Fields: Id, To, Template, Culture, ModelJson, Status (Pending, Sent, Failed, Dead), Attempts, NextAttemptAt, LastError (max 1000), ProviderMessageId, CreatedAt, SentAt, IdempotencyKey (unique, nullable).
  - Table: `email_outbox`.
  - Identity is the only sender: S15 routes reminder emails through Identity.
- **Identity migration `S05_EmailVerification`:**
  - `users.EmailVerifiedAt timestamptz NULL`, backfilled to `now()` for every existing row.
  - `email_verification_tokens`: Id, UserId, TokenHash (SHA-256, unique), ExpiresAt, UsedAt, CreatedAt. Index on (UserId, CreatedAt).
  - `email_outbox`.
- **Google sign-in** sets `EmailVerifiedAt` at auto-registration and for existing users who sign in with Google.

## 4. API / backend
- **`BuildingBlocks/Email/`:**
  - `IEmailSender.SendAsync(EmailMessage)`.
  - `SesEmailSender`: uses `AmazonSimpleEmailServiceV2Client.SendEmailAsync` and sends both an HTML and a text body. It reads `Email:FromAddress` and `Email:ConfigurationSet` (optional, for bounce and complaint events).
  - `LogEmailSender`: writes to the logger and keeps the row for the dev endpoint.
  - `EmailTemplateRenderer`: embedded resources `Templates/{template}.{culture}.html|txt` with `{{Placeholder}}` substitution and HTML-encoded values.
  - `AddEmail(builder)` chooses the sender from `Email:Provider` (`Ses` or `Log`).
  - `EmailOutboxDispatcher : BackgroundService`, a copy of the `AnalysisJobDispatcher` pattern: poll every 10s, batches of 20, up to 6 attempts with exponential backoff.
- **Templates (zh, en, fr):** `verify-email`, `reset-password` (S06), `account-deletion-scheduled` (S08), `account-deleted` (S08), `round-reminder` (S15). The culture comes from `AppUser.PreferredLanguage`.
- **Identity endpoints:**
  - `POST /api/auth/register`:
    - Creates the user and a verification token: 32 random bytes, base64url, stored hashed with `TokenHasher` (`src/Services.Identity/Infrastructure/Security/PasswordHasher.cs:96-101`).
    - Enqueues `verify-email` with the link `{App:PublicBaseUrl}/verify-email?token=…`.
    - Returns **202** `{status:"verificationRequired", email}`. **No tokens are issued.**
  - `POST /api/auth/login`: unverified users get 403 ProblemDetails with code `auth.emailNotVerified`. The check runs after the password check, so it can't be used to find out whether an email is registered.
  - `POST /api/auth/verify-email {token}`:
    - Valid and unused → sets `EmailVerifiedAt`, marks the token used, writes an audit entry, then returns tokens via `BuildAsync` so the user is signed in.
    - Expired → 410 `auth.verificationExpired`.
    - Invalid → 400.
  - `POST /api/auth/resend-verification {email}`:
    - Always returns 202.
    - Limited to 3 per hour per email (count tokens created in the last hour) plus the gateway `auth` IP limit.
    - Previous unused tokens are invalidated.
  - Dev only, `GET /api/auth/dev/outbox?to=`: registered only when `Email:Provider=Log` **and** `ASPNETCORE_ENVIRONMENT` is Development. Returns the latest rows for E2E.
- **Gateway:** add `verify-email` and `resend-verification` to the anonymous allowlist (S01). Block `/api/auth/dev/**` at the gateway unless E2E mode (`Gateway:AllowDevRoutes=true`).

## 5. UI
- **Register** (`web/src/app/features/auth/register.component.ts`): on 202, show a "Check your inbox at {email}" panel with a Resend button and a 60s cooldown.
- **Login** (`login.component.ts`): on `auth.emailNotVerified`, show an inline notice with a Resend button.
- **New public route `/verify-email`** (outside the shell, `app.routes.ts`): a standalone `VerifyEmailComponent`.
  - Reads `token`, POSTs it, stores the tokens through `AuthService.completeExternalLogin` (`core/auth/auth.service.ts:76`) and goes to `/dashboard`.
  - Shows error states for expired and invalid tokens, each with resend.
- **i18n:** keys `auth.verify.*` in zh, en and fr.

## 6. Integration
- **Env** (`.env.example`, compose identity service): `Email__Provider`, `Email__FromAddress` (e.g. `no-reply@<domain>`), `Email__ConfigurationSet`, `AWS_REGION`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `App__PublicBaseUrl`.
- **Deliverability runbook**, a new file `docs/plans/2026-12-module-review/runbooks/ses-setup.md`:
  1. Create the SES domain identity with Easy DKIM (3 CNAMEs).
  2. Custom MAIL FROM subdomain (MX + SPF `v=spf1 include:amazonses.com ~all`).
  3. DMARC `v=DMARC1; p=quarantine; rua=mailto:…`.
  4. Request production access to leave the sandbox.
  5. Configuration set with SNS bounce and complaint topics.
  6. Test sends to Gmail, Outlook, Yahoo, iCloud, QQ and 163, checking inbox vs spam.
  7. Keep the text and HTML parts. Use no URL shorteners. Use a consistent From.
- **CI/E2E:** `Email__Provider=Log` and `Gateway__AllowDevRoutes=true`.

## 7. Libraries and assets
- **NuGet:** `AWSSDK.SimpleEmailV2` (latest 3.7.x), added to `Directory.Packages.props`.
- **Assets:** 5 templates × 3 languages × html/txt under `src/BuildingBlocks/Email/Templates/`.

## 8. Tests
- **BuildingBlocks.Tests:**
  - Renderer: placeholders, HTML encoding, culture fallback to en.
  - Dispatcher: retries with backoff, stops after max attempts. Use a fake sender.
- **Identity.Tests** (real Postgres, `WebApplicationFactory`; Identity has none yet, so build the factory here following `DeleteAuthorizationApiTests`):
  - Register returns 202, has no tokens, and puts one row in the outbox.
  - Login while unverified returns 403 `auth.emailNotVerified`.
  - Verify signs the user in; a reused token returns 400; an expired one returns 410.
  - The 4th resend within an hour is not enqueued.
  - Google auto-registration is verified immediately.
  - The migration backfill marks existing users verified.
- **Playwright** `web/e2e/s05-register-verify.spec.ts`: register, read the link from `/api/auth/dev/outbox`, open it, land on the dashboard.
- **Jest:** a helper that extracts the token param.

## 9. Done when
- [ ] The Email building block (SES and Log senders, templates, outbox dispatcher) is merged with tests.
- [ ] Register requires verification. Login blocks unverified users. Verify and resend work.
- [ ] Existing users and Google users count as verified.
- [ ] The `/verify-email` page and the resend UX are in zh, en and fr.
- [ ] The SES runbook is written, and the DNS records and sandbox exit are done in the real domain (an external step recorded with evidence).
- [ ] The E2E register → verify flow is green in CI.

## 10. Risks and open items
- **External:** Forrest must own the domain and the AWS account. Until SES production access is granted, mail goes only to verified addresses. Mark that **BLOCKED-EXTERNAL** if it is still pending.
- **QQ and 163 deliverability:** these filter heavily. Check inbox placement in the runbook test and consider a dedicated IP later.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #42, `9e3c18a1`, 2026-12-11).
- The backfill is off unless a cutoff is configured. It must run before any real-DB start.
- Existing, Google and admin-created accounts count as verified.
- Verification tokens are hashed, single-use, valid for 24h. Resend is limited to 4 mails per hour.
- Automated tests use the Log sender. The live SES send, DNS and sandbox exit stay BLOCKED-EXTERNAL (P3). Inbox checks are open (P4).
- Evidence: `evidence/S05-live.md`.
