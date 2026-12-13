# S20: Weak-question suggestions

Priority **P2**. Depends on S03 (LLM key resolution) and S19 (categories).

## 1. Goal and decisions implemented
- **M7 auto-suggest.** After a recording is analysed, questions the user answered weakly appear in Tech Stack as suggestions. The user accepts or dismisses each one.
- **Where the scores come from.** If the user has an LLM key, the AI per-question review runs automatically after analysis. A question is suggested when relevance, depth or expression is below 60.
  - Expression maps to the Structure dimension.
  - Only technical questions count. Speaking weaknesses go to Practice, not here.
- **Manual Q&A import stays.**

## 2. Current state
- **No per-question scores from the Worker.** It posts entry-level scores with `questions: []` (`src/Analysis.Worker/Consumers/InterviewAnalysisConsumer.cs:238-286`, `:260`).
- **Where per-question scores do exist.** Relevance, depth, expression and pronunciation live only in `InterviewQuestion.ReviewJson` (`InterviewAggregates.cs:895-903`). They are written by the question and round review AI endpoints (`InterviewsController.cs:615-641`).
- **How questions get created.** Questions come from `rounds/{id}/questions/extract`, a round-card action.
- **A dead event.** `InterviewKnowledgeExtractionRequested(InterviewEntryId, CompanyId, OverallScore)` (`IntegrationEvents.cs:136`) is published on `InterviewAnalysisAppliedDomainEvent` (`InterviewsIntegrationEventPublisher.cs:59-67`), but nothing consumes it.
- **Existing dedupe to reuse.** Knowledge's import dedupe is `KnowledgeFingerprint(topic,title)` (`KnowledgeDedupHandlers.cs:21`, `:215-305`), and `LinkToInterview` sets the source (`KnowledgeAggregate.cs:379-390`).

## 3. Model / DB
- **Interviews migration `S20_AutoReviewJobs`.** Add table `question_review_jobs`:
  - Columns: Id, UserId, EntryId, RoundId, Status, Attempts, NextAttemptAt, LastError, CreatedAt.
  - It reuses the `AnalysisJobDispatcher` ledger pattern, so per-question LLM calls are retried and rate-paced.
- **Knowledge migration `S20_KnowledgeSuggestions`.** Add table `knowledge_suggestions`:
  - Columns: Id, UserId, Fingerprint, QuestionText, SuggestedAnswer, CategoryName, SourceJson ({company, roundNo, roundStage, date, entryId, roundId, applicationId}), ScoresJson ({relevance, depth, expression}), Status (Pending, Accepted, Dismissed), MatchedItemId (nullable), CreatedAt, DecidedAt.
  - Unique index on (UserId, Fingerprint, SourceJson->>roundId) so the same question from the same round isn't suggested twice.

## 4. API / backend
- **Interviews, after `ApplyAnalysis`.**
  - Check whether the user has an LLM key: `IAiGatewayClient.GetCredentialStatus("llm")` (a status endpoint added alongside S03's).
  - If they do, enqueue a review job for the round.
- **The job:**
  1. If the round has no questions, run the existing extract handler on the transcript.
  2. Run the existing per-question review handler with purpose `question-review-auto`.
  3. Select technical questions where any of relevance, depth or expression is below 60.
  4. Publish **`WeakQuestionsIdentified(UserId, EntryId, RoundId, Company, RoundNo, RoundStage, Date, ApplicationId, Questions[{Text, SuggestedAnswer, Relevance, Depth, Expression, Type}])`**.
- **Retire the dead event.** Delete `InterviewKnowledgeExtractionRequested` from the contracts and from its publisher.
- **Knowledge consumer.**
  - Computes the fingerprint. If a card already matches, it sets `MatchedItemId`.
  - Stores a Pending suggestion. It's idempotent on the unique key.
- **Knowledge endpoints:**
  - `GET /api/knowledge/suggestions?status=pending` returns the list with a count.
  - `POST /api/knowledge/suggestions/{id}/accept {categoryId?, answer?}`:
    - If `MatchedItemId` is set, it adds the source to that card (S19's multi-source) and sets NeedsReview.
    - Otherwise it creates a card with a source tag in the company · round · date format, using S12's `formatSourceTag` rules on the backend.
  - `POST /api/knowledge/suggestions/{id}/dismiss`.
  - `POST /api/knowledge/suggestions/accept-all`.

## 5. UI
- **Tech Stack header.** A "Suggestions (n)" button with a badge opens a drawer listing each suggestion. Each one shows:
  - the question and its source
  - the three scores
  - the suggested answer, collapsed
  - Accept (with a category picker, defaulting to the matched card's category or Uncategorized), Dismiss and "Accept all"
- **Playbook round card.** After analysis, a toast: "3 questions suggested for Tech Stack" with a link.
- **No LLM key.** The suggestions area shows a hint: "Add an AI key to get automatic suggestions".
- **i18n.** `ts.suggestions.*`.

## 6. Integration
- New contract `WeakQuestionsIdentified`. Remove `InterviewKnowledgeExtractionRequested`.
- LLM usage is logged in AiGateway `call_logs` with purpose `question-review-auto`, so the cost is visible.

## 7. Libraries and assets
None.

## 8. Tests
- **Interviews.Tests**
  - Without a key, no job is enqueued.
  - With a key, the job calls extract, then review (with a stubbed `IAiGatewayClient`), and publishes only weak technical questions.
  - Retries and backoff work.
  - Each question is published only once per round.
- **Knowledge.Tests**
  - The consumer stores a suggestion, links it to an existing card on a fingerprint match, and is idempotent.
  - Accept on a matched card adds a source, and accept on a new question creates a card.
  - Dismiss and accept-all work.
- **Playwright** `s20-suggestions.spec.ts`: seed suggestions through the API, open the drawer, accept one and dismiss one, and check the counts and that the card exists.

## 9. Done when
- [ ] Auto extract and review run after analysis when the user has an LLM key.
- [ ] Weak technical questions, scoring below 60 on relevance, depth or expression, reach Tech Stack as suggestions.
- [ ] Accept, dismiss and accept-all work. Accepting into an existing card adds a source.
- [ ] The dead extraction event is removed.
- [ ] Tests and E2E are green.

## 10. Risks and open items
- **LLM cost.** The user pays for one LLM call per question, using their own key. The toast and suggestions page should state that auto-review runs. Consider adding a settings toggle later.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #55, `cfc52383`, 2026-12-11).
- The auto review needs an LLM key. It runs one job per round. Technical categories are Technical, SystemDesign and HonestyBoundary. Review scores (0-10) are multiplied by 10 for the 0-100 threshold.
- The service-side LLM call goes through a new AiGateway endpoint `POST /api/ai/internal/complete` (service token).
- The key check uses `GetCredentialAsync("llm").HasKey`. No separate status endpoint was added.
- The dead `InterviewKnowledgeExtractionRequested` event is retired.
- Playbook round-card toast: implemented in `9a1717b6` (`features/playbook/redesign/round/round-card.component.ts`, helpers in `suggestion-toast.helpers.ts`, 7 Jest cases, zh/en/fr keys `pb.v2.sugg.*`). It checks on card load and on child change, dedupes ids in localStorage, and is not covered by E2E.
- The E2E spec is route-mocked and was not run live. Live E2E is still open.
- Open: PR #61 (lost-lease test determinism) is still open.
