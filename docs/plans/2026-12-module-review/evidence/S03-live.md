# S03 live check: encrypted credential vault

> Date: 2026-12-10. Branch `feature/s03-credential-vault`. Stack: **TEST stack only** (`docker compose -p yi-test`, test DB `127.0.0.1:5434`, gateway `127.0.0.1:5210`).
> The real stack (5432 DB, gateway 5200) was not touched. No real provider was called: the LLM and Azure STS endpoints were local stubs that accept only fake test keys.
> No key value appears in this file. Masked values and boolean comparisons only.

## Setup

- Migration `S03_SpeechSettingsAndEncryption` applied to the test DB with `dotnet ef database update` (connection string pinned to 5434). It created `aigateway.speech_settings`.
- Local stubs on 127.0.0.1: LLM stub on `:8765` (OpenAI-compatible `/v1/chat/completions`, accepts one fake key) and STS stub on `:8766` (`/sts/v1.0/issueToken`, accepts one fake key). The AiGateway probe was pointed at the STS stub via `AzureSpeech__StsBaseUrl`.
- Test services started with `docker compose -p yi-test --env-file <local .env> -f docker-compose.yml -f docker-compose.test.yml -f <scratch overlay> up -d --no-deps identity aigateway gateway rabbitmq`. The scratch overlay moved the gateway to `127.0.0.1:5210` (5200 belongs to the real stack) and set `Seed__CreateDemoData=true` for identity.
- The local `.env` (gitignored) got `Credentials__MasterKey`, generated with `openssl rand -base64 32`. The value is not recorded here.
- Test accounts on the test DB: the demo user (`PowerUser`), and a Service-role account `service.s03-live@your-interview.local` created through the admin API. The identity password rule rejected the random `SERVICE_ACCOUNT_PASSWORD` from `.env`, so the check used a dedicated throwaway test password.

## Run (final)

Script: `s03_live.sh` (scratchpad). Output:

```
## 0. stack health
gateway api route probe: 200
## 1. admin login (test DB admin)
status=200
admin token: obtained
## 2. service account with Service role, created via admin API
create status=409 (201 created, 409 already exists)
service login status=200
service token: obtained
## 3. demo user (PowerUser, holds settings.write) login
demo login status=200
## 4. save LLM key through the settings API (save probes the local LLM stub)
PUT /api/ai/settings status=200
  response: maskedKey=sk-••••••0001 configured=True
GET /api/ai/settings status=200
  read-back: maskedKey=sk-••••••0001 configured=True
raw column aigateway.ai_settings.ApiKey for demo user:
prefix=v1: len=75 contains_plaintext=false
## 5. speech: a candidate rejected by the Azure STS stub is NOT stored
DELETE speech settings (reset to unconfigured) status=204 (expect 204)
  speech rows for demo user after delete: 0
PUT wrong speech key status=502 (expect 502, code Speech.CredentialRejected)
  code=Speech.CredentialRejected
  speech rows for demo user after rejection: 0
## 6. speech: valid key saved, stored encrypted, returned masked
PUT valid speech key status=200
  response: maskedKey=spee••••••••cdef hasKey=True source=database
GET speech status=200
  read-back: maskedKey=spee••••••••cdef hasKey=True
raw column aigateway.speech_settings.KeyCipher for demo user:
prefix=v1: len=83 contains_plaintext=false
## 7. internal credential endpoint: service-only, never reachable through the gateway
through gateway, demo user token: status=404 (expect 404)
through gateway, no token: status=404 (expect 404)
direct to aigateway, inside the test network:
  demo user token -> status=403 (expect 403)
  no token -> status=401 (expect 401)
  service token (Service role) -> status=200 (expect 200)
  kind: speech | hasKey: True | region: canadacentral
  decrypted key equals the value saved via settings (boolean only): True
## done
```

## Re-encryption job (flag `Credentials__ReencryptOnStartup`), test DB only

1. Planted a legacy plaintext LLM key in `aigateway.ai_settings` (test DB only). Prefix before: `sk-`.
2. Started AiGateway with the flag `true`. Log: `凭据静态加密迁移完成:LLM 1 行,搜索 0 行,语音 0 行`. Prefix after: `v1:`, and the Service-role internal call still returns the matching decrypted key (boolean check).
3. Restarted with the flag still `true`. Log: `LLM 0 行,搜索 0 行,语音 0 行`, so the job is idempotent.
4. Recreated the container with the flag `false`. The container environment shows `false`, and no migration line is logged on startup.

## Not verified here

- Browser/UI screenshot: not taken. The masked UI state was verified through the same API the settings page calls (`GET /api/ai/settings`, `GET /api/ai/speech/settings`).
- A real Azure Speech key and a real LLM key: not used (BLOCKED-EXTERNAL, see the report). The stubs prove the probe and rejection paths, not provider behaviour.
- Real DB (5432): no migration and no re-encryption run. The real-DB run needs a `pg_dump` (`scripts/backup-real-db.sh`) and Forrest's OK (runbook §4).

## Cleanup

Test services (`identity`, `aigateway`, `gateway`, `rabbitmq`) stopped after the check. Test DB data (demo and Service-role test accounts) left in place on the test DB only.
