# S19 backend verification (independent)

- Branch under test: `fix/s19-category-entity` @ `abbb624` (PR #34, base `develop-new-features`)
- Verified: 2026-12-09, in a detached worktree at `abbb624`
- Test DB: `yourinterview-postgres-test` (host port 5434, `yi-test` project). Real DB on 5432 was **not** touched.
- Spec: `docs/plans/2026-12-module-review/S19-techstack-category-entity.md` §3, §4, §8, §9

Legend: **PASS** = verified by a passing test or by reading the code/command output. **FAIL** = contradicted. **NOT VERIFIED** = not run, missing, or not checked.

## Summary

| Area | Result |
|---|---|
| Knowledge.Tests (full) | PASS: 177 passed, 0 failed, 0 skipped |
| Migration chain, S19 is last | PASS |
| No pending model changes | PASS |
| TechStackCategory not dropped | PASS (in migration Up) |
| custom-categories DTO and route shape | PASS (shape); content semantics changed, see §5 |
| §8 backend tests | PASS (handler level), HTTP-level 409 mapping NOT VERIFIED |
| §8 Jest category manager | NOT VERIFIED (no spec exists) |
| §8 Playwright `s19-categories.spec.ts` | NOT VERIFIED (no spec exists) |
| §9 merge report on real DB | NOT VERIFIED (migration only on test DB; no report in repo) |
| §9 category manager and card editor use categories | FAIL for this PR (no web files changed on the branch) |
| §9 Practice tree unchanged | NOT VERIFIED (not run) |
| §9 Tests green | PARTIAL: Knowledge backend green; other projects and `ng build` not run |

## 1. Knowledge.Tests run (test DB 5434)

Command: `scripts/dotnet-in-docker.sh test src/Services.Knowledge.Tests` (run from the worktree)

```
Passed!  - Failed:     0, Passed:   177, Skipped:     0, Total:   177, Duration: 3 s - YourInterview.Services.Knowledge.Tests.dll (net8.0)
scripts/dotnet-in-docker.sh test src/Services.Knowledge.Tests  0.03s user 0.03s system 0% cpu 12.149 total
```

Result: **PASS**. Log: `scratchpad/s19-test.log`.

Category-filtered run (`--filter "FullyQualifiedName~KnowledgeCategory"`): `Total tests: 9`, `Test Run Successful`. The 9 are the migration test and the 8 handler tests in `KnowledgeCategoryHandlerTests` (`Create_DuplicateIgnoringCase_Conflicts`, `List_IncludesEmptyCategories_WithCounts`, `Rename_CaseOnly_Allowed_UpdatesCards`, `Rename_ToExistingName_Conflicts`, `Merge_MovesCards_SoftDeletesSource`, `Delete_FallsBackToUncategorized_ProtectsUncategorized`, `LegacyTopic_ResolvesToExistingCategory`, `Import_SameNewTopic_CreatesOneCategory`). Log: `scratchpad/s19-filter.log`.

`TestDbGate` throws when `REQUIRE_TEST_DB=1` and the DB is unreachable. The script sets that flag, so a passing DB test was not silently skipped.

## 2. Migration chain

Command: `scripts/dotnet-in-docker.sh ef migrations list --project src/Services.Knowledge/YourInterview.Services.Knowledge.csproj --connection "Host=host.docker.internal;Port=5434;...;Search Path=knowledge"`

Tail of the output:
```
20261022064457_AddTechStackLocalData
20261024153355_CaseInsensitiveCategoryNameUniqueIndex
20261209124609_S19KnowledgeCategories
```

Result: **PASS**. `S19KnowledgeCategories` is the last migration. The `migrations list` output does not mark applied versus pending, so this confirms chain order only.

## 3. No pending model changes

Command: `scripts/dotnet-in-docker.sh ef migrations add ZzVerifyNoPendingS19 --project ... --output-dir Infrastructure/Persistence/Migrations`

The generated migration had empty `Up()` and `Down()` bodies (`migrationBuilder.` call count: 0). Result: **PASS**, the snapshot matches the model.

Cleanup: the two generated files (`20261209125305_ZzVerifyNoPendingS19.cs` and `.Designer.cs`) were deleted. `git status --short` returned clean in the worktree.

Note: `migrations add` does not accept `--connection`. The first attempt failed on that flag and was re-run without it.

## 4. Spec §3 (model / migration)

| Item | Result | Evidence |
|---|---|---|
| Unique index (UserId, NormalizedName) where not deleted | PASS (by code read) | Migration Up: `unique: true, filter: NOT "IsDeleted"` on `knowledge_categories` |
| FK `KnowledgeItem.CategoryId`, required after migration | PASS (by code read) | Migration Up adds the FK; the backfill raises if any `CategoryId` is the zero GUID |
| Backfill: group by lower(trim(Topic)), majority casing, tie → earliest | PASS | `S19Migration_Backfills_Casing_Ties_Empty_And_TechStackOnly` passed on real Postgres; seeds Redis×2/redis/REDIS and Go/go tie, expects `go` |
| Union TechStackCategory rows with no match | PASS | Same test; seeds `Kafka` in TechStackCategory only, expects category `Kafka` |
| Ensure Uncategorized per user | PASS | Same test expects `Uncategorized` in the category list |
| Blank topic → Uncategorized | PASS | Same test (seeds `"   "`) |
| Leave TechStackCategory in place | PASS | See §5 |
| Merge report (per-user groups and counts) | NOT VERIFIED | No merge report in the repo, and the migration has not run on the real DB |

## 5. Spec §9 items 1 and "TechStackCategory not dropped"

- `Up()` has no `DropTable` for `tech_stack_categories`. The only `DropTable` in the S19 migration is in `Down()`, for `knowledge_categories`, which reverses its own Up. Result: **PASS**.
- The model snapshot still references `TechStackCategory` (one occurrence). Result: PASS on the migration, with that caveat.

## 6. Spec §4: custom-categories endpoints

Compared with `origin/develop-new-features`:

- `GET custom-categories` still returns `CustomCategoryDto(Name, CreatedAt)` (same record, same handler signature, route unchanged). **PASS** for DTO shape.
- **Behaviour change, not covered by a test:** `ListCustomCategoriesQueryHandler` now reads `db.Categories` (`knowledge_categories`) instead of `db.CustomCategories` (`TechStackCategory`). The old table held only empty categories. The new query returns every category for the user, including ones that hold cards. No test asserts the old or new content. Result: **NOT VERIFIED** for list content. Flagged for the reviewer.
- `topics`, `topics/rename`, `topics/{name}` routes exist. I did not read their handler bodies in full, so delegation to the category handlers is **NOT VERIFIED**.

## 7. Spec §8 test coverage

| Spec item | Result | Covered by |
|---|---|---|
| Migration on seeded variants (Redis/redis/REDIS), majority casing, all cards re-pointed, real Postgres | PASS | `S19Migration_Backfills_Casing_Ties_Empty_And_TechStackOnly` |
| CRUD | PASS (handler level) | `List_IncludesEmptyCategories_WithCounts`, `Create_*`, `Rename_*`, `Delete_*` |
| 409 on duplicate | PASS (handler level) | `Create_DuplicateIgnoringCase_Conflicts`, `Rename_ToExistingName_Conflicts` assert `category.exists` |
| 409 HTTP status mapping through the controller | NOT VERIFIED | No API-level test for `/api/knowledge/categories` |
| Case-only rename | PASS | `Rename_CaseOnly_Allowed_UpdatesCards` |
| Merge | PASS (handler level) | `Merge_MovesCards_SoftDeletesSource` |
| Delete falls back to Uncategorized; Uncategorized protected | PASS (handler level) | `Delete_FallsBackToUncategorized_ProtectsUncategorized` |
| Legacy `topic` on create resolves to category | PASS | `LegacyTopic_ResolvesToExistingCategory` (resolve-to-existing only); `Import_SameNewTopic_CreatesOneCategory` covers create-if-missing |
| Jest: category manager validation | NOT VERIFIED | No spec file exists; no `web/` files changed on this branch |
| Playwright `s19-categories.spec.ts` | NOT VERIFIED | File does not exist in the repo |

## 8. Spec §9 done-when checklist

- [ ] Category entity and migration in place; merge report recorded on the real DB. **Partial.** Entity and migration exist and the chain is verified. The real-DB merge report is **NOT VERIFIED** (migration was not run on 5432, as instructed, and no report exists).
- [ ] One set of category APIs; topic endpoints compatible and delegating. Routes exist (PASS). Delegation **NOT VERIFIED**.
- [ ] Category manager and card editor use categories. **FAIL for this PR.** The branch changes no files under `web/`. The client-side union in `techstack.component.ts` and the PUT-then-DELETE rename are still in place (per the spec's "Current state" description; not re-checked in this run). The PR is described as the backend core, so this item is outstanding.
- [ ] Practice tree behaviour unchanged. **NOT VERIFIED.** No frontend run, and no backend check of `GetTopics` output.
- [ ] Tests green. Knowledge backend: **PASS** (177/177). Other .NET projects, `ng build`, `tsc --noEmit`, and Jest were **NOT VERIFIED**.

## 9. Not done (by instruction or scope)

- Migration not run on the real DB (port 5432): by instruction.
- Product code not modified. The only file generated and then removed was the throwaway migration (§3).

## 10. Reproduce

```bash
scripts/dotnet-in-docker.sh test src/Services.Knowledge.Tests
scripts/dotnet-in-docker.sh test src/Services.Knowledge.Tests --filter "FullyQualifiedName~KnowledgeCategory"
scripts/dotnet-in-docker.sh ef migrations list --project src/Services.Knowledge/YourInterview.Services.Knowledge.csproj --connection "Host=host.docker.internal;Port=5434;Database=yourinterview;Username=postgres;Password=postgres;Search Path=knowledge"
```
