# S29: Localised backend messages

Priority **P2**. Depends on S28. Delivered in sub-steps, one per service.

## 1. Goal and decisions implemented
- **M0 cleanup (b):** every user-facing backend message follows the user's language: zh, en or fr.

## 2. Current state
- **Error factories** (`src/BuildingBlocks/Results/Result.cs:43-49`). `Error.Validation(code, description)` and the other factories take Chinese descriptions.
- **ProblemDetails mapping** (`src/BuildingBlocks/Web/ResultExtensions.cs:13-31`). It puts the Chinese text in `detail` and adds `code` and `traceId`.
- **FluentValidation messages** go out raw (`ServiceDefaults.cs:348-359`).
- **No localisation handling.** Nothing reads `Accept-Language` or uses `RequestLocalization`.
  - Exceptions: `suggest?lang=` (`AssessmentHandlers.cs:605`), and Jobs `MessageCodes` plus Analytics insight codes, which the frontend localises (`web/src/app/core/i18n/localized-messages.helpers.ts`).
- **Frontend error display.** `ApiClient.rethrow` (`web/src/app/core/api/api-client.ts:133-187`) shows `detail`, so EN and FR users see Chinese.
- **CJK string literals per service** (includes logs and prompts that should stay):

  | Service | Literals |
  |---|---|
  | Identity | 122 |
  | Jobs | 347 |
  | Interviews | 452 |
  | Knowledge | 115 |
  | Assessment | 463 |
  | Analytics | 52 |
  | AiGateway | 51 |

## 3. Model / DB
None.

## 4. API / backend
- **Shared setup in `BuildingBlocks/Localization/` (amended 2026-12-11, see §11):**
  - Language is parsed from `Accept-Language` (supported `en`, `zh-CN`, `fr`, default `en`) and stored per request in an `AsyncLocal`. `RequestLocalizationOptions` and `Microsoft.Extensions.Localization` are **not** used, because the containers run invariant globalization.
  - Compiled `.resx` catalogs are read directly: `Messages.resx` (en), `Messages.zh-CN.resx` and `Messages.fr.resx` in BuildingBlocks, plus one set per service for service-specific keys. Each is embedded with `WithCulture=false` and a fixed `LogicalName`.
- **Error contract:**
  - Factories take a **message key** and optional args, for example `Error.NotFound("entry")` → key `common.notFound` with arg `{what}`.
  - `ToProblemDetails` resolves `detail` in the request culture and keeps `code` stable.
- **Validation:** set FluentValidation's `ValidatorOptions.Global.LanguageManager.Culture` per request. Custom `WithMessage` calls switch to `WithMessage(x => loc[key])`.
- **Inventory step (per service):** classify each CJK literal as **user-facing** (Error descriptions, validation messages, user-visible DTO strings), **log**, or **LLM prompt**. Only user-facing ones are migrated. Keep the inventory table in the slice evidence.
- **Sub-steps, in order:** BuildingBlocks → Identity → Jobs → Interviews → Knowledge → Assessment → Analytics → AiGateway. Each is a separate commit with its tests.
- **Emails:** S05 email templates already pick their language from the user's preference, so they're unaffected.

## 5. UI
- **New interceptor** `core/interceptors/accept-language.interceptor.ts` sets `Accept-Language` from `I18nService.lang()`: zh→`zh-CN`, en→`en`, fr→`fr`.
- **`ApiClient.rethrow`** prefers the localised `detail` it now receives. Remove its Chinese fallback texts by status code and replace them with i18n keys.

## 6. Integration
- The gateway passes `Accept-Language` through unchanged. YARP does this by default.

## 7. Libraries and assets
- No new packages. `Microsoft.Extensions.Localization` is part of the ASP.NET Core shared framework.
- New resx assets: 3 per service plus BuildingBlocks.

## 8. Tests
- **BuildingBlocks.Tests:**
  - `ToProblemDetails` returns a detail in en, zh and fr for the same error, following the request culture.
  - A missing key falls back to en.
- **Per service:** one test that sends `Accept-Language: fr` to a validation failure and a not-found response, and checks the detail is French.
- **Resx completeness:** a test reflects over the resx sets and fails if any key is missing in a language.
- **Jest:** the interceptor sets the header for each language.
- **Playwright:** switch the UI to FR, trigger a validation error (for example, an empty required field), and check that the toast is in French.

## 9. Done when
- [ ] The localisation infrastructure and interceptor are in place.
- [ ] Every user-facing backend message is localised in en, zh and fr, service by service, with inventory evidence.
- [ ] The resx completeness test passes.
- [ ] Chinese fallbacks are removed from the frontend error path.
- [ ] Tests are green.

## 10. Risks and open items
- **Translation quality:** fr and zh texts need review by Forrest. Sample them per service.

## 11. Decisions (2026-12-10)
- **Localisation mechanism: Accept-Language plus compiled resx, not `RequestLocalization`/ICU.**
  - Production images are invariant-globalization by design (`Dockerfile.service:63-64` says the container has no ICU), and the test runner sets `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` too.
  - Switching to ICU means installing libicu in every service image. That changes culture behaviour (dates, numbers, sorting) across all eight services, which is far beyond this slice.
  - The implemented design (supported `en` / `zh-CN` / `fr` parsed from `Accept-Language`, default `en`, stored per request, resx read directly) meets the requirement without ICU. Spec §4 is amended to match.
- **Translation review:** zh and fr texts from the first sub-step are drafts. They stay marked as drafts until the owner reviews them per service.
- **Scope of this PR:** foundation only (BuildingBlocks + ServiceDefaults + frontend interceptor). The per-service migrations are separate commits, one per service, in the order in §4.

## 12. Deviations recorded at merge (2026-12-11)

- §4 was amended above to match the built mechanism. The decision in §11 stands.
- Open: `AiGatewayClient` (BuildingBlocks) does not forward `Accept-Language`. Service-to-service errors from AiGateway therefore arrive in English.
- Open: BuildingBlocks `LlmCallException` text is Chinese, and `Ai.CredentialRejected` / `Ai.CallFailed` still pass it through. This is out of scope for the per-service slices.
- Open: zh-CN and fr texts are drafts (PRs #53, #64, #65, #67). Owner review is pending (Forrest).
- Merged in: PR #53 (foundation), PR #64 (Interviews, Knowledge), PR #65 (Assessment, Analytics, AiGateway), PR #67 (Identity, Jobs).
