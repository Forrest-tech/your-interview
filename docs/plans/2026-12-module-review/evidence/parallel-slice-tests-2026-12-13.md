# Parallel slice tests (2026-12-13)

Four test agents on `21ea0ac9`: automated suites (A), sign-in and admin slices (B), tracker and playbook slices (C), analytics and practice slices (D). B, C and D ran against an isolated stack with generated data; the real stack and database were not used.

Automated suites: all pass once the environment matches CI (backend 2968, Jest 1437).

## Defects fixed
- S04: pasted-text analysis always failed (service read returned 500, then the write-back was rejected).
- S08/S07: restore ignored Turnstile and did not count wrong passwords; purge left suggestions, review jobs, speech settings, reset tokens and old mail rows.
- S03: admin sessions could resolve plaintext AI keys inside the network. AI settings probe failures now return 400.
- S07: audit and Turnstile used the gateway's address instead of the client's.
- S20: Interviews had no AiGateway address (also true of the running stack), so question review never ran; accepting a suggestion could hide a card's older source.
- S21: interview sentence-integrity score never reached the radar.
- S02: storage settings counted every user's files. S15: new rounds had no time zone. S19: Uncategorized could be merged away.
- S24, S25, S26, S29: context snapshot for WeaknessFocus, two licence links, legal links on the reset pages, untranslated messages. Developer comments shown on two settings pages.

## Open
- **S08 (owner decision):** a password account can be deleted by typing the email only. The server cannot tell Google-only accounts apart without a new column (database migration).
- S03: with `Migrations__S03SpeechEnabled=false` (compose default) the speech settings endpoints return 500. The running stack has the flag on.
- S12: some screens number rounds by stored order instead of display number; calendar and Playbook can disagree across time zones.
- S20: several accepted cards can show the same company label.
- Voice answers report an AI generation error when the AI gateway fails. S09 "grants (24h)" stat is missing. Role names differing only in case are accepted.
- Tests: s16 stale-days and t81 manual-fallback browser specs are flaky locally. Frontend initial bundle is over its 500 kB budget.

## Not covered
Real email, Speech and LLM providers, production Turnstile, admin-initiated deletion, real-database backup and merge reports.

## Follow-up checks on the fixed code (2026-12-14, `ad92574c`)

Isolated stack with generated data and a stand-in AI service; the real stack was not used.

Passed:
- S20: pasted text → analysis → review job `Succeeded` → question reviewed → suggestion → accepted into a card that had only the old single source; both sources kept.
- S21: sentence integrity appears on the radar. S24: WeaknessFocus session has a context snapshot.
- S02: storage settings count only the caller's files. S19: merging Uncategorized away returns 409.
- S08: after a forced purge no suggestion, review job, speech setting or reset token remains for the account.
- S26/S29: legal links on forgot and reset pages; backup and validator errors in zh and fr; no comment text on voice and LLM settings.

Not checked here: licence links in the browser (unit tests only), creating a round from the web page with a time zone (API only).

Still open, in addition to the list above: after a purge, the "account deleted" outbox row keeps the address; audit rows are retained.

Resolved 2026-12-14: the S08 owner decision. Password accounts must now give the password to delete; only accounts without one confirm by email.
