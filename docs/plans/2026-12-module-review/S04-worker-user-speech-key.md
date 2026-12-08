# S04: Recording analysis uses the user's Speech key

Priority **P0**. Depends on S03.

## 1. Goal and decisions implemented
- M6: the Worker uses each user's own Speech key. Recording analysis is disabled, with a prompt, when the user has none.
- Scoring stays rule-based (`DiagnoseStage`). That is unchanged here.

## 2. Current state
- **One global key:** `AzureSpeechClient` (`src/Analysis.Worker/Analysis/AzureSpeechClient.cs:34-46`) reads `AzureSpeech:Key`, then `AZURE_SPEECH_KEY`, otherwise throws. It is constructed once.
- **The consumer knows the owner:** `InterviewAnalysisRequestedConsumer` (`src/Analysis.Worker/Consumers/InterviewAnalysisConsumer.cs:23-97`) gets the owner from the message `UserId` (`:31-33`).
- **Service login:** the Worker logs in as the service account through `ServiceTokenProvider.cs:35-37`.
- **Compose** sets `AzureSpeech__Key/Region` on analysis-worker (`docker-compose.yml:342-357`).
- **Interviews always queues a job.** Analysis is requested via `POST {id}/analyze` and `transcription/start`, and `AnalysisJobDispatcher` publishes `InterviewAnalysisRequested` without checking whether the user has a key.

## 3. Model / DB
- No new tables.
- `AnalysisJob` failure reason gets a structured code `speech.notConfigured`. Check the `AnalysisJob` entity in `InterviewsDbContext.cs:303` for an existing reason column and reuse it.

## 4. API / backend
- **`AzureSpeechClient` becomes per-call:** `TranscribeAsync(audio, SpeechCredential cred, ct)`.
  - Add a `SpeechCredentialResolver` in the Worker that uses `IAiGatewayClient.GetCredentialAsync("speech", userId)` from S03.
  - Cache per user for 5 minutes.
- **Consumer:**
  - Resolve the credential before the pipeline runs.
  - If there is none, POST the existing failure callback (`/api/interviews/{id}/analysis/failure?ownerUserId=`) with code `speech.notConfigured` and stop. No retry.
- **Text-only (transcript) analyses** need no Speech key. Skip the check for them (the transcript-seed path is at `:158-230`).
- **Interviews pre-check:** before queuing an analysis that needs audio transcription, call `GET /api/ai/speech/status` (new, returns `{configured: bool}`, any authenticated user). If the key is missing, return 409 ProblemDetails with code `speech.notConfigured`.
- **Remove** the `AzureSpeech:Key` requirement from Worker startup and delete the throw.

## 5. UI
- **Playbook** (round record tab, intake recording upload): on 409 or a failure code `speech.notConfigured`, show an inline notice "Add your Azure Speech key in Settings → AI to analyse recordings" with a link to `/settings/ai`.
- **Transcripts** pasted as text keep working.
- **i18n keys:** `pb.v2.speechNotConfigured` and `pb.v2.goToAiSettings`, in zh, en and fr.

## 6. Integration
- **Compose:** remove `AzureSpeech__Key` from analysis-worker. Keep `AzureSpeech__Region` only as a default region hint, or remove it if the user setting always carries the region.
- **`.env.example`:** drop `AZURE_SPEECH_KEY` and note that keys are now per-user.

## 7. Libraries and assets
None.

## 8. Tests
- **Analysis.Worker.Tests:**
  - With no credential: the failure callback is posted with `speech.notConfigured`, and the pipeline is not run. Use a stubbed `IAiGatewayClient` and an HTTP handler.
  - With a credential: the key is passed to `AzureSpeechClient`. Use a fake handler that asserts the `Ocp-Apim-Subscription-Key` header equals the user's key.
  - Transcript-only analysis without a key still succeeds.
- **Interviews.Tests:** analyze with audio and no key returns 409 with the code (stub the AiGateway status call).
- **E2E:** the existing OCR and playbook specs stay green. Add a case where uploading a recording with no Speech key shows the notice. Mock with `page.route`.

## 9. Done when
- [ ] The Worker uses the user's key and never a global one.
- [ ] A missing key gives a clear failure code and an inline UI notice with a link.
- [ ] Interviews returns 409 before queuing when audio analysis has no key.
- [ ] Transcript-only analysis is unaffected.
- [ ] `AzureSpeech__Key` is removed from the compose worker and `.env.example`.
- [ ] Worker and Interviews tests are green.

## 10. Risks and open items
- Forrest's own existing analyses relied on the global key. Forrest must enter his key in Settings before the next recording. Put this in the release note.
