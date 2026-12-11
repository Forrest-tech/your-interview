# S13: Fill the JD and resume from Playbook

Priority **P1**. Depends on S10, for the `by-application` lookup and the link logic.

## 1. Goal and decisions implemented
- **M6 JD and resume:** Playbook can fill an empty JD or tailored resume in place.
- **One source:** the data is written to the Tracker application (Jobs), so both pages update.
- **Locked:** the four-cell strip layout stays.

## 2. Current state
- **Info strip:** template `web/src/app/features/playbook/playbook-detail.component.html:124-170`, logic `playbook-detail.component.ts:115-232`, loaders `:415-475`.
- **Data sources:**
  - `getApplication(appId)`: `jdText`, `jdSummary`, `companyDescription`.
  - `GET /api/jobs/resume-text`.
  - `GET /api/jobs/applications/{id}/resume`: the effective resume (tailored, then base file, then base text).
  - `GET …/resume-file`.
  - Wrappers in `core/api/jobs-api.service.ts:116,144,157`; endpoints in `JobsController.cs:505,630,650`.
- **Empty-state text:** `pb.v2.d.stripJdEmpty`, `stripResumeEmpty` and `resumeUnlinked` (`i18n.service.ts:2718-2731`). Nothing in these empty states can be acted on.
- **Write endpoints that already exist:**
  - `PUT /api/jobs/applications/{id}/jd` (`JobsController.cs:174`).
  - Per-application resume text and file uploads (`:666`, `:691`; resume-file POST).
- **Linking:** `tryMatchApplication` (`playbook-detail.component.ts:493-514`) auto-links only on a single exact match. Otherwise it leaves the entry unlinked.

## 3. Model / DB
None.

## 4. API / backend
- No new backend endpoints. Reuse the JD PUT and the per-application resume upload, then `POST /api/interviews/{id}/link-application`.
- Check: the JD PUT must accept up to 200,000 characters, the FUN-04 limit. It already does since FUN-04.

## 5. UI
- **JD cell, when empty:** a "Paste JD" button opens a dialog with:
  - a textarea
  - an optional "fetch from URL" field that reuses smart-add parsing via `TrackerApi.parseJd`, with no new backend
  - Save, which calls `PUT jd` and refreshes the strip
- **Resume cell, when empty or untailored:** an "Attach resume" menu:
  - "Upload tailored PDF": the existing per-application resume-file POST.
  - "Use my master resume": no write, just a confirm.
  - "Paste tailored text".
- **Entry with no linked application:** both buttons first open a "Link to application" picker.
  - The picker lists recent applications at the same company, plus search. It calls `link-application`.
  - It can also offer "Create application from this entry", calling the existing Jobs create with company and role. This adds a Tracker application, which matches the auto-entry rule.
- **Score cell:** recomputes after any change (the existing computed).
- **New components:** `redesign/info-strip/paste-jd-dialog.component.ts`, `attach-resume-menu.component.ts`, `link-application-picker.component.ts`.
- **i18n:** `pb.v2.strip.pasteJd`, `.attachResume`, `.linkApp` and related keys.

## 6. Integration
- The Tracker drawer shows the same JD and resume instantly, because there is a single source in Jobs.

## 7. Libraries and assets
None. pdf.js is already used for preview.

## 8. Tests
- **Jest:** the picker's filter and sort helper (same company first).
- **Playwright** `s13-playbook-paste-jd.spec.ts`:
  - Open an entry that has no JD, paste one, and check the strip and the Tracker drawer both show it.
  - Upload a tailored PDF fixture (from `e2e/fixtures`) and check the Resume used cell.
  - Link an unlinked entry through the picker.

## 9. Done when
- [ ] Empty JD and resume cells can be filled from Playbook, and the data is written to the Tracker application.
- [ ] An unlinked entry can be linked to an existing application, or one can be created.
- [ ] Both pages show the same data straight after saving.
- [ ] E2E is green.

## 10. Risks and open items
None.
