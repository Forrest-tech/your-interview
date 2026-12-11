# S26: Public legal pages, privacy text and CORS

Priority **P0**. Depends on S08 (deletion), S09 (admin access) and S25 (credits). The privacy text must describe what those slices built.

## 1. Goal and decisions implemented
- **Legal pages reachable logged-out (M1).** They are currently inside the login shell.
- **Privacy text that discloses:**
  - admin read-only content access, with every access audited
  - retention: kept forever, purged on account deletion after a 30-day grace period
  - bring-your-own keys, with content sent to the user's chosen AI and Speech providers
  - processors: Amazon SES and Cloudflare Turnstile
- **CORS fix for public deployment (ARC-18).**

## 2. Current state
- **Routes:** `web/src/app/app.routes.ts` has `terms` at `:116`, `privacy` at `:120` and `copyright` at `:126`, all inside the shell that `authGuard` protects (`:23-27`).
- **One component for all three:** `features/legal/legal.component.ts` picks the content by URL (`:40-45`). The text is a template flagged "not legal advice".
- **Footer links:** in the shell only (`layout/shell.component.html:127-142`). Login and register have none.
- **CORS:**
  - Every service allows a whitelist with credentials (`BuildingBlocks/Hosting/ServiceDefaults.cs:36,50,60,195-199`).
  - The gateway has `WithOrigins(Cors:AllowedOrigins)` with credentials (`Services.Gateway/Program.cs:89-96`).
  - There is no `AllowAnyOrigin` anywhere. Since only the gateway is exposed (compose), services don't need CORS at all.

## 3. Model / DB
None.

## 4. API / backend
- **Services:** register CORS in `ServiceDefaults` only when `Cors:Enabled=true`, which defaults to false in containers. Only the gateway handles browser origins.
- **Gateway:**
  - `Cors:AllowedOrigins` comes from env (`Cors__AllowedOrigins__0=https://<prod-domain>`).
  - Startup fails if the list is empty in Production.
  - Keep `localhost:4200` for Development only.

## 5. UI
- **Public routes:** move `terms`, `privacy` and `copyright` to top-level routes outside the shell, without `authGuard`, using a minimal `PublicLayoutComponent` (logo, language switcher, footer). Signed-in users see the same pages.
- **Links:** add footer links to the login, register, verify-email, forgot and reset pages.
- **Privacy content (zh/en/fr), sections:**
  - data we store
  - where it's stored (self-hosted Postgres and local files)
  - retention forever until deletion
  - account deletion and the 30-day grace period
  - admin access (read-only, reason required, audited)
  - your API keys (encrypted; your data is sent to the providers you configure)
  - processors (Amazon SES for email, Cloudflare Turnstile for bot checks, Google if you sign in with Google)
  - cookies and local storage (tokens and preferences)
  - contact
- **Copyright page:** add the audio credits section from S25.
- **Text style:** keep the "have a lawyer review before launch" banner in the source comment, not in the UI. Mark it as an external review step.
- **i18n:** move the legal texts into i18n keys `legal.privacy.*` and similar, if they aren't there already.

## 6. Integration
- **`.env.example`:** add `Cors__AllowedOrigins__0`.
- **Compose:** remove the per-service CORS env.

## 7. Libraries and assets
None.

## 8. Tests
- **Gateway.Tests:**
  - A preflight from an allowed origin returns 204 with headers.
  - A preflight from an unknown origin gets no CORS headers.
  - Production with empty origins throws at startup.
- **Playwright** `s26-public-legal.spec.ts`: logged out, open `/privacy` directly, and check that the content renders with no redirect to login. Follow the footer link from login.

## 9. Done when
- [ ] The legal pages are public and linked from every auth page.
- [ ] The privacy text covers admin access, retention, deletion, BYO keys and processors in 3 languages.
- [ ] CORS is handled only at the gateway, with production origins from env.
- [ ] A legal review by a qualified person is recorded as an external step (BLOCKED-EXTERNAL until done).
- [ ] Tests are green.
- [ ] **Production go-live** (BLOCKED-EXTERNAL until hosting is chosen): production `Cors__AllowedOrigins` and `App__PublicBaseUrl` are set and checked on the real domain ([PREREQUISITES](PREREQUISITES.md) P5).

## 10. Risks and open items
- **Legal review is external.** The privacy and terms texts need review by a qualified person before launch.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #60, `2d2e67eb`, 2026-12-11).
- The legal text is a typed content module (`features/legal/legal-content.ts`, zh/en/fr), not the flat i18n dictionary. Each document carries its draft flag.
- A visible "draft pending legal review" flag is shown in each page header. The plan's text-style note asked for no banner. This is a deliberate deviation so a public page never reads as approved.
- CORS is handled only at the gateway (`Cors:AllowedOrigins`). Production with an empty list fails at startup, and wildcards are rejected. Service-level CORS is off unless `Cors:Enabled=true`.
- Legal review by a qualified person is **BLOCKED-EXTERNAL**. No text is approved.
- Production `Cors__AllowedOrigins`, `App__PublicBaseUrl` and hosting stay BLOCKED-EXTERNAL (P5).
- Open: the forgot and reset pages need legal footer links. Whether S06 added them is not verified.
