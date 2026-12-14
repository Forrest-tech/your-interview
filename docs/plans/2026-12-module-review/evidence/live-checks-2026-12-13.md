# Live checks: S02, S08, S09, S15, S21 (2026-12-13)

Isolated stack (project `yi-slices`, own Postgres and RabbitMQ, gateway on 5280, web on 4310, generated test values, `Email:Provider=Log`), code at `develop-new-features` `a3d288a6`. The real stack and database were not touched. Playwright: `s02-normal-user-crud`, `s02-normal-user-ui`, `s08-delete-restore`, `s09-admin-content`, `s15-reminder-email-toggle`, `s21-radar-sources` 6/6 passed (s21 stubs its chart data). Further checks were driven through the API.

## S08: pass
A user with data in every service (AI settings saved against a local stub) deleted the account; the schedule date was moved to the past in the test database. All 7 services confirmed, the user row was hard-deleted, no seeded file remained, and the email could be registered again (202). Remaining rows: audit log (GUIDs kept, email replaced, per spec), the deletion emails in `identity.email_outbox`, `user_purge_status`, processed event ids.
Not run: admin-initiated deletion; a failing service blocking the purge.

## S09: pass
With a content grant the admin read applications, interviews, knowledge, materials, recordings (audio playback 200), mock sessions and the dashboard. Writes and AI settings were refused (403). After revoke and after expiry: 401. Audit: issued 1, viewed 8, revoked 1. Changing or deleting the system `User` role: 400.

## S15: pass after a fix
The Profile toggle passed; with reminders off no email was queued; the email shows the user's profile time zone (per spec).
**Defect found and fixed:** scheduling an interview less than a day ahead sent the "in 1 day" and "in 1 hour" emails together, and a past round would also send. Now the day-before email needs at least 12 hours' notice and nothing is sent once the interview has started. Interviews tests 651/651; rechecked live (50 minutes ahead: one "in 1 hour" email; 3 hours past: none).

## S21: live for mock and practice
`/api/analytics/radar` returned real mock and practice values, kept apart. The interview source still needs real Azure Speech and LLM keys.

## S02: browser tests pass; one decision open
`PUT /api/assessment/materials` returns **403 for the default `User` role**, as do material categories and related `MockManage` endpoints. The policy sweep keeps these on the grounds that the material library is shared, but materials are stored and queried per user. Owner to decide whether `User` should be able to save their own materials. Ticket 68 is not marked VERIFIED.

## Other observations (not changed)
- Saving AI settings with an unreachable or missing endpoint returns HTTP 500 rather than a 4xx.
- After account deletion, the outbox keeps the address in the sent deletion emails, and older audit rows keep IP address and user agent.
