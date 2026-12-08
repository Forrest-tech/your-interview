# S02: Own-data permissions and settings writes

Priority **P0**. Depends on S00. Unblocks S03.

## 1. Goal and decisions implemented
- M1: users fully control their own data in every module; roles gate only admin features.
- Finishes ticket 68. The Jobs part is already done under ruling B.
- Public users can save their own AI, Speech, search and storage settings.

## 2. Current state
- **User role permissions** (`src/SharedContracts/Security/Permissions.cs:81-88`): JobsRead/Write, InterviewsRead/Write/Analyze, KnowledgeRead/Write, MockRead, MockAnswer, AnalyticsRead. It has no `*Delete`, no `MockManage` and no `AnalyticsWrite`.
- **Endpoints still blocked for normal users:**
  - `src/Services.Interviews/Api/InterviewsController.cs:113`: `DELETE {id}` → `InterviewsDelete`.
  - `src/Services.Knowledge/Api/KnowledgeController.cs:198`: `DELETE {id}` → `KnowledgeDelete`.
  - `src/Services.AiGateway/Api/AiController.cs:50` and `:60`: PUT/DELETE settings → `MockManage`. Also check the prep-source save.
  - `src/Services.Assessment/Api/AssessmentController.cs:659`: `PUT speech/settings` → `MockManage`. Assessment deletes at `:75`, `:520` and `:597` → `MockManage`.
  - Storage settings and migrate (Profile page): check their policy and apply the same fix.
- **Precedent:** Jobs moved every DELETE to `JobsWrite`, locked by `src/Services.Jobs.Tests/DeleteAuthorizationApiTests.cs:251-290`.

## 3. Model / DB
- Add a new permission constant `SettingsWrite = "settings.write"` to `Permissions.cs`, with a display name and group.
- Grant it to the User, PowerUser and Admin roles in `Roles.DefaultPermissions`.
- The seeder (`src/Services.Identity/Infrastructure/Persistence/IdentityDbSeeder.cs:42-48`) upserts system-role permissions on startup, so no migration is needed.

## 4. API / backend
- **Interviews:** `DELETE {id}` → `InterviewsWrite`. Ownership stays enforced by the handler (UserId filter).
- **Knowledge:** `DELETE {id}` → `KnowledgeWrite`. Also check topic delete and category delete.
- **Assessment:** own-data DELETEs (`:75`, `:520`, `:597`) → `MockAnswer`. Speech, storage and TTS settings writes → `SettingsWrite`.
- **AiGateway:** settings PUT/DELETE and prep-sources save → `SettingsWrite`. GET settings currently requires `MockRead`; change it to any authenticated user.
- **Sweep:** grep `Policy =` across `src/Services.*/Api` and record every endpoint whose policy the User role lacks. Each one is either converted or confirmed admin-only. The resulting table goes into this file's evidence.
- Leave the `*Delete` and `MockManage` constants in place for admin and custom roles.

## 5. UI
- No visual change.
- Check that playbook entry delete, tech-stack card delete and the AI/Speech settings Save all succeed for a fresh User-role account. Before this slice they fail with 403.

## 6. Integration
- JWT `perm` claims come from role permissions at login. Existing sessions get the new permission at the next token refresh, within 30 minutes.

## 7. Libraries and assets
None.

## 8. Tests
- Per service, follow the `DeleteAuthorizationApiTests` pattern (`WebApplicationFactory`, real Postgres, self-minted JWT with User-role permissions):
  - `Services.Interviews.Tests/DeleteAuthorizationApiTests.cs`: entry delete returns 204 for its owner and 404 for another user.
  - `Services.Knowledge.Tests/DeleteAuthorizationApiTests.cs`: same.
  - `Services.Assessment.Tests/SettingsAuthorizationApiTests.cs`: speech settings PUT returns 200, and the own-data deletes return 204.
  - `Services.AiGateway.Tests/SettingsAuthorizationApiTests.cs`: AI and prep settings PUT/DELETE return 200 with the User role.
- **Identity:** a test that the User role's default permissions include `settings.write`.
- **E2E:** new `web/e2e/s02-normal-user-crud.spec.ts`. Register or seed a normal user, delete a playbook entry and a tech card, and save AI settings (the provider test call is mocked with `page.route`).

## 9. Done when
- [ ] The `settings.write` permission is added and granted to User, PowerUser and Admin.
- [ ] Interviews and Knowledge DELETE use `*Write`. Assessment own-data deletes use `MockAnswer`.
- [ ] Every AI, Speech, prep and storage settings write uses `settings.write`.
- [ ] A sweep table of every endpoint policy versus the User role is recorded. There are no unexplained gaps.
- [ ] Authorization tests are green in 4 services. E2E for a normal user is green.
- [ ] Ticket 68 is marked VERIFIED in FIX-STATUS.

## 10. Risks and open items
- Viewer and custom roles may rely on `*Delete` semantics. The constants stay available, so no data change is needed.
