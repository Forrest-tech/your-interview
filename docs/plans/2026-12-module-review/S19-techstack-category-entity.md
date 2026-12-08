# S19: Tech Stack, one category entity

Priority **P2**. Depends on S18 (the heatmap and review-activity code is gone). Unblocks S20.

## 1. Goal and decisions implemented
- Tech Stack categories become a single category entity. Cards point to one category.
- Names are unique regardless of case. Existing variants that differ only by case are merged, keeping the most-used casing.
- Rename and delete each happen in one place.

## 2. Current state
- **Topic string.** `KnowledgeItem.Topic` (`src/Services.Knowledge/Domain/KnowledgeAggregate.cs:72`) is required with a maximum of 100 characters. `SetTopic(null)` sets it to "Uncategorized" (`:159-161`).
- **Empty-category table.** `TechStackCategory` (`Domain/TechStackLocalData.cs:16-30`) holds only categories that have no cards. Its unique index is `("UserId", lower("Name"))`, from migration `20261024153355_CaseInsensitiveCategoryNameUniqueIndex.cs`.
- **Case-sensitive topic list.** `GET topics` groups by `x.Topic` with a case-sensitive comparison (`Application/KnowledgeQueryHandlers.cs:117-138`), so "React" and "react" come back as two categories.
- **Rename** (`KnowledgeCommandHandlers.cs:158-181`):
  - Matches case-insensitively.
  - A rename that only changes case does nothing.
  - It never touches `TechStackCategory`.
- **Delete topic** (`:183-199`): cards fall back to "Uncategorized".
- **Frontend.**
  - The category manager (`web/src/app/features/techstack/category-manager/category-manager.component.ts`) merges the two category sources on the client (`techstack.component.ts:250-282`).
  - Renaming an empty category calls PUT then DELETE (`techstack-local.service.ts:185-210`).
- **Practice reads these topics.** The tree calls `getTopics()` and then `getItemsByTopic(topic,100)` (`practice-material-tree.ts:793-861`), so the topic contract must stay intact.
- **Analytics mastery topics** are also case-sensitive (`AnalyticsHandlers.cs:109-114`). Fixed in S22.

## 3. Model / DB
- **New entity `KnowledgeCategory`.**
  - Fields: Id, UserId, Name (max 100), NormalizedName (`lower(trim(Name))`), SortOrder, CreatedAt, UpdatedAt, IsDeleted.
  - Unique index on (UserId, NormalizedName) where not deleted.
- **`KnowledgeItem.CategoryId`** (FK, required after the migration). `Topic` is kept for one release as a denormalised copy of the category name, updated with it, then dropped in a follow-up.
- **Migration `S19_KnowledgeCategories`** (SQL inside the migration):
  1. For each user, group the distinct Topic values from cards by `lower(trim(Topic))`. Pick the casing used by the most cards, breaking ties by earliest `CreatedAt`.
  2. Union in `TechStackCategory` rows that have no matching group.
  3. Insert one `KnowledgeCategory` per group.
  4. Set `KnowledgeItem.CategoryId` by normalised match, and rewrite `Topic` to the chosen casing.
  5. Make sure an "Uncategorized" category exists per user.
  6. Leave `TechStackCategory` in place as an unused table and drop it in S30.
- **Evidence:** a merge report listing each user's groups and their counts.

## 4. API / backend
- **`/api/knowledge/categories`:**
  - `GET` returns `[{id, name, count, sortOrder}]`.
  - `POST {name}` returns 409 if the normalised name already exists.
  - `PUT {id} {name}`. A case-only rename is allowed. Renaming to a name that already exists returns 409 with code `category.exists`, plus a hint to use merge.
  - `DELETE {id}`. Cards move to Uncategorized. Uncategorized itself can't be deleted.
  - `POST merge {sourceId, targetId}` moves the cards and deletes the source.
- **Card endpoints.** Create and update accept `categoryId`. `topic` is still accepted as a fallback that resolves to the normalised category, creating it if needed, so older clients and Practice keep working.
- **Kept for compatibility.** `GET topics` now reads from categories, so its contract doesn't change. `topics/rename` and `topics/{name}` DELETE delegate to the category handlers. `custom-categories*` endpoints delegate too until S30 removes them.
- **Imports.** `import-candidates` (`KnowledgeDedupHandlers.cs:215-305`) resolves the topic to a category.
- **Events.** `KnowledgeLevelChanged` and `KnowledgeItemDeleted` gain an optional `CategoryName` alongside `Topic`, normalised.

## 5. UI
- **Category manager.** Rewrite it on `/categories` with list, add, rename (case-only allowed), delete and a merge action. Remove the client-side union logic and the two-path rename.
- **Card editor.** The category combobox shows the categories. Typing a new name creates it.
- **Filters.** The filter chips use categories.
- **i18n.** `ts.category.*` (merge, exists).

## 6. Integration
- The Practice tree still calls `getTopics` and `getItemsByTopic`. Check that nothing changes for it.

## 7. Libraries and assets
None.

## 8. Tests
- **Knowledge.Tests**
  - Migration on seeded variants ("Redis", "redis", "REDIS"): one category with the majority casing, and all cards re-pointed. Runs on real Postgres.
  - CRUD, 409 on a duplicate, case-only rename, merge, delete falling back to Uncategorized.
  - A legacy `topic` field on create resolves to the category.
- **Jest:** category manager validation.
- **Playwright** `s19-categories.spec.ts`: create, rename the casing, merge two categories, and check the counts.

## 9. Done when
- [ ] The category entity and the migration are in place, and the merge report is recorded on Forrest's DB.
- [ ] One set of category APIs exists. Topic endpoints are compatible and delegate to it.
- [ ] The category manager and the card editor use categories.
- [ ] Practice tree behaviour is unchanged.
- [ ] Tests are green.

## 10. Risks and open items
- **Dropping the Topic column** happens in a follow-up migration after one release, tracked in S30.
