# S31: Docs and spec reconciliation

Priority **P3**. Depends on all other slices. It runs last, but can be updated a little at a time as slices land.

## 1. Goal and decisions implemented
- Rewrite ARCHITECTURE.md so it matches the code (M0).
- Bring the specs in line with Forrest's decisions:
  - The OCR spec names RapidOCR.
  - AP-1 is marked resolved (a live link already).
  - The removed parts are marked removed.
  - Each CONF entry gets a status.

## 2. Current state
`ARCHITECTURE.md` is out of date in several places:
- **Services and routes:** it lists "6 services", leaves out AiGateway, OCR, `/api/ai` and `/api/ocr`, and has outdated size figures (§1, §6).
- **Communication rule:** it says "services never call each other directly" (§7), which no longer holds.
- **Specs:** `docs/fix-program/source/specs/*.md`. Each ends with a CONF-* list. `platform-ocr-spec.md` still says PaddleOCR; `ai-practice-spec.md` still describes AP-1 as a copy.

## 3. Model / DB
None.

## 4. API / backend
None.

## 5. UI
None.

## 6. Integration (docs to change)
- **`ARCHITECTURE.md`:**
  - Services: 7 business services plus AiGateway, the Python OCR service, the Gateway and the Worker.
  - Ports and gateway routes, including the anonymous allowlist, the internal-deny rule and the fallback 404.
  - **The communication rule:** synchronous HTTP for request/response calls (AI, OCR, the Worker writing back, Analytics reconcile, and context fetches that forward the user's JWT); events for state changes.
  - An event catalogue: every contract with its publisher and consumers after S08, S10, S11, S15, S20, S21 and S22.
  - Security: gateway JWT, the credential vault, grant tokens.
  - Email outbox.
  - Up-to-date size figures.
- **Specs:**
  - `platform-ocr-spec.md`: engine is RapidOCR (PP-OCR models). Consumers are Playbook, Resume, Tracker and Tech Stack (S27).
  - `ai-practice-spec.md`: AP-1 is resolved; it is a live link.
  - `playbook-redesign-spec.md`: Review & to-dos and the prep read-back are removed (S18). Round state rules come from S12, entry auto-creation from S11, and in-place JD from S13.
  - `tech-stack-spec.md`: heatmap removed, category entity (S19), suggestions (S20).
  - `calendar-spec.md`: CAL-1 resolved (S14), CAL-2 email (S15).
  - `tracker-spec.md`: rounds are read-only from Playbook (S10), the stale rule and preferences (S16), favorites (ticket 73).
  - `resume-spec.md`: RS-1 (S27), RS-2 and RS-3 (S17).
  - `analytics-spec.md` and `dashboard-spec.md`: sources and funnel semantics (S21, S22).
  - `admin-ai-settings-spec.md`: the vault, Speech moved to AiGateway, system roles read-only, content view.
  - `ai-mock-spec.md`: answer modes, nullable dimensions, context per mode.
- **`spec-conflicts-index.md`:** mark every CONF entry as resolved, with the slice and commit.
- **`docs/fix-program/FIX-STATUS.md`:** final status of tickets 176–207.
- **`CLAUDE.md`:** the tech-stack section names AiGateway and OCR, and the doc map points to `docs/plans/2026-12-module-review/PLAN.md`.

## 7. Libraries and assets
None.

## 8. Tests
- A link check (a script or `markdown-link-check`) over `docs/` and `ARCHITECTURE.md`. Every relative link must resolve.
- A manual review of ARCHITECTURE against `src/Services.Gateway/appsettings.json` and the `IntegrationEvents.cs` contracts.

## 9. Done when
- [ ] ARCHITECTURE.md matches the code: services, routes, communication rule, events, security. **Not done in the 2026-12-11 pass** (open; see §11).
- [x] Every affected spec is updated and every CONF entry has a status (2026-12-11: `spec-conflicts-index.md` S31 status table; status notes at the top of the 11 affected specs; merge-time deviations in §11 of the slice specs S03/S05/S06/S08/S09/S15/S20/S24/S26 and §4/§12 of S29).
- [x] CLAUDE.md is updated (OCR and Gateway in the tech-stack line; module-review plan link).
- [x] The link check passes (see §11 for the check and its scope).

## 10. Risks and open items
None.

## 11. Status at the 2026-12-11 reconciliation
- **Done in this pass:** PLAN §5 status table for S00–S31; FIX-STATUS rows 176–207 plus a module-review registry block with open items; deviation records in the slice specs listed in §9; CONF status table; status notes in the affected specs; CLAUDE.md.
- **Not done:** `ARCHITECTURE.md` rewrite (services, routes, communication rule, event catalogue, security, email outbox, size figures). Left open for a follow-up. The text in §2 and §6 above still describes the target.
- **Link check:** relative links in the files this pass touched were checked with grep (see the PR description).

## 12. Owner sign-off (2026-12-12)
- Forrest signed off on the spec set in chat on 2026-12-12 ("S31 签收").
- The ARCHITECTURE.md item in section 9 is still unchecked in this file. It is accepted by the owner with that note.
