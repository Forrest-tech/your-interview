# S28: One frontend API client per backend area

Priority **P3**. Depends on S18 (removes dead wrappers first). Unblocks S29.

## 1. Goal and decisions implemented
- M0 cleanup (a): one frontend API client per backend area.
- The UI does not change.

## 2. Current state
- **`JobsApiService` and `TrackerApi`** both point at `/api/jobs`. Only `parseJd` overlaps:
  - The `JobsApiService.parseJd` copy (`jobs-api.service.ts:106`) is unused.
  - The `TrackerApi.parseJd` copy (`tracker-api.service.ts:117`) is the one that is used.
  - `TrackerApi` callers: tracker-preferences, smart-add, application-detail, answer-library, tracker and application-dialog.
- **`MockApiService` and `AssessmentApiService`** both point at `/api/assessment/sessions` (`mock-api.service.ts`, `assessment-api.service.ts:33-64`).
  - `mock.component.ts` uses both (`:153,186,254,308`).
- **`PlaybookV2Api`** lives in the feature folder (`features/playbook/redesign/playbook-v2.api.ts:25`). It duplicates calls from other services:
  - Knowledge calls (`:167,172,188,212-215`).
  - Jobs communications calls (`:221-245`), which overlap `TrackerApi` (`:182-204`).
- **AI settings live in `PracticeApi`** (`practice-api.service.ts:590-670`). `intake-panel.component.ts:443` injects `PracticeApi` under the name `aiApi`. S03 moves the AI settings methods.
- **Duplicate DTOs:** `mock-session.component.ts:24` declares its own types.

## 3. Model / DB
None.

## 4. API / backend
None.

## 5. UI
- **Target services in `web/src/app/core/api/`:**

  | Service | Backend | Absorbs |
  |---|---|---|
  | `jobs-api.service.ts` | `/api/jobs/*` | `TrackerApi`, plus the PlaybookV2 comms calls |
  | `interviews-api.service.ts` | `/api/interviews/*` | PlaybookV2 interviews calls (assets, rounds, review, prep-report, speakers) |
  | `knowledge-api.service.ts` | `/api/knowledge/*` | PlaybookV2 knowledge calls |
  | `assessment-api.service.ts` | `/api/assessment/*` | `MockApiService`, plus the practice calls currently in `PracticeApi` |
  | `ai-api.service.ts` | `/api/ai/*` | already done in S03 |
  | `ocr-api.service.ts`, `analytics-api.service.ts`, `auth-api.service.ts`, `admin-api.service.ts` | unchanged | |

- **`PracticeApi`:** keep it as a thin façade over `AssessmentApiService` for the practice tree, or rename it. Pick **rename**, to `PracticeApiService`, keeping only practice concerns (materials, categories, recordings, dictionary, tts, storage), all under `/api/assessment`. This is acceptable as a sub-area client.
- **Migration approach:** move the methods, update the imports and delete the old files (`tracker-api.service.ts`, `mock-api.service.ts`, `playbook-v2.api.ts`).
- **Types:** fix `api.models.ts` so Mock types match the backend, and delete the local DTO re-declarations.
- **Lint guard:** add an ESLint `no-restricted-imports` rule (or a Jest test that greps the source) to block new `/api/` string literals outside `core/api/`, keeping ARC-11 enforced.

## 6. Integration
None.

## 7. Libraries and assets
None.

## 8. Tests
- `tsc --noEmit`, `ng build` and the whole Jest suite stay green. The existing specs `practice-api.service.spec.ts` and `playbook-local.helpers.spec.ts` are updated.
- The full Playwright suite stays green.
- A new guard test fails on `/api/` literals outside `core/api`.

## 9. Done when
- [ ] Each backend area has one client in `core/api/`.
- [ ] `TrackerApi`, `MockApiService` and `PlaybookV2Api` are deleted.
- [ ] Mock types are fixed, with no duplicate DTOs.
- [ ] The guard against new API paths outside `core/api` is in place.
- [ ] CI is green with no UI change.

## 10. Risks and open items
- **Merge conflicts:** this is a large mechanical diff. Schedule it when no other frontend slice is in flight.
