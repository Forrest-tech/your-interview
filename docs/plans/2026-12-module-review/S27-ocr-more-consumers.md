# S27: OCR for Resume, Tracker and Tech Stack

Priority **P2**. Depends on S01 (OCR requires a login and is rate-limited).

## 1. Goal and decisions implemented
- **M3: OCR is shared across the platform.** Playbook already uses it. This slice adds Resume (scanned PDFs or images), Tracker smart-paste screenshots, and Tech Stack cards created from a screenshot.
- **Screenshots stay local by default.** Only the image is sent to the self-hosted OCR service.
- **The vision-LLM fallback stays labelled.**

## 2. Current state
- **OCR service:** `src/ocr-service/app.py` (RapidOCR).
  - `POST /v1/ocr` (sync, line 249).
  - `POST /v1/ocr/jobs` plus `GET /v1/ocr/jobs/{id}` (async, lines 258 and 270).
- **Frontend client:** `web/src/app/core/api/ocr-api.service.ts:7`, also called from `practice-api.service.ts:664`.
- **Playbook usage (the pattern to copy):** intake multi-image paste. `t81-ocr-entry-to-card.spec.ts` covers it.
- **Resume:** reads txt/md directly, and pdf text through pdf.js (`core/utils/pdf-text.ts`). A scanned PDF produces empty text, and there is no OCR fallback (CONF-RS-1).
- **Tracker smart-add:** `features/tracker/smart-add-dialog.component.ts` takes a URL or pasted text, parsed by `TrackerApi.parseJd` at `:573`.
- **Tech Stack:** the card create dialog takes text only.
- **Vision fallback:** AiGateway `vision/extract-text` exists, exposed via `PracticeApi.extractImageText`.

## 3. Model / DB
None.

## 4. API / backend
None. Reuse the OCR service and the gateway route.

## 5. UI
- **Shared helper `core/utils/ocr-image.ts`:**
  - `ocrImages(files: Blob[]): Promise<{text, lines, engine:'ocr'|'vision', confidence}>`.
  - Calls `OcrApiService` and joins pages in order.
  - Falls back to vision only when the user has an LLM key **and** OCR confidence is below the existing threshold. The fallback is labelled in the UI.
- **Resume** (`features/resume/resume.component.ts`):
  - When `pdf-text` returns less than 50 characters per page, render each page to a canvas with pdf.js at 2× scale, convert to PNG and run OCR. Show "Text extracted by OCR — please review" above the editable text.
  - Accept PNG and JPG uploads too, OCR only, without storing the file. PDF storage is unchanged.
- **Tracker smart-add dialog:** a paste or drop zone for screenshots. OCR text goes into the existing textarea, then `parseJd`.
- **Tech Stack create dialog:** a "From screenshot" button. OCR text fills the question field, with a split helper: the first line is the question, the rest goes to notes.
- **i18n:** `ocr.*` (reviewing, failed, labelled-by-vision).

## 6. Integration
- **Rate limit:** large PDFs can hit the per-user OCR limit of 30/min. Send pages through the async jobs endpoint for documents over 5 pages.

## 7. Libraries and assets
- No new packages. pdf.js 3.11 is already a dependency and handles canvas rendering.

## 8. Tests
- **Jest:** helpers for page-text thresholds, page joining, and the decision whether to fall back to vision.
- **Playwright:**
  - `s27-resume-scan.spec.ts` uploads a scanned-PDF fixture (add `e2e/fixtures/scanned-resume.pdf`) and checks the OCR notice and the extracted text.
  - `s27-smart-add-screenshot.spec.ts` pastes an image fixture and checks that the textarea is filled and parsing runs.
  - OCR is real in CI (the compose OCR service), or mocked if it's too slow. Decide by measuring runtime in CI.

## 9. Done when
- [ ] Scanned PDF and image resumes get OCR text that can be edited.
- [ ] Tracker smart-add accepts screenshots.
- [ ] Tech Stack can create a card from a screenshot.
- [ ] Vision fallback is labelled and only used with the user's key.
- [ ] E2E is green.

## 10. Risks and open items
- **Assets:** a scanned-PDF fixture with no personal data is needed. Generate one from a synthetic resume.
