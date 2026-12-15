# Verification of all 32 slices (2026-12-14)

Code: `develop-new-features` `07ca7615` plus the changes in the same PR as this file. Every "Done when" item has a verdict.

**Result (updated 2026-12-15):** 27 VERIFIED, 5 BLOCKED-EXTERNAL. 164 of 169 items pass. S00 item 10 was proven on 2026-12-15 (see the S00 table).

## What was run

| Check | Result |
|---|---|
| Backend suites | 2979/2979 (Analysis.Worker 134, BuildingBlocks 367, AiGateway 61, Analytics 138, Assessment 645, Gateway 29, Identity 178, Interviews 653, Jobs 585, Knowledge 189). The dictionary memory-budget test fails inside the full Assessment run and passes alone, which is how CI runs it. |
| Web | Jest 1439/1439, `tsc` clean, templates 34/34, production build OK (initial 1.12 MB) |
| Browser tests | 59 passed, 1 skipped, on a fresh isolated copy |
| Live API checks | on the isolated copy (test values, stand-in providers) |
| Real database | read-only counts only |

"Live" proof with a date in brackets comes from `live-checks-2026-12-13.md`, `parallel-slice-tests-2026-12-13.md` or `open-items-2026-12-14.md`. Real Email, Speech and LLM providers were not called.

## Fixed during this pass

- S28: two AI calls still lived in the practice API client.
- S31: the architecture document missed one gateway route and one rate-limit policy.
- Two browser tests typed into a dialog before it was ready.

## Noticed, not changed

- ~~The speech settings endpoints returned 500 on a fresh install with `Migrations__S03SpeechEnabled=false`.~~ Fixed later the same day: the table is now created when there are no old keys to copy (`StartupMigrationTests`; checked on an empty install, before and after a restart).
- S11: one application on the real database has two live Playbook entries, and one entry has no application (seen 2026-12-13).
- A dictionary word with an `Unknown` licence can show in the on-demand tier.

## S19 merge report (real database, no names or personal values)

One user owns Tech Stack cards. Before (2026-12-08 backup): 10 live cards in 6 distinct topics. After: 10 live cards in 6 categories of 2, 1, 1, 1, 4 and 1 cards, plus 2 empty categories. Cards without a category: 0. Cards whose topic differs from the category name: 0. Duplicate category names: 0.

## Items by slice

### S00: VERIFIED (2026-12-15)

| # | Result | Proof |
|---|---|---|
| 1 | Pass | `git ls-remote`: tip 07ca7615 contains 7a355e9 |
| 2 | Pass | PROTOCOL.md carries the v1.1 rules |
| 3 | Pass | ci.yml triggers on `main`; runs Identity, AiGateway and Jest |
| 4 | Pass | CI green on PRs #152 and #153; counts below |
| 5 | Pass | FIX-STATUS rows 176-207 and the objection 11 mapping |
| 6 | Pass | `docker-compose.test.yml`; container `yourinterview-postgres-test` |
| 7 | Pass | `scripts/dotnet-in-docker.sh` |
| 8 | Pass | no literal 5432 connection string in any test project |
| 9 | Pass | `scripts/backup-real-db.sh`; dumps in `recordings/db-backups/` |
| 10 | Pass (2026-12-15) | Test DB `yourinterview-postgres-test` holds 1 AI key and 1 speech key, all encrypted (`v1:`); 0 of them have the same ciphertext as any key in the real database (per-row md5 compared, nothing printed). Logs of all 9 `yourinterview-*` containers plus the test database were searched for the 11 secret values in `deploy/.env`: 0 hits. Limit: keys saved inside the app are encrypted in the database, so they cannot be searched in plain text. |

### S01: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | live: 401 without a token on 8 routes |
| 2 | Pass | Program.cs policies; live 429 observed; Gateway.Tests |
| 3 | Pass | live: 30 OCR calls, then 429 |
| 4 | Pass | live: 404 `gateway.routeNotFound` |
| 5 | Pass | no `GatewayAuthMiddleware` in src |
| 6 | Pass | Gateway.Tests 29/29; browser run green |

### S02: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | SettingsPolicyTests |
| 2 | Pass | OwnDataDeletePolicyTests in Interviews, Knowledge, Assessment |
| 3 | Pass | SettingsWriteApiTests |
| 4 | Pass | sweep recorded; its one open point (practice materials) was decided by the owner on 2026-12-13 (PR #144: `User` has `mock.manage`) |
| 5 | Pass | authorization tests; s02 browser specs |
| 6 | Pass | ticket 68 marked VERIFIED in this PR |

### S03: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | CredentialCipherTests |
| 2 | Pass | real DB: every key column is `v1:`; old speech table holds no plaintext |
| 3 | Pass | live: old endpoints return 410 |
| 4 | Pass | InternalCredentialApiTests; live 404 through the gateway |
| 5 | Pass | SpeechKeyProviderTests |
| 6 | Pass | `ai-api.service.ts` owns the speech key calls |
| 7 | Pass | S03 slice file and evidence |

### S04: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | SpeechCredentialTests |
| 2 | Pass | code `speech.notConfigured` and the round-record notice |
| 3 | Pass | Interviews preflight tests |
| 4 | Pass | TextModeTests |
| 5 | Pass | no `AzureSpeech__Key` in compose or `.env.example` |
| 6 | Pass | Analysis.Worker 134/134, Interviews 653/653 |

### S05: BLOCKED-EXTERNAL

| # | Result | Proof |
|---|---|---|
| 1 | Pass | EmailPlatformTests |
| 2 | Pass | EmailVerificationApiTests |
| 3 | Pass | EmailVerificationApiTests |
| 4 | Pass | verify-email helpers spec; s05 browser spec |
| 5 | External | SES, domain and DNS not set up |
| 6 | Pass | s05-register-verify in CI |

### S06: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | PasswordResetApiTests |
| 2 | Pass | PasswordResetApiTests |
| 3 | Pass | s06 browser spec; password-reset helpers spec |
| 4 | Pass | Identity 178/178; browser run |

### S07: BLOCKED-EXTERNAL

| # | Result | Proof |
|---|---|---|
| 1 | Pass | S07TurnstileAuthTests; live `auth.botCheckFailed` without a token |
| 2 | Pass | live `/api/auth/client-config` |
| 3 | Pass | S07 tests |
| 4 | Pass | GatewayRouteHardeningTests; live 429 |
| 5 | Pass | suites and browser run |
| 6 | External | production hostname and Turnstile keys |

### S08: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | s08 browser spec; live purge (2026-12-13) |
| 2 | Pass | AccountDeletionTests; live admin delete (2026-12-14) |
| 3 | Pass | seven purge consumer tests; live: all 7 confirmed (2026-12-13) |
| 4 | Pass | AccountDeletionTests; live re-registration 202 |
| 5 | Pass | `ToString("N")` user folders |
| 6 | Pass | suites and browser run |

### S09: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | live: changing the system `User` role returns 400 (2026-12-13) |
| 2 | Pass | S09AdminContentAccessTests; live revoke and expiry, audit rows |
| 3 | Pass | ContentGrantMiddlewareTests; per-service read-surface tests |
| 4 | Pass | s09 mock browser spec (six areas, playback); live read incl. audio |
| 5 | Pass | suites and browser run |

### S10: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | `evidence/S10-S11-real-db-2026-12-11.md` |
| 2 | Pass | real DB: no jobs round table; S10RoundsSingleOwnerTests |
| 3 | Pass | RecordRoundOutcome/Schedule and Stats tests |
| 4 | Pass | drawer "Open in Playbook" button |
| 5 | Pass | `UpdateRound_AcceptsFailedAlias_AsRejected`; interviewer assertion in Jobs tests |
| 6 | Pass | PLAN note mapping ticket 114 to S10 |

### S11: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | S11AutoPlaybookEntryTests; s11 browser spec |
| 2 | Pass | S11AutoPlaybookEntryTests |
| 3 | Pass | real DB today: 9 Interview applications, 0 without an entry |
| 4 | Pass | s11 browser spec |
| 5 | Pass | suites |

### S12: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | round and reminder helper specs |
| 2 | Pass | s12 browser spec |
| 3 | Pass | display-number fix (PR #152) and tests |
| 4 | Pass | browser run |

### S13: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | s13: paste JD, attach PDF, paste resume text |
| 2 | Pass | s13: link existing, create and link |
| 3 | Pass | s13 compares both pages |
| 4 | Pass | browser run |

### S14: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | range endpoint tests |
| 2 | Pass | s14 browser spec |
| 3 | Pass | s12/s14 browser specs |
| 4 | Pass | Dashboard upcoming list, browser run |
| 5 | Pass | browser run |

### S15: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | ReminderTimeZoneTests |
| 2 | Pass | ReminderDueDispatcherTests, RoundReminderDueConsumerTests; live fix (2026-12-13) |
| 3 | Pass | s15 browser spec |
| 4 | Pass | suites |

### S16: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | TrackerS16PreferencesTests |
| 2 | Pass | tracker-stale helpers spec |
| 3 | Pass | s16 browser spec |
| 4 | Pass | owner approved the `mockups/S16-favorites.html` design in chat on 2026-12-14; s16 browser spec |
| 5 | Pass | ticket 73 recorded VERIFIED in FIX-STATUS |
| 6 | Pass | suites and browser run |
| 7 | Pass | Settings line exists; P9 confirmed 2026-12-12 (PLAN) |

### S17: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | s17 browser spec |
| 2 | Pass | s17; resume-draft helpers spec |
| 3 | Pass | s17 browser spec |
| 4 | Pass | suites and browser run |
| 5 | Pass | spec-conflicts index: CONF-RS-2/3 resolved |

### S18: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | only password and column "hide" names remain |
| 2 | Pass | `evidence/S18-verification.md` |
| 3 | Pass | `evidence/S18-verification.md` |
| 4 | Pass | specs gone; no todo, heatmap or review-activity i18n keys |
| 5 | Pass | restored the 2026-12-08 01:27 backup (before PR #22): five tables have identical counts |
| 6 | Pass | CI green |

### S19: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | merge report below, built from the backup and the real DB |
| 2 | Pass | KnowledgeCategoryHandlerTests |
| 3 | Pass | S19CardCategoryIdTests; s19 browser spec |
| 4 | Pass | Assessment category tests |
| 5 | Pass | suites |

### S20: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | live with a stand-in AI service (2026-12-14) |
| 2 | Pass | S20KnowledgeSuggestionTests; live |
| 3 | Pass | s20 browser specs; live accept |
| 4 | Pass | no extraction event in src |
| 5 | Pass | suites and browser run |

### S21: BLOCKED-EXTERNAL

| # | Result | Proof |
|---|---|---|
| 1 | Pass | S21AbilityEventsTests; live mock and practice |
| 2 | Pass | S21DeadPathRemovedTests |
| 3 | Pass | RadarContractTests |
| 4 | Pass | radar helpers spec; s21 browser spec |
| 5 | Pass | suites and browser run |

### S22: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | S22FunnelMasteryTests |
| 2 | Pass | s22 browser spec; funnel helpers spec |
| 3 | Pass | S22FunnelMasteryTests |
| 4 | Pass | suites |

### S23: BLOCKED-EXTERNAL

| # | Result | Proof |
|---|---|---|
| 1 | Pass | SpeechMetricsBoundaryTests; Worker suite |
| 2 | External | only stand-in Speech and LLM used; real Azure transcription of webm never run |
| 3 | Pass | S23MockVoiceScoringTests |
| 4 | Pass | s23 browser spec |
| 5 | Pass | suites |

### S24: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | S24 tests; s24 browser specs |
| 2 | Pass | S24InterviewContextTests (SSRF, cache) |
| 3 | Pass | S24MockContextTests; live snapshot |
| 4 | Pass | suites |

### S25: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | AudioCreditTests |
| 2 | Pass | dictionary credit spec; live links checked (2026-12-14) |
| 3 | Pass | suites |

### S26: BLOCKED-EXTERNAL

| # | Result | Proof |
|---|---|---|
| 1 | Pass | s26 browser spec |
| 2 | Pass | legal-content spec; owner accepted the text |
| 3 | Pass | CorsOriginPolicyTests, GatewayCorsTests |
| 4 | External | no review by a qualified person |
| 5 | Pass | suites |
| 6 | External | production domain and CORS origins |

### S27: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | s27-resume-scan |
| 2 | Pass | s27-smart-add-screenshot |
| 3 | Pass | s27-techstack-screenshot |
| 4 | Pass | ocr-image spec |
| 5 | Pass | browser run |

### S28: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | fixed here: the two AI calls moved from the practice client to `AiApiService`; assessment keeps two clients by design (spec §4) |
| 2 | Pass | the three classes are gone |
| 3 | Pass | one export per Mock type |
| 4 | Pass | api-path-guard spec |
| 5 | Pass | tsc, Jest 1439, build, browser run |

### S29: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | MessageLocalizationTests |
| 2 | Pass | seven inventory files; owner accepted zh and fr |
| 3 | Pass | `Resx_EveryEnglishKey_HasTranslationInZhAndFr` |
| 4 | Pass | no Chinese literals in `api-client.ts` or the error helpers |
| 5 | Pass | suites |

### S30: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | P9 confirmed 2026-12-12; import endpoints gone |
| 2 | Pass | real DB: `tech_stack_categories` absent |
| 3 | Pass | decision recorded in PLAN |
| 4 | Pass | s30 browser spec; S30BackupRestoreTests |
| 5 | Pass | suites |

### S31: VERIFIED

| # | Result | Proof |
|---|---|---|
| 1 | Pass | fixed here: gateway table gained `/api/logto/**` and the `auth-refresh` limit |
| 2 | Pass | status table and owner sign-off (2026-12-12) |
| 3 | Pass | CLAUDE.md tech-stack line and plan link |
| 4 | Pass | 186 relative links checked; the 3 hits are regex text |
