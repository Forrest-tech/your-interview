# S08: Account deletion and cross-service purge

Priority **P0**. Depends on S05. Unblocks S09 and S26.

## 1. Goal and decisions implemented
- Users can delete their own account. Deletion removes their data in every service.
- **Grace period:** the account is locked immediately. For 30 days, logging in offers to restore it. After that, all data and files are purged permanently and the email can be registered again.
- Admin deletion follows the same path.
- Recordings and transcripts are otherwise kept forever. Account deletion is the only purge trigger.

## 2. Current state
- **Admin delete** (`src/Services.Identity/Application/Admin/AdminHandlers.cs:331-360`):
  - Calls `Deactivate()` and `MarkDeleted()` (soft delete) and writes the `admin.user.deleted` audit entry.
  - Refresh tokens are **not** revoked, no other service is told, and no files are deleted.
  - The email stays in the unique index, so it can't be registered again.
- **Messaging:** Identity has no MassTransit. Events and the bus come from `src/SharedContracts/Messaging/MessagingExtensions.cs:19-80`.
- **Per-service data to purge** (UserId tables; children cascade):
  - **identity:** users, user_roles, refresh_tokens, audit_logs.UserId (the actor; keep it but anonymise)
  - **jobs** (`JobsDbContext.cs`):
    - companies `:66`; applications `:105` (cascade to status changes and rounds)
    - resumes `:91`, cover_letters `:185`, resume_files `:205` (bytes stored in the DB)
    - answer_templates `:226`, application_communications `:243`, application_favorites `:266`, application_questions `:281`
    - The query filter uses `CurrentUserId`, so the purge needs `IgnoreQueryFilters()`.
  - **interviews** (`InterviewsDbContext.cs`):
    - entries `:96` (cascade to assets, questions, weaknesses, rounds, guidance, actions, snapshots)
    - analysis_jobs `:303` (no UserId; delete by entry id)
    - star_stories `:326`, legacy_debriefs `:346`, legacy_pasted_materials `:361`, round_reminders `:376`
  - **knowledge:** knowledge_items `:73` (cascade to review logs and relations), tech_stack_categories `:154`, review_activities `:167`
  - **assessment:**
    - mock_sessions `:42` (cascade to questions and issues)
    - practice_materials `:128`, practice_categories `:156`, practice_recordings `:178` (cascade to scores)
    - speech_settings `:222` (removed by S03), practice_storage_settings `:232`, practice_tts_cache `:244`
  - **analytics:** ability_snapshots, pipeline_snapshots, mastery_breakdowns, mastery_item_states (`AnalyticsReadModels.cs:31,71,117,165`)
  - **aigateway:** ai_settings, prep_source_settings, speech_settings (from S03), call_logs
- **Files on disk:**
  - **Assessment:** `{ActiveRoot}/{userId:N[..8]}/{yyyy}/{MM}/…` (`src/Services.Assessment/Infrastructure/Storage/IAudioStore.cs:141-146`). The 8-character prefix can collide between users. Custom roots come from `UserStorageSetting.RootPath`. TTS cache files sit at `PracticeTtsCache.StoragePath`.
  - **Interviews:** `{root}/{entryId}/…` (`src/Services.Interviews/Infrastructure/Storage/InterviewAudioStore.cs:68-74`). `InterviewAsset.storagePath` holds the path.
  - **Worker scratch:** `Storage:WorkDirectory/{entryId}` (`src/Analysis.Worker/Consumers/InterviewAnalysisConsumer.cs:60-68`).

## 3. Model / DB
- **Identity migration `S08_AccountDeletion`:**
  - `users.DeletionRequestedAt` and `users.DeletionScheduledFor` (timestamptz, null).
  - `users.Status` (Active, PendingDeletion, Purging). Or derive it from those columns plus `IsDeleted`; pick an explicit enum.
  - New table `user_purge_status`: UserId, Service, RequestedAt, ConfirmedAt, Error. Primary key is (UserId, Service).
  - The unique email index becomes **partial**, applying only where status is not Purging. After the hard delete the row is gone and the email is free.
- **Assessment storage:** new recordings go to `{root}/{userId:N}/…`, the full GUID. Existing files stay where they are, and the purge deletes by the stored paths.

## 4. API / backend
- **New SharedContracts events:**
  - `UserDataPurgeRequested(UserId, RequestedAt)`.
  - `UserDataPurged(UserId, Service, int RowsDeleted, int FilesDeleted)`.
- **Identity:**
  - Add MassTransit through `AddYourInterviewMessaging` (the existing extension), plus the packages in the csproj.
  - **`DELETE /api/auth/me {password? , confirmEmail?}`:**
    - Password users must re-enter their password. Google-only users type their email.
    - Sets PendingDeletion with `DeletionScheduledFor = now + 30d`, rotates the stamp, revokes all refresh tokens, writes the audit entry `auth.account.deletion_requested`, and sends the `account-deletion-scheduled` email.
    - Returns 202.
  - **Login during the grace period:** returns 409 `auth.pendingDeletion` with the scheduled date.
  - **`POST /api/auth/restore {email,password,turnstileToken}`:** clears the deletion (Google users get a restore button after the Google callback instead) and returns tokens.
  - **Admin delete** goes through the same command, with `RequestedBy = admin` and the audit entry `admin.user.deletion_scheduled`. The block on deleting yourself or the last admin stays.
  - **`AccountPurgeService : BackgroundService`** (hourly):
    1. Finds users whose `DeletionScheduledFor <= now`.
    2. Sets status Purging and seeds `user_purge_status` rows for 7 services: jobs, interviews, knowledge, assessment, analytics, aigateway, worker.
    3. Publishes `UserDataPurgeRequested`.
  - **Consumer of `UserDataPurged`:** marks the service's row confirmed. Once all are confirmed it hard-deletes the user row and its cascades, and anonymises their `audit_logs` (Detail email becomes `deleted-user-{id:N}`; ActorUserId is kept as a GUID). It then sends the `account-deleted` email to the captured address.
  - **Retries:** any service not confirmed within 24 hours gets the event again (idempotent), up to 7 times. After that, the failure shows in the Admin stats.
- **Each service** gets a `UserDataPurgeConsumer`:
  - Uses `IgnoreQueryFilters()` and bulk deletes with `ExecuteDeleteAsync` inside a transaction.
  - Deletes files by their stored paths, and the user folder if it exists. Assessment also deletes TTS cache files.
  - Then publishes `UserDataPurged`.
  - Idempotent: if nothing is left, it confirms with zero counts.
  - **Worker:** deletes scratch folders for the user's entry ids. The entry ids come with the event from Interviews' purge, through an `InterviewEntriesPurged(UserId, EntryIds)` event published before Interviews confirms.

## 5. UI
- **Settings → Profile** (`web/src/app/features/profile/`): a "Delete account" danger zone.
  - The dialog explains the 30-day grace period and what is deleted.
  - It asks for the password or the email.
  - On success it signs out and shows a confirmation page.
- **Login:** on `auth.pendingDeletion`, show "Your account is scheduled for deletion on {date}" with a Restore button.
- **Admin:** the user-delete confirm text changes to "scheduled in 30 days". The user list shows a PendingDeletion badge, and admins get an "Undo deletion" action.
- **i18n:** `account.delete.*`, `auth.pendingDeletion.*`.

## 6. Integration
- **Compose:** Identity needs RabbitMQ env (it already gets the shared anchor).
- **Accepted risk:** the `sst` claim is not validated by services. Access tokens live 30 minutes and refresh tokens are revoked, so a deleted user's session expires within 30 minutes. Record this in the privacy page (S26) if needed.

## 7. Libraries and assets
- No new packages. MassTransit and `MassTransit.RabbitMQ` are added to the Identity csproj, both already in central package management.
- Email templates: `account-deletion-scheduled` and `account-deleted`.

## 8. Tests
- **Identity.Tests:**
  - Request deletion: tokens are revoked, login returns 409, restore works.
  - The purge service sends the event when due.
  - The account is hard-deleted only after all confirmations, after which the email can be registered again.
  - Audit entries are anonymised.
- **Per-service consumer tests** (Jobs, Interviews, Knowledge, Assessment, Analytics, AiGateway):
  - Seed two users, purge one, and assert that every one of their tables is empty and the other user's rows are untouched.
  - Assert files are deleted. Use a temp directory as the storage root.
  - Assert idempotent re-delivery.
- **Worker.Tests:** scratch folders are deleted.
- **Playwright `s08-delete-restore.spec.ts`:** delete the account, log in to see the pending notice, restore, and the data is still there.

## 9. Done when
- [ ] Self-service deletion with a 30-day grace period and restore works from the UI.
- [ ] Admin delete uses the same path. Refresh tokens are revoked immediately.
- [ ] Every service purges its rows and files on the event and confirms. Identity hard-deletes the user afterwards.
- [ ] The email can be registered again after the purge. Audit entries are anonymised.
- [ ] New Assessment recordings use full-GUID user folders.
- [ ] All consumer tests and the E2E are green.

## 10. Risks and open items
- **Shared folders:** files on `UserStorageSetting.RootPath` (a user-chosen host folder) are deleted too. State this clearly in the deletion dialog.
- **Purge failures:** a failing service blocks the hard delete. Admin stats surface it, and there is a manual "retry purge" admin action.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #50, `131f5dd0`, stacked on #42; sweeper race fix PR #66, `9add8651`, 2026-12-11).
- Admin delete uses the same 30-day grace path. Login during the grace period returns 409 `auth.pendingDeletion`. Restore is `POST /api/auth/restore`.
- The hourly `AccountPurgeSweeper` seeds 7 services in `user_purge_status` and broadcasts `UserDataPurgeRequested`, with retry after 24h, max 8 attempts. Identity hard-deletes only after all 7 confirm.
- Interviews also publishes `InterviewEntriesPurged` for Worker scratch cleanup.
- Assessment recordings use full-GUID user folders. Existing files are untouched.
- PR #66: the sweep is safe under concurrent runs.
- Known gap: the cross-service confirmation chain is covered by consumer tests only, not live (`evidence/S08-live.md`).
