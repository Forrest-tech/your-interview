# S03: Encrypted credential vault

Priority **P0**. Depends on S02. Unblocks S04, S20 and S23.

## 1. Goal and decisions implemented
- Every user key is encrypted at rest (M2 key safety).
- All keys live in one store, AiGateway, including the Speech key (M2).
- Admins never see keys (M1 privacy, enforced in S09).
- Keys are bring-your-own; there are no platform keys.

## 2. Current state
- **`AiSetting.ApiKey`** (`src/Services.AiGateway/Domain/AiSetting.cs:39-64`): stored as plaintext `text`. Primary key is UserId.
- **`PrepSourceSetting.SearchApiKey`** (`src/Services.AiGateway/Domain/PrepSourceSetting.cs:50-60`): plaintext. A null update keeps the existing key.
- **`SpeechSetting`** (`src/Services.Assessment/Domain/PracticeMaterials.cs:474`): Key (plaintext), Region and Endpoint, in table `assessment.speech_settings` (`AssessmentDbContext.cs:222`).
- **Masking:** `AiHandlers.cs:81-87` (first 3 + `••••••` + last 4), `:377`, and `PracticeSettingsHandlers.cs:43,52`.
- **Key resolution:**
  - `AiKeyProvider` (`src/Services.AiGateway/Infrastructure/Storage/AiKeyProvider.cs:42-85`): DB, then env, then appsettings.
  - `SpeechKeyProvider` (`src/Services.Assessment/Infrastructure/Storage/SpeechKeyProvider.cs:39-89`): DB, then `AZURE_SPEECH_KEY`, then config. Used by `PronunciationAssessor.cs:91,108,202` and `SpeechSynthesizer.cs:589,667`.
- **Frontend:** AI and Speech settings live in `web/src/app/core/api/practice-api.service.ts:590-670`. The page is `features/ai-setting/ai-setting.component.ts`.
- There is no DataProtection or encryption anywhere in `src/`.

## 3. Model / DB
- **`BuildingBlocks/Security/CredentialCipher.cs`** (new):
  - AES-256-GCM with a 12-byte random nonce and a 16-byte tag.
  - Output format: `v1:` + base64(nonce‖cipher‖tag).
  - The key comes from `Credentials:MasterKey` (base64, 32 bytes). Startup fails fast if it is missing, except under `Credentials:AllowDevKey=true` in Development, which derives a fixed dev key and logs a warning.
  - `Decrypt` accepts `v1:`. A value without a prefix is treated as legacy plaintext.
  - Keep a keyring dictionary from version to key so the master key can be rotated later.
- **AiGateway migration `S03_SpeechSettingsAndEncryption`:**
  - Create table `aigateway.speech_settings` (UserId PK, KeyCipher, Region, Endpoint, UpdatedAt).
  - Run SQL `INSERT … SELECT` from `assessment.speech_settings`. Both schemas are in the same DB, so this is a one-time copy. The rows are still plaintext and get encrypted at startup.
- **Hosted service `CredentialReencryptionService`** (AiGateway): on startup it re-encrypts every row whose key column lacks the `v1:` prefix in `ai_settings`, `prep_source_settings` and `speech_settings`. It is idempotent and logs counts only.
- **Assessment:** a later migration drops `assessment.speech_settings`, after one release once AiGateway confirms the copy. Record the drop in this slice as step 2.

## 4. API / backend
- **AiGateway, new SpeechSettings endpoints** (`[Authorize(Policy=SettingsWrite)]` for writes):
  - `GET /api/ai/speech/settings` (masked).
  - `PUT /api/ai/speech/settings`, with a live test via Azure token issuance at `https://{region}.api.cognitive.microsoft.com/sts/v1.0/issueToken`. This reuses Assessment's existing test logic, which moves into AiGateway.
  - `DELETE /api/ai/speech/settings`.
  - `POST /api/ai/speech/test-credential`.
- **Internal credential endpoint:** `GET /api/ai/internal/credentials/{kind}?ownerUserId=`, where kind is `llm`, `speech` or `search`.
  - Requires a new permission `ai.credentials.resolve`, granted only to the `Service` role.
  - Returns the decrypted key and its parameters.
  - Never exposed through the gateway: the gateway returns 404 for `/api/ai/internal/**` (an explicit deny route). Services call AiGateway directly on its internal address.
- **`IAiGatewayClient`** (`src/BuildingBlocks/Ai/AiGatewayClient.cs`): add `GetCredentialAsync(kind, ownerUserId)`, authenticated with the service token. Reuse the `ServiceTokenProvider` pattern from `src/Analysis.Worker/Consumers/ServiceTokenProvider.cs`, moved into BuildingBlocks as `ServiceAccountTokenProvider`.
- **Assessment `SpeechKeyProvider`:** resolve through `IAiGatewayClient.GetCredentialAsync("speech", userId)`. Cache in memory per user for 5 minutes; changes in AiGateway invalidate through the TTL. Remove the env/config fallback, except when `Speech:AllowEnvFallback=true` in Development.
- **AiGateway handlers:** encrypt on save and decrypt in `AiKeyProvider`. Masking runs on the decrypted value.
- **Remove** Assessment's `speech/settings` and `test-credential` endpoints after the frontend moves. Return 410 for one release with ProblemDetails `code = moved`.

## 5. UI
- **`core/api/ai-api.service.ts`:** gets `getAiSettings`, `saveAiSettings`, `deleteAiSettings`, `listAiProviders`, `testAiCredential`, the prep-source methods and the new `getSpeechSettings`, `saveSpeechSettings`, `deleteSpeechSettings` and `testSpeechCredential`.
- **`practice-api.service.ts`:** keep only practice methods. S28 finishes the wider split.
- **`ai-setting.component.ts`:** switch to `AiApiService`. Same cards and the same UX. The local flag `azure_speech_configured` is now derived from the GET response.

## 6. Integration
- **Env:** `.env.example` and compose add `Credentials__MasterKey` to aigateway only. Generate it with `openssl rand -base64 32`.
- **Backup:** losing the master key makes every stored key unreadable. Document the backup procedure in `README-本地运行Mac.md`.
- **Service account:** the Service role (`Permissions.cs:60-67`) gains `ai.credentials.resolve`. Assessment and Worker use the service account (`ServiceAccount__Email` / `ServiceAccount__Password`), so add those env vars to assessment in compose.

## 7. Libraries and assets
- BCL `System.Security.Cryptography.AesGcm` only. No new NuGet packages.

## 8. Tests
- **BuildingBlocks.Tests `CredentialCipherTests`:**
  - Round-trip.
  - Tamper with the tag → throws.
  - Wrong key → throws.
  - Legacy plaintext passthrough.
  - Missing key → startup exception.
- **AiGateway.Tests:**
  - Save, then the raw DB column starts with `v1:` and the GET is masked.
  - The re-encryption service converts seeded plaintext rows.
  - Speech settings CRUD.
  - Internal endpoint: 403 for the User role, 200 for the Service role, and 404 through the gateway (Gateway.Tests).
- **Assessment.Tests:** `SpeechKeyProvider` with a stubbed `IAiGatewayClient` returns the key, and returns null when none exists. Pronunciation then fails with `speech.notConfigured`.
- **E2E:** extend the settings spec. Save AI and Speech settings with mocked provider tests, reload, and check that the values are masked.

## 9. Done when
- [ ] `CredentialCipher` is in BuildingBlocks with tests.
- [ ] All LLM, search and Speech keys are encrypted at rest, and existing rows are re-encrypted.
- [ ] Speech settings live in AiGateway. The Assessment table is copied and its old endpoints return 410.
- [ ] The internal credential endpoint is Service-only and unreachable through the gateway.
- [ ] Assessment resolves the Speech key through AiGateway.
- [ ] The frontend uses `AiApiService` for all key settings.
- [ ] The master key backup procedure is documented.

## 10. Risks and open items
- Cross-schema copy SQL runs only on databases where both schemas exist. Guard it with `IF EXISTS`.
- Practice pronunciation now depends on AiGateway being available. Add a health check and a clear error.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #41, `e96e65cd`, 2026-12-11). These record what was built. The intent above is unchanged.
- The Gateway returns 404 for `/api/ai/internal/**`.
- The one-time re-encryption job and the S03 structure migration are behind default-off flags (`Credentials:ReencryptOnStartup`, `Migrations:S03SpeechEnabled`). Runbook: `runbooks/credential-master-key.md`.
- `Credentials__MasterKey` is a plain passthrough from `.env`. AiGateway fails at startup if it is missing.
- Not done here: the real-DB (5432) migration, the speech copy and re-encryption (need Forrest's pg_dump and approval). Dropping the Assessment speech table is deferred to the next release.
- Live evidence: `evidence/S03-live.md`. Real Azure Speech and LLM keys were not used.
