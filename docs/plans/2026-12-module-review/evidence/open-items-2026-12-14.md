# Open items from the 2026-12-13 slice tests (2026-12-14)

Fixed and checked on an isolated stack (project `yi-slices`, generated values). The real stack and database were not used.

## Fixed
- S12: round numbers follow date order everywhere (server: upcoming, calendar, company rounds, reminders, prep plan, weak-question source; web: Tracker drawer). The calendar now takes "today" from the profile time zone, as Playbook does.
- S20: the source-company list counted a card twice when it had both the single source field and the source array.
- S23: a failed AI gateway call during a voice answer reported "AI question generation failed"; it now reports the speech service. Checked live with the gateway stopped: 502 `speech.upstreamFailed`.
- S09: admin stats show "content grants (24h)"; role names are unique ignoring case (live: 409).
- S08: the "account deleted" email row drops the address and name once sending ends (live: `redacted` / `{}` / `Sent`, no row keeps the address).
- Sign-in: two sign-ins to one account at the same moment could fail with 409. Found while running the browser tests; now retried.
- Browser tests s16 (stale days) and t81 (manual fallback): 32/32 over eight repeats.

## Checked in the browser
- Dictionary credits: author links to the Commons file page, licence links to the matching deed (CC BY-SA 3.0, CC BY 3.0 US).
- A round added from Playbook stored the date and the profile time zone (`2027-03-15`, `Asia/Tokyo`).
- Admin deletion: the user went to pending deletion, sign-in returned 409 `auth.pendingDeletion`, the notice was queued.

## Test results
Backend: all projects pass except 7 `GitIgnoreDictionaryTests`, which need a Git checkout the test container does not have. Jest 1439/1439, `tsc` clean, templates 34/34. Playwright 59 passed, 1 skipped, on a fresh database. Re-running the suite on a used database fails some cases on timeouts.

## Still open
- Initial web bundle is 1.12 MB (267 kB compressed): warning at 500 kB, error at 1.2 MB. About 390 kB is the translation table; meeting the warning budget needs per-language loading and more.
- Cross-time-zone differences can still appear where the server uses UTC for "upcoming".
- A word with an `Unknown` licence can show in the on-demand dictionary tier (seen: "the", UK).
- External: email sending (SES), real AI and speech keys, production hosting and Turnstile.
