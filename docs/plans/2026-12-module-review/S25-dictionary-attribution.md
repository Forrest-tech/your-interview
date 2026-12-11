# S25: Dictionary audio credits

Priority **P0** (licence compliance for a public app). No dependencies.

## 1. Goal and decisions implemented
- Show the speaker, the licence, and a link to the Wikimedia page under every dictionary audio clip.
- Many of these clips are CC BY-SA, which requires that credit.

## 2. Current state
- **Index data.** `src/Services.Assessment/Resources/Dictionary/audio-index.json` holds `Record<word, AudioFileRec[]>`. Each `AudioFileRec` has `{file, accent, ipa?, license, artist, mp3Url}` (`Infrastructure/Dictionary/DictionaryModels.cs:144-152`).
- **Response DTO.** `DictionaryLookupResponse` (`DictionaryModels.cs:5-18`):
  - `Audio` is a map of `AudioOptionDto{Kind, Key, Available}` (`:67-78`).
  - `Attribution` is `{Source, AudioSource?}` (`:80-85`), where `AudioSource` is a fixed label such as "Wikimedia Commons" (`DictionaryService.cs:472-487`).
  - **Licence and artist are not sent to the frontend.** They only appear in the server-side cache ledger (`AudioResolver.cs:192`).
- **Frontend.** `web/src/app/features/ai-practice/dictionary-card.component.ts`: attribution is rendered at `:339-341`; the DTO type is in `practice-api.service.ts:707-739`.

## 3. Model / DB
None.

## 4. API / backend
- Extend `AudioOptionDto` with `License?`, `Artist?`, `SourceFile?` and `SourcePageUrl?`.
  - `SourcePageUrl` is `https://commons.wikimedia.org/wiki/File:{Uri.EscapeDataString(file)}`.
  - Fill these fields from the matching `AudioFileRec` in `DictionaryService` when the source is Wikimedia.
- **Artist cleanup.** Artist strings can contain line breaks, for example "Speaker: X\nRecorder: Y". Normalise them to single-line text and trim to 200 characters.
- Leave the licence fields null for TTS-generated audio, which has no credit requirement.

## 5. UI
- **Credit line.** Under each playable clip in the dictionary card: "Audio: {artist} · {license}", linked to `sourcePageUrl` with `target=_blank rel=noopener`.
- **Public domain.** Show "Public domain".
- **Licence links.** Map the licence names to their deeds, for example CC BY-SA 4.0 → `https://creativecommons.org/licenses/by-sa/4.0/`, using a small map in `dictionary.helpers.ts`.
- **i18n.** `dict.audioCredit` and `dict.publicDomain`.

## 6. Integration
- **Credits page (S26).** The legal "copyright" page gets a section on audio credits explaining that per-clip attribution is shown in the app.

## 7. Libraries and assets
None.

## 8. Tests
- **Assessment.Tests.** A lookup for a word with a CC BY-SA clip returns the licence, the artist and a correctly escaped page URL. A TTS clip returns null credit fields.
- **Jest.** The licence-to-deed map and the artist normaliser.
- **Playwright.** Open the dictionary popup for a seeded word and check that the credit text and link are present.

## 9. Done when
- [ ] The DTO carries licence, artist and page URL for Wikimedia clips.
- [ ] Every clip shows its credit and links, and public domain is labelled.
- [ ] Tests are green.

## 10. Risks and open items
None.
