# S23: Mock honest scoring and spoken answers

Priority **P1**. Depends on S03 (user Speech key) and S21 (`MockAnswerScored` event).

## 1. Goal and decisions implemented
- **Two ways to answer (M9).** The user can speak or type a mock answer.
- **Spoken answers:**
  - Speaking dimensions are scored by the same Speech + rule pipeline as real interviews.
  - Content dimensions are scored by the LLM.
- **Typed answers:** get content dimensions only. Speaking dimensions are left empty, never guessed.
- **Old data (assumption):** typed-answer pronunciation and fluency scores already stored are cleared to null.

## 2. Current state
- **Data model** (`src/Services.Assessment/Domain/AssessmentAggregates.cs`):
  - `MockQuestion` (`:330-381`) has `AnswerText`, `AnswerAudioPath`, `AnswerDurationSeconds`, `AnswerTranscriptJson`, and `Scores` as six `DimensionScores` (`:60-86`, ints).
- **Answer endpoint:** `POST sessions/{id}/questions/{qid}/answer` (`AssessmentController.cs:158`), body `AnswerBody` (`:905-908`), handler `AssessmentHandlers.cs:404-427`.
  - The frontend always sends text and null audio (`web/src/app/features/mock/mock-session.component.ts:310-312`).
- **Scoring prompt** (`MockAiOrchestration.cs:154-166`): asks the LLM for all six dimensions, including pronunciation and fluency, from text alone.
- **Speech scoring code to share** (Worker only today):
  - `src/Analysis.Worker/Analysis/DiagnoseStage.cs` (`Score(SpeechMetrics)` at `:100-160`)
  - `SpeechMetricsCalculator.cs`
  - `AzureSpeechClient.cs`
- **Assessment audio:** uses Azure for pronunciation assessment with reference text (`PronunciationAssessor.cs`). It stores audio through `IAudioStore` (`Infrastructure/Storage/IAudioStore.cs`).
- **Frontend recorder:** `RecorderService` shadow API (`web/src/app/core/recorder/recorder.service.ts:1255-1373`) gives `startShadowRecording()`, which resolves to `{blob, durationMs}`, plus stop and cancel. It cannot run while a practice take is recording.

## 3. Model / DB
- **Nullable scores.** `DimensionScores` fields become `int?`.
- **Assessment migration `S23_NullableMockScoresAndAnswerMode`:**
  - Alters the columns to nullable.
  - Adds `mock_questions.AnswerMode` (`text` | `voice`, default `text`).
  - Data step: for rows where `AnswerAudioPath IS NULL`, sets Pronunciation, Fluency and SentenceIntegrity to NULL. Records the affected row count.
  - Recomputes `OverallScore` on affected questions and sessions from the dimensions that remain.

## 4. API / backend
- **Shared speech code.** Move `SpeechMetrics`, `SpeechMetricsCalculator`, `DiagnoseStage.Score` and `AzureSpeechClient` (now per-call credentials, see S04) into `src/BuildingBlocks/Speech/`. The Worker and Assessment both reference it. Worker behaviour must not change: its tests stay green.
- **Answer endpoint.** `POST …/answer` also accepts `multipart/form-data` with an `audio` file (webm or ogg, max 25 MB, 5 minutes) plus `version`.
  - Store the audio with `IAudioStore`, using the full-GUID user folder from S08.
  - Resolve the user's Speech credential through AiGateway (S03). If there is none, return 409 `speech.notConfigured`.
  - Transcribe with `AzureSpeechClient`, then compute metrics and `Score()` to get pronunciation, fluency and sentence integrity.
  - Save the transcript to `AnswerTranscriptJson` and the text to `AnswerText`, and set `AnswerMode = voice`.
- **Content scoring.** The `score-ai` prompt now asks **only** for structure, technical depth and relevance, plus the comment and recommended answer. The speaking dimensions come from the rules for voice answers and stay null for text answers.
- **Overall score.** The mean of the non-null dimensions.
- **Events.** Publish `MockAnswerScored` (S21) with `AnswerMode`.

## 5. UI
- **Answer mode toggle.** `mock-session.component`: a "Speak / Type" toggle for each question (default Speak when a Speech key exists, otherwise Type with a hint).
- **Speak mode:**
  - A record button using `RecorderService.startShadowRecording()`.
  - Live timer and waveform (reuse `liveWave`).
  - Stop, then upload as multipart, then show the transcript and run `score-ai`.
- **Results.** Null dimensions show "—" with a tooltip: "Not measured for typed answers".
- **Types.** Remove the local DTO re-declaration (`mock-session.component.ts:24`) in favour of the shared corrected types in `api.models.ts`. The full API merge is S28.
- **i18n.** `mock.answerMode.*`, `mock.notMeasured`.

## 6. Integration
- Uses the user's Speech key through AiGateway, so it depends on S03 and S04.

## 7. Libraries and assets
- No new packages.

## 8. Tests
- **BuildingBlocks.Tests:** move the scoring tests over from the Worker (`Score` thresholds) unchanged.
- **Worker.Tests:** stay green after the move.
- **Assessment.Tests:**
  - A text answer's scores have null speech dimensions.
  - The prompt contains only the content dimensions.
  - A voice answer with a stubbed Azure handler gets speech dimensions from the rules and content from the stubbed LLM.
  - No Speech key returns 409.
  - The migration nulls old text speech scores and recomputes the overall score.
- **Playwright** `s23-mock-voice.spec.ts`:
  - Type an answer, score it, and check that pronunciation shows "—".
  - Voice path: use Chromium's fake media device (`--use-fake-device-for-media-stream`), mock the network for answer upload and score, and check that the speech dimensions show.

## 9. Done when
- [ ] Speech scoring code is shared in BuildingBlocks; Worker results are unchanged.
- [ ] Mock voice answers are transcribed with the user's key and scored by rules (speech) and the LLM (content).
- [ ] Typed answers have null speaking dimensions; old guesses are cleared.
- [ ] The UI shows the Speak/Type toggle and "—" for unmeasured dimensions.
- [ ] Tests are green.

## 10. Risks and open items
- **Upload format.** Azure STT REST needs WAV or OGG/Opus. Browser MediaRecorder produces webm/opus in Chromium. Either record ogg where the browser supports it or transcode on the server.
  - Decision: request `audio/ogg;codecs=opus`, and fall back to webm transcoded with ffmpeg in the Assessment container.
  - Check whether the Worker image already ships ffmpeg; if so, reuse that Dockerfile stage.
