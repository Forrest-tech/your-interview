# S19 merge report: Tech Stack category entity

- Spec: `docs/plans/2026-12-module-review/S19-techstack-category-entity.md` (§3 migration, §4 API, §5 UI, §8 tests, §9 done-when)
- Backend: merged to `develop-new-features` (PR #34; verification notes in `S19-backend-verification.md`)
- UI and tests: branch `feature/s19-ui-finish`, PR to `develop-new-features`
- Date: 2026-12-11
- Verified on: local Mac, Knowledge test DB (`yourinterview-postgres-test`, host port 5434). Real DB on 5432 was **not** touched.

Legend: **PASS** = backed by a command run in this session. **NOT DONE** = not run, with the reason.

## 1. Summary

| Spec item | Result | Evidence |
|---|---|---|
| §3 Entity `KnowledgeCategory`, unique (UserId, NormalizedName) where not deleted | PASS (code + migration test) | `S19Migration_Backfills_Casing_Ties_Empty_And_TechStackOnly`, §2 below |
| §3 Migration backfill: majority casing, tie → earliest, union TechStackCategory, Uncategorized per user | PASS (real Postgres, test DB) | same test |
| §3 Merge report on Forrest's real DB, per-user groups and counts | **NOT DONE** | §4 below |
| §4 API: GET/POST/PUT/DELETE categories, merge, 409 `category.exists`, Uncategorized protected | PASS (handler level) | §2 |
| §4 Card create/update accept `categoryId` | **GAP, not changed** | §5 below |
| §5 Category manager on categories (list, add, rename incl. case-only, merge, delete) | PASS (Jest on helpers; Playwright listed, not run) | §3 |
| §5 Card editor combobox lists categories, typed new name creates it | PASS via `topic` fallback (not via `categoryId`) | §5 below |
| §5 Client-side union and two-path rename removed from the Tech Stack page | PASS (code) | `techstack.component.ts` `openCategoryManager` |
| §5 i18n `ts.category.*` in zh, en, fr | PASS (keys added to all three) | `i18n.service.ts` |
| §6 Practice tree: `getTopics`, `getItemsByTopic` unchanged | PASS (no change to those calls; contract kept) | diff review |
| §8 Knowledge.Tests | PASS: 196 of 196 | §2 |
| §8 Jest category manager validation | PASS: 12 new cases, all green | §3 |
| §8 Playwright `s19-categories.spec.ts` | Written; **not run** (no local 4200 / 5432) | §3 |

## 2. Backend: Knowledge.Tests on test DB (5434)

Command (serialized with `yi-testdb.lock`):

```
scripts/dotnet-in-docker.sh test src/Services.Knowledge.Tests
```

Result, full project:

```
Passed!  - Failed:     0, Passed:   196, Skipped:     0, Total:   196, Duration: 2 s - YourInterview.Services.Knowledge.Tests.dll (net8.0)
```

Log: `/private/tmp/claude-501/s19-knowledge-tests.log`

Filtered run (`FullyQualifiedName~KnowledgeCategory|FullyQualifiedName~S19`): 9 distinct tests, all passed.
- `KnowledgeCategoryHandlerTests` (8): `Create_DuplicateIgnoringCase_Conflicts`, `List_IncludesEmptyCategories_WithCounts`, `Rename_CaseOnly_Allowed_UpdatesCards`, `Rename_ToExistingName_Conflicts`, `Merge_MovesCards_SoftDeletesSource`, `Delete_FallsBackToUncategorized_ProtectsUncategorized`, `LegacyTopic_ResolvesToExistingCategory`, `Import_SameNewTopic_CreatesOneCategory`
- `KnowledgeCategoryMigrationTests` (1): `S19Migration_Backfills_Casing_Ties_Empty_And_TechStackOnly`

Log: `/private/tmp/claude-501/s19-knowledge-filter.log`

No backend code was changed in this PR. The count went from 177 (PR #34 verification) to 196 on the current base.

## 3. Web checks (worktree `feature/s19-ui-finish`)

| Check | Result |
|---|---|
| `npx tsc --noEmit` | exit 0 |
| `npx jest` | 88 suites, 1387 tests, all pass (baseline before this change: 87 suites, 1375 tests) |
| `node tools/check-templates.mjs` | 34 templates pass (HtmlParser) |
| `npx ng build` | exit 0. Existing warnings only (CommonJS deps `howler`, `pdfjs-dist`; NG8102 in `mailbox-setting` and other unrelated templates). |
| `npx playwright test --list e2e/s19-categories.spec.ts` | 2 tests listed: "新建、改大小写、合并两个分类,计数正确" and "改名撞上已有分类 → 提示用合并,不静默合并" |

Playwright was **not run**. Ports 4200 and 5432 are off limits in this session, so the E2E spec is unverified against a live stack.

New unit tests: `web/src/app/features/techstack/category-manager/category-manager.helpers.spec.ts` covers the draft validation (empty, too long, duplicate ignoring case, case-only rename allowed, unchanged), merge target filtering, the Uncategorized delete guard, and 409 classification.

## 4. Merge report on Forrest's DB: NOT DONE

The spec asks for a per-user list of groups and counts from the real database. This was not produced:
- The migration has not been run on the real DB (port 5432 is off limits in this session).
- No per-user group or count data was read from it.
- The numbers above are test-DB results only. They are not production counts.

Next step, to be done by Forrest or with his approval: run the group-count query against the real DB before and after the migration, and record the result in this file.

## 5. Open points and choices

- **Card endpoints do not accept `categoryId`.** `CreateKnowledgeCommand` and `UpdateKnowledgeBody` have only `Topic`. The backend resolves `Topic` to a category (`KnowledgeCategoryOps.ResolveAsync`) and creates it if missing. The card editor therefore sends the chosen or typed category name as `topic`. This matches the spec's fallback path. Adding `categoryId` to the card endpoints is a backend change and was out of scope for this task. Spec §4 is only partly met until it is added.
- **"/categories" in the spec.** Read as the API route `/api/knowledge/categories`. The manager stays a dialog opened from the Tech Stack page, not a separate route.
- **Rename and merge events.** The manager reports each success through `TechStackLocalService.notifyCategoryRenamed` and `notifyCategoryDeleted`, so the Tech Stack page remaps its local state without a full reload. A merge is sent as a rename from the source name to the target name.
- **Uncategorized** cannot be deleted. The UI disables the delete action and the backend returns 409 `category.protected`.
- **Merge** is a UI action in each row (target picked from a list, then confirmed). It calls `POST /api/knowledge/categories/merge`.
- **Retired code.** The Tech Stack page no longer builds category counts from its own topic and custom-category sources. The old `CategoryInfo` input and the PUT-then-DELETE rename path in the manager are gone.
- **Part B (dropping the Topic column) is not done.** It is gated under S30, as the spec requires.
- **Practice tree.** Still calls `getTopics` and `getItemsByTopic`, unchanged.
