# Real-DB status check: S03, S10, S11, S30 (2026-12-13)

Read-only queries against the real database (container `yourinterview-postgres`), run after the stack was rebuilt from `develop-new-features` @ `08e6ec0a`. Counts only; no key or personal value was read out.

| Slice | Check | Result |
|---|---|---|
| S03 | `aigateway.ai_settings` rows / non-empty keys without `v1:` | 2 / 0 |
| S03 | `aigateway.prep_source_settings` rows | 0 |
| S03 | `aigateway.speech_settings` rows / plaintext keys | 1 / 0 |
| S03 | users in `assessment.speech_settings` missing from the gateway table | 0 |
| S03 | **`assessment.speech_settings` rows / plaintext keys (old table)** | **1 / 1** |
| S10 | `jobs.interview_rounds` exists | no |
| S10 | `S10_DropJobsInterviewRounds` in the history table | yes |
| S11 | live applications in Interview status / without a live entry | 9 / 0 |
| S11 | applications with more than one live entry | 1 |
| S11 | live entries without an application | 1 |

Code checks: no `InterviewRound` entity remains in Jobs; none of the legacy `/import` endpoints remain in Jobs, Interviews or Knowledge; backup and restore endpoints, the old-format mapper spec and `web/e2e/s30-backup-roundtrip.spec.ts` are present (CI green on #139; no separate live run here). Earlier run records: [S10-S11-real-db-2026-12-11.md](S10-S11-real-db-2026-12-11.md), S30 section 12.

## Open
- **S03:** master-key backup and real provider keys are still unconfirmed. Dropping the old table is not written yet.

## Follow-up, same day (owner-approved)
The gateway ciphertext was decrypted with the deployed master key and matched the old plaintext value (only true/false was printed). After a backup (`yourinterview-20261213-201047.dump`), `assessment.speech_settings."Key"` was set to empty: 1 row updated, 0 non-empty keys left; assessment and aigateway stayed healthy. Older backups still contain the plaintext value.
- **S11:** the duplicate entry and the unlinked entry were not changed (owner decides).
