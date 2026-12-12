# S09: Admin. Read-only system roles and audited content view

Priority **P1**. Depends on S01 and S08. Unblocks S26 (privacy disclosure).

## 1. Goal and decisions implemented
- **System roles are read-only.** Their permissions are defined in code. Admins customise access by creating custom roles, which persist.
- **Admins may view user content, read-only, in every module.** Recordings can be played. The admin must give a reason, every view is audited, and API keys are never shown.

## 2. Current state
- **The seeder resets system roles on startup.** It upserts each system role and removes any permission not in its code defaults (`src/Services.Identity/Infrastructure/Persistence/IdentityDbSeeder.cs:42-48`). Admin edits to system roles are therefore silently lost on the next restart.
- **Role APIs** (`AuthController.cs:204-222`) allow editing any role. The UI is `web/src/app/features/admin/` (`admin.component.ts`, 544 LOC, plus dialogs).
- **The `AdminContentModerate` permission exists** (`Permissions.cs`, `admin.content.moderate`) but nothing uses it.
- **Every service reads the user from the JWT `sub` claim** through `BuildingBlocks/Security/CurrentUser.cs`. The query filters use `CurrentUserId`.
- **Admin audit helper:** `AdminAudit.Write` (`AdminHandlers.cs:110-116`).

## 3. Model / DB
- **Identity migration `S09_ContentAccessGrants`** adds table `admin_content_grants`:
  - `Id`, `AdminUserId`, `TargetUserId`, `Reason` (required, 10–500 characters), `IssuedAt`, `ExpiresAt`, `RevokedAt`.
- **Audit entries** use the existing `audit_logs` table with these actions:
  - `admin.content.grant_issued`
  - `admin.content.viewed`, carrying the service, path and grant id

## 4. API / backend
- **System roles:** role update and delete handlers reject system roles with 400 `admin.systemRoleReadOnly`. Renaming them is also rejected. Custom-role CRUD is unchanged.
- **`POST /api/admin/users/{id}/content-access {reason}`**
  - Requires `admin.content.moderate`, which is granted to Admin by default.
  - Creates a grant (30 minutes) and writes the audit entry.
  - Returns a **grant token**: a JWT signed with the same key, `sub` = target user, `act` = admin id, `view_grant` = grant id, `perm` = the read permissions of the User role only, and `exp` = 30 minutes.
- **`DELETE /api/admin/content-access/{grantId}`** revokes a grant.
- **BuildingBlocks `ContentGrantMiddleware`**, registered in `ServiceDefaults`, applies when a request carries the `view_grant` claim:
  - Only GET and HEAD are allowed. Anything else returns 403 `admin.grantReadOnly`.
  - Each request is logged as a structured event and published as `AdminContentViewed(grantId, adminId, targetUserId, service, path)`.
  - Identity consumes that event and writes the `admin.content.viewed` audit row, with a rate cap of one row per path per minute.
- **Revocation check:** services check the grant against a revocation list. Identity publishes `AdminContentGrantRevoked`, and each service keeps an in-memory set for 30 minutes.
- **AiGateway rejects every grant token** with 403, so keys are never reachable.
- **Admin stats** add a "content grants (24h)" count.

## 5. UI
- **Roles tab:** system roles show a lock icon, with the permission checkboxes disabled and the hint "System roles are defined in code; create a custom role to customise".
- **Users tab:** a new "View content" action opens a reason dialog and then the route `/admin/users/:id/content`.
- **New `AdminContentViewerComponent`:**
  - Holds the grant token in memory only, never in localStorage.
  - A dedicated `HttpClient` interceptor scope attaches the grant token to requests made from this view.
  - Tabs:
    - Tracker: list plus detail
    - Playbook: entries, rounds and transcripts, with audio playable through the existing audio endpoints
    - Tech Stack
    - Practice: tree, takes and audio
    - Mock: sessions
    - Analytics
  - The view reuses the existing read-only presentational parts where possible. Otherwise it shows simple read-only lists.
  - A banner reads "Viewing {user} as admin, read-only. Reason: … Expires in mm:ss". An "End session" button revokes the grant.
- **i18n:** `admin.content.*` and `admin.roles.systemReadOnly`.

## 6. Integration
- Gateway (S01): grant tokens are ordinary bearer JWTs, so no gateway change is needed.
- S26 privacy text must disclose admin content access and its auditing.

## 7. Libraries and assets
None.

## 8. Tests
- **Identity.Tests**
  - Updating a system role returns 400. Updating a custom role works.
  - Issuing a grant writes an audit entry, and the token claims are correct.
  - A reason shorter than 10 characters returns 400.
- **BuildingBlocks.Tests (middleware)**
  - A grant GET passes.
  - A grant POST returns 403.
  - A revoked grant returns 401.
  - The view event is published.
- **AiGateway.Tests:** a grant token on `GET /api/ai/settings` returns 403.
- **Jobs or Interviews integration test:** a grant token reads the target user's data and cannot write.
- **Playwright `s09-admin-content.spec.ts`:** log in as admin, open View content, give a reason, see the target user's tracker item, and confirm the audit entry appears in the Audit tab.

## 9. Done when
- [ ] System roles are read-only in the backend and the UI. Custom roles stay editable.
- [ ] Grant issue, revoke and expiry work. Every grant and every view is audited.
- [ ] Grant tokens are read-only in every service and refused by AiGateway.
- [ ] The admin content viewer covers all modules, including recording playback.
- [ ] Tests and E2E are green.

## 10. Risks and open items
- **View-only perms:** the grant token copies the User role's read permissions. If a module later adds a read permission that the User role doesn't have, the viewer misses it. Mitigation: build the grant perms from `Roles.DefaultPermissions[User]` filtered to `*.read`.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #58, `f9b4314f`, 2026-12-11).
- Revocation and view audit use a synchronous verify call to Identity on each request, failing closed. The 30-minute in-memory set fed by events was not built. No consumer existed for it, and correctness comes first.
- The grant's permissions are the User role's `*.read` permissions only. The `content.grant.verify` permission is Service-only. No new read-only role was created.
- Correction (2026-12-11, S09 dev follow-up): the viewer now covers all six areas (Tracker, Playbook, Tech Stack, Practice, Mock, Analytics), and recording playback is wired through `ContentAudioCache` (`web/src/app/features/admin/content-audio-cache.helpers.ts`), unit-tested with a fake recording source. The Jobs, Interviews, Knowledge, Assessment, Analytics and AiGateway grant read-surface tests exist. Two E2E specs exist: `s09-admin-content.spec.ts` (live backend) and `s09-admin-content-viewer.mock.spec.ts` (route-mocked; set `E2E_SKIP_BACKEND_HEALTH=1`). Still open: live verification of recording playback on real data, which the owner runs.
