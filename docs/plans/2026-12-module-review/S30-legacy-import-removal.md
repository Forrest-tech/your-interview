# S30: Remove legacy import code and rewrite the backup

Priority **P3**. Depends on S16 (preferences import), S18 and S19 (TechStackCategory superseded).

## 1. Goal and decisions implemented
- M0 cleanup (d): remove the one-time localStorage import code once migration is confirmed. No data is lost.
- The Tracker CSV/JSON backup is locked behaviour, so it must keep working without the legacy keys.
- Clean-up steps that S19 and the legacy-table decision postponed.

## 2. Current state
- **Frontend shims** (backend is the source of truth; each imports once):
  - `PlaybookLocalService` (`core/api/playbook-local.service.ts:74,155,160`), injected by `playbook.component.ts:120`.
  - `TechStackLocalService` (`core/api/techstack-local.service.ts:240,263`), injected by `techstack.component.ts:131` and `category-manager.component.ts:42`.
  - `TrackerPreferencesService` (`core/api/tracker-preferences.service.ts:72,130`, which calls TrackerApi `:225,248`).
  - Plus the S16 preferences import.
- **Import endpoints:**
  - Interviews: `star-stories/import` (`InterviewsController.cs:778`), `legacy-debriefs/import` (`:804`), `legacy-pasted/import` (`:825`).
  - Knowledge: `custom-categories/import` (`:301`), `review-activity/import` (`:333`).
  - Jobs: `favorites/import` (`JobsController.cs:884`), `applications/{id}/questions/import` (`:929`).
  - S16 adds `preferences/import`.
- **Tracker backup:**
  - `exportBackup` (`features/tracker/tracker.component.ts:299-350`) still reads localStorage `pb.starStories`, `pb.debrief.*` and `pb-pasted-*`.
  - `importBackup` (`:353-385`) writes those keys back to localStorage only.
- **Legacy tables** (`legacy_debriefs`, `legacy_pasted_materials`) are kept. Check whether the UI still displays them; if a GET exists and is used, keep it.
- **Columns and tables left over from S19:** the `KnowledgeItem.Topic` column and the `tech_stack_categories` table.
  - **Decision 2026-12-12 (overrides the drop in section 3 for `Topic`):** `knowledge_items.Topic` is kept as the category-name copy. Reason: it still feeds the dedup fingerprint, name search and grouping, and removing it changes API contracts and dedup behaviour without live verification. Its write path is unchanged: create and update still accept `topic`, which resolves the category when no `categoryId` is given, and `Assign` keeps it in sync. It is therefore not strictly read-only. Ownership is decided by `categoryId`. A full removal is deferred to a separate ticket after live verification.

## 3. Model / DB
- **Knowledge migration `S30_DropTopicAndTechStackCategory`:** drop `tech_stack_categories`. The `knowledge_items.Topic` drop is withdrawn by the 2026-12-12 decision in section 2; the migration file must not drop `Topic`. This runs only after S19 has been live for one release.
- **Legacy debrief and pasted tables:** keep them, read-only.

## 4. API / backend
- Delete the 8 import endpoints and their handlers and request types.
- Delete the `custom-categories` CRUD endpoints, which S19 had delegated.
- **Backup API:**
  - New `GET /api/jobs/backup` returns a JSON bundle with applications, companies, favorites, questions, answer templates, communications and preferences.
  - New `GET /api/interviews/backup` returns star stories and legacy debriefs and pasted text.
  - Import goes through the existing bulk-import (`JobsController.cs:309`) plus new `POST /api/jobs/backup/restore`, which is idempotent and upserts by id.

## 5. UI
- **Confirm the migration first:** before deleting anything, read the shim "imported" flags in Forrest's browser and the backend row counts. Record both as evidence.
- Delete the 3 shim services and their call sites.
- **Rebuild the Tracker backup:**
  - Export calls the two backup endpoints and downloads one JSON file, or CSV for applications.
  - Import calls restore.
  - Old backup files are still accepted: their `pb.*` sections map to star stories, debriefs and pasted text through the Interviews restore. Add `POST /api/interviews/backup/restore`.
- **Leave alone:** localStorage keys that are only UI state (view, status filter, widths).

## 6. Integration
None.

## 7. Libraries and assets
None.

## 8. Tests
- **Jobs.Tests and Interviews.Tests:** backup export, then restore into a fresh user, gives the same data.
- **Jest:** the old-backup-format mapper.
- **Playwright:** `s30-backup-roundtrip.spec.ts` covers export, delete one item, import, and the item is back.
- **Regression:** the existing tracker specs stay green.

## 9. Done when
- [ ] Migration is confirmed with evidence, then the shims and the 8 import endpoints are removed.
- [ ] The TechStackCategory table is dropped after the S19 release window.
- [x] `knowledge_items.Topic` is retained by decision (2026-12-12). Closed by decision, not by dropping the column. A full removal needs its own ticket.
- [ ] The Tracker backup is rebuilt on the backend APIs, and old backup files still import.
- [ ] Tests are green.

## 10. Risks and open items
- **Other browsers:** if Forrest has data in another browser that hasn't been imported yet, it's lost once the shims are gone. The evidence step must check every browser and device he uses.

## 11. P9 gate (2026-12-12)
- P9 ("imported" in every browser and device under Local data status) is marked **confirmed by Forrest** in chat on 2026-12-12. The agent did not perform the device-by-device check.
- Part B code is merged (PR #108). The remaining gate for dropping `tech_stack_categories` on the real DB is the S19 release window plus Forrest's approval of the real-DB migration. It is not executed by the agent.

## 12. Real-DB S19 structure and S30 drop (2026-12-12)
- **Finding:** the real database did not have the S19 category structure. `knowledge.knowledge_categories` was missing, and `knowledge.tech_stack_categories` still held 1 row that the running version was reading.
- **Action (owner-approved, 2026-12-12):** a real-DB backup was taken first (`scripts/backup-real-db.sh`, `yourinterview-20261212-003314.dump`, 584K, verified to contain `tech_stack_categories`). Then only the `knowledge` service was rebuilt from develop and recreated. On startup it applied the three pending migrations: `20261209124609_S19KnowledgeCategories`, `20261211023929_S20_KnowledgeSuggestions`, `20261212000000_S30_DropTechStackCategory`.
- **Result (read-only check):** `knowledge_items` 23 rows, all with a category. `knowledge_categories` 8 rows, populated from the legacy table by the S19 migration before S30 dropped it. `identity.users` 14, `interviews.entries` 17, `aigateway.ai_settings` 2, all unchanged. The Knowledge container reports healthy.
- **Note:** the `postgres` container was recreated during the rollout. Its data volume was kept and row counts were checked afterwards.
- `knowledge_items.Topic` remains by the 2026-12-12 decision in section 2.

