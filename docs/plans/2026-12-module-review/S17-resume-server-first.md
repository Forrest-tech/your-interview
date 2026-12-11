# S17: Resume, server first

Priority **P1**. Depends on nothing.

## 1. Goal and decisions implemented
- M4 keeps one master resume plus a tailored resume per application.
- The server copy always wins (fixes RS-3).
- The saved text is visible and editable (fixes RS-2).

## 2. Current state
- **Load order** (`web/src/app/features/resume/resume.component.ts:72-95`): it reads localStorage `yi-my-resume` first and only calls `GET /api/jobs/resume-text` when the local copy is empty. A stale draft therefore wins.
- **No concurrency pin:** on the local-first path `backendRowVersion` stays null, so saves aren't pinned to a version.
- **Save** (`:113-158`): writes local first, then `PUT resume-text`. If the backend call fails it reports "saved locally only".
- **Display** (`resume.component.html:17-20`): a `<pre class="saved-resume-text">` shown when not editing and there's no PDF.
- **Dead code:** the static `getSavedResume()` (`:204`) is local-only and has no external callers.
- **Endpoints:** `JobsController.cs:505,522,533` (text) and `:555,589,605,616` (file).

## 3. Model / DB
None. Check that the `PUT resume-text` DTO includes `version` (xmin) for concurrency. If it doesn't, add it in this slice.

## 4. API / backend
- `GET resume-text` returns `{text, updatedAt, version}`. Add `updatedAt` if it's missing.
- `PUT` with a stale `version` returns 409 `concurrency_conflict`. The existing ServiceDefaults mapping handles this (`ServiceDefaults.cs:362-375`).

## 5. UI
- **Load:** always call `GET` first and use its result.
- **Drafts:** localStorage keeps only **unsaved edits**, as `yi-my-resume-draft` = `{text, basedOnVersion, savedAt}`.
- **Restore banner:** when a draft exists whose `basedOnVersion` doesn't match the server version, or whose text differs from the server text, show "You have an unsaved draft from {time}". It offers Restore draft or Discard.
- **Edit in place:** the saved text shows in a read view with an Edit button that switches to a textarea. Save sends `PUT` with `version`.
  - **Success:** clear the draft.
  - **409:** keep the draft and say "The resume was changed elsewhere", with Reload.
  - **Network error:** keep the draft and show "Not saved".
- **Migration of old data:** the old `yi-my-resume` key is read once as a draft candidate and then removed.
- **Cleanup:** delete `getSavedResume()`.
- **i18n:** `resume.draft.*`.

## 6. Integration
- Tracker and Playbook read the effective resume from the server, so they're unaffected.

## 7. Libraries and assets
None.

## 8. Tests
- **Jest:** a new `resume-draft.helpers.ts` with a pure `decideInitialState(server, draft)`. Cases:
  - no draft
  - same version and text
  - stale draft
  - newer server
  - legacy key
- **Jobs.Tests:** a resume-text `PUT` with an old version returns 409.
- **Playwright** `s17-resume-server-first.spec.ts`:
  - Put a stale draft in localStorage, update the server via the API, then load.
  - The server text shows, along with the restore banner.

## 9. Done when
- [ ] The server is always loaded first. Drafts are only used for recovery, behind a banner.
- [ ] Saves are pinned to the version, and a 409 is handled.
- [ ] The saved text can be edited in place.
- [ ] Jest, backend and E2E tests are green.
- [ ] CONF-RS-2 and CONF-RS-3 are marked resolved in the resume spec (S31).

## 10. Risks and open items
None.
