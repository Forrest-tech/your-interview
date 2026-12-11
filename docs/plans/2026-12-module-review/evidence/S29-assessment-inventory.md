# S29 · Assessment — CJK literal inventory and migration

Base commit: `2d2e67eb` (develop-new-features). Scope: `src/Services.Assessment/**/*.cs` (excluding `obj/`, `bin/`, `Migrations/`); comments excluded.

> **Translations are drafts.** The `en` and `fr` texts below (and the zh texts, which are the original wording) are drafts for owner review (spec §10/§11). Nothing here is reviewed yet.

## Summary

| Class | Literals | Action |
|---|---|---|
| User-facing (Error descriptions, ProblemDetails title/detail, FluentValidation `WithMessage`, domain rule messages surfaced via `ex.Message`, user-visible DTO strings) | 126 CJK literals + 5 ASCII `Error.NotFound("category"/"material")` sites (BuildingBlocks factory appended "不存在") | **Migrated** → 118 keys in `src/Services.Assessment/Localization/Messages{,.zh-CN,.fr}.resx` |
| Log templates | 36 | kept |
| Dictionary content (EN→ZH glosses, POS/form labels, audio source label) | 54 | kept — see note 1 |
| Internal exception messages (never sent to clients) | 30 | kept — see note 2 |
| Legacy error-code arguments (`Msg.NotFound("模拟练习", …)` keeps `code = 模拟练习.NotFound`) | 25 | kept — code values must stay stable |
| Data contract (dimension `NameZh` field, stored dimension values) | 12 | kept — see note 3 |
| Seed data (default category names "工作面试"/"生活英语" persisted as user rows) | 2 | kept — see note 4 |
| Internal match on exception text (`ex.Message.Contains("未配置")`) | 2 | kept (match only; output replaced by a key) |
| LLM prompts | 0 | n/a — the mock generation/scoring prompts (`MockAiParsing.Build*Prompt`) are already English |

Base total: 287 CJK literals (288 counted, one is inside a trailing comment).

### Notes
1. **Dictionary.** `DictionaryService` builds an English→Chinese learner dictionary from ECDICT/Oxford data. Its Chinese POS labels ("名词"), form labels ("过去式") and "AI 朗读" are part of the Chinese gloss content that sits next to the ZH lines; results are also cached per word, so request-language rendering would need a cache-key change. Left as content; candidate follow-up if EN/FR users should see English labels.
2. **Internal exceptions.** `PronunciationAssessor`/`SpeechSynthesizer`/`AzureSttClient` messages are caught by the controller and replaced with fixed texts (`SpeechAiFailure`, now localized) — only logged. Domain `ArgumentException`s reach the global handler, which in production returns the shared `common.unexpected` text. The four domain `InvalidOperationException`s that *are* surfaced (`ex.Message` → `Error.Validation`) were migrated (`assessment.session.closed`, `assessment.session.full`, `assessment.notFound.question`, `assessment.question.alreadyScored`). `PracticeCategory.SetLinkedSource` / `PracticeMaterial.SetMarkColor` messages are no longer passed through; the handlers now return keyed texts.
3. **Dimensions.** `DimensionInfoDto.NameZh` is by contract the Chinese name (frontend `dimensionLabel()` localises by key and only falls back to `nameZh` for zh). `WhatItMeasures` / `HowToImprove` were migrated (12 keys).
4. **Default categories** are inserted once per user as ordinary rows the user can rename; changing them is a data question, not a message one.

## Decisions (scored against spec §4/§11 and existing conventions)
- **Where service keys resolve.** BuildingBlocks `MessageCatalog` only reads its own assembly and BuildingBlocks must not change in this step, so `AssessmentMessages` (service-local, same loader as `MessageCatalog`) renders the text at error-creation time in the request language (`RequestLanguage` is an AsyncLocal set by the middleware) and leaves `MessageKey` null, so `ToProblemDetails` outputs it unchanged. Same shape as the Identity/Interviews S29 slices.
- **Codes unchanged.** Every `code` keeps its historical value, including Chinese ones produced by `Error.NotFound("模拟练习")` (`模拟练习.NotFound`).
- **ProblemDetails titles** written in Chinese by the controller were localized too (the frontend falls back to `title` when `detail` is empty).
- **`GET /suggest`.** Texts moved to resx; an explicit `?lang=` still wins (backward compatible); when absent the request's `Accept-Language` is used (previously defaulted to zh).
- **Domain messages.** The four surfaced domain rule messages are rendered via `AssessmentMessages.Get` at throw time (smallest change; the handlers already pass `ex.Message` through).

## A. Migrated keys (zh = original text; en/fr = drafts)

| Key | Source (base 2d2e67eb) | zh (original text) | en (draft) | fr (draft) |
|---|---|---|---|---|
| `assessment.session.invalidMode` | Api/AssessmentController.cs:63 (ValidationProblem Mode) | 不支持的练习模式 '{0}'。合法值:{1}。 | Unsupported practice mode '{0}'. Valid values: {1}. | Mode d’entraînement non pris en charge « {0} ». Valeurs valides : {1}. |
| `assessment.session.topicRequired` | Application/AssessmentHandlers.cs:323 (FluentValidation) | 主题练习必须指定 Topic | Topic practice requires a Topic. | Un entraînement thématique nécessite un sujet (Topic). |
| `assessment.session.companyStyleRequired` | Application/AssessmentHandlers.cs:326 (FluentValidation) | 公司风格练习必须指定 CompanyStyle | Company-style practice requires a CompanyStyle. | Un entraînement de style entreprise nécessite un style d’entreprise (CompanyStyle). |
| `assessment.session.closed` | Domain/AssessmentAggregates.cs:215 (surfaced via ex.Message); Application/MockAiOrchestration.cs:184 | 会话已结束,不能再出题 | This session has ended; no more questions can be added. | Cette session est terminée ; impossible d’ajouter d’autres questions. |
| `assessment.session.full` | Domain/AssessmentAggregates.cs:217 (surfaced via ex.Message) | 本次练习已出满 {0} 题 | This session already has its {0} questions. | Cette session compte déjà ses {0} questions. |
| `assessment.questions.required` | Application/AssessmentHandlers.cs:351 (FluentValidation) | 至少要给一道题 | Provide at least one question. | Fournissez au moins une question. |
| `assessment.answer.textOrAudioRequired` | Application/AssessmentHandlers.cs:406 (FluentValidation) | 回答必须提供文本或音频至少一项 | An answer must include text or audio. | Une réponse doit comporter du texte ou de l’audio. |
| `assessment.score.pronunciationRange` | Application/AssessmentHandlers.cs:452 (FluentValidation) | 发音须在 0-100 之间 | Pronunciation must be between 0 and 100. | La prononciation doit être comprise entre 0 et 100. |
| `assessment.score.fluencyRange` | Application/AssessmentHandlers.cs:454 (FluentValidation) | 流利度须在 0-100 之间 | Fluency must be between 0 and 100. | La fluidité doit être comprise entre 0 et 100. |
| `assessment.score.sentenceIntegrityRange` | Application/AssessmentHandlers.cs:456 (FluentValidation) | 语句完整性须在 0-100 之间 | Sentence integrity must be between 0 and 100. | L’intégrité des phrases doit être comprise entre 0 et 100. |
| `assessment.question.alreadyScored` | Domain/AssessmentAggregates.cs:428 (surfaced via ex.Message); Application/MockVoiceAnswer.cs:62 | 该题已评分,不能重复作答 | This question has already been scored and cannot be answered again. | Cette question a déjà été notée et ne peut plus recevoir de réponse. |
| `assessment.question.notAnswered` | Application/MockAiOrchestration.cs:221 | 该题尚未作答,不能评分 | This question has not been answered yet and cannot be scored. | Cette question n’a pas encore reçu de réponse et ne peut pas être notée. |
| `assessment.notFound.session` | Error.NotFound("模拟练习") ×13 (AssessmentHandlers, MockAiOrchestration, MockVoiceAnswer); code 模拟练习.NotFound kept | 模拟练习不存在 | Mock session not found. | Session de simulation introuvable. |
| `assessment.notFound.question` | Error.NotFound("题目") ×3; Domain/AssessmentAggregates.cs:332 (surfaced via ex.Message); code 题目.NotFound kept | 题目不存在 | Question not found. | Question introuvable. |
| `assessment.notFound.category` | Error.NotFound("category") ×3 in PracticeCategoryHandlers (BuildingBlocks factory appended "不存在"); code category.NotFound kept | 类别不存在 | Category not found. | Catégorie introuvable. |
| `assessment.notFound.material` | Error.NotFound("material") ×2, Error.NotFound("素材") ×2; codes material.NotFound / 素材.NotFound kept | 素材不存在 | Practice material not found. | Support d’entraînement introuvable. |
| `assessment.notFound.recording` | Error.NotFound("录音") ×5 in PracticeRecordingHandlers; code 录音.NotFound kept | 录音不存在 | Recording not found. | Enregistrement introuvable. |
| `assessment.notFound.recordingFile` | Error.NotFound("录音文件") ×2; code kept | 录音文件不存在 | Recording file not found. | Fichier d’enregistrement introuvable. |
| `assessment.notFound.voiceTrack` | Error.NotFound("人声轨"); code kept | 人声轨不存在 | Voice track not found. | Piste vocale introuvable. |
| `assessment.notFound.voiceTrackFile` | Error.NotFound("人声轨文件"); code kept | 人声轨文件不存在 | Voice track file not found. | Fichier de piste vocale introuvable. |
| `assessment.notFound.score` | Error.NotFound("评分"); code kept | 评分不存在 | Score not found. | Évaluation introuvable. |
| `assessment.mockAi.notConfiguredTitle` | Application/MockAiFailure.cs:33 | AI 未配置 | AI not configured | IA non configurée |
| `assessment.mockAi.notConfiguredDetail` | Application/MockAiFailure.cs:34 | AI 服务尚未配置凭据,请先在设置里保存 LLM 密钥后再试。 | The AI service has no credentials yet. Save an LLM key in Settings and try again. | Le service d’IA n’a pas encore d’identifiants. Enregistrez une clé LLM dans les paramètres, puis réessayez. |
| `assessment.mockAi.generationFailedTitle` | Application/MockAiFailure.cs:37; Api/AssessmentController.cs:123 | AI 出题失败 | AI question generation failed | Échec de la génération des questions par l’IA |
| `assessment.mockAi.generationFailedDetail` | Application/MockAiFailure.cs:38 | AI 出题失败:暂时无法完成出题,请稍后重试。 | AI question generation failed: questions could not be generated right now. Please try again later. | Échec de la génération des questions par l’IA : impossible de générer les questions pour le moment. Veuillez réessayer plus tard. |
| `assessment.mockAi.scoringFailedTitle` | Application/MockAiFailure.cs:41; Api/AssessmentController.cs:139 | AI 评分失败 | AI scoring failed | Échec de l’évaluation par l’IA |
| `assessment.mockAi.scoringFailedDetail` | Application/MockAiFailure.cs:42 | AI 评分失败:暂时无法完成评分,请稍后重试。 | AI scoring failed: the answer could not be scored right now. Please try again later. | Échec de l’évaluation par l’IA : impossible de noter la réponse pour le moment. Veuillez réessayer plus tard. |
| `assessment.mockAi.invalidQuestions` | Application/MockAiOrchestration.cs:196 | AI 返回内容无法解析为题目,未生成任何题目。可重试。 | The AI response could not be parsed into questions; no questions were generated. You can retry. | La réponse de l’IA n’a pas pu être convertie en questions ; aucune question n’a été générée. Vous pouvez réessayer. |
| `assessment.mockAi.invalidScore` | Application/MockAiOrchestration.cs:230 | AI 返回内容无法解析为评分,未落库。可重试评分。 | The AI response could not be parsed into a score; nothing was saved. You can retry scoring. | La réponse de l’IA n’a pas pu être convertie en note ; rien n’a été enregistré. Vous pouvez relancer l’évaluation. |
| `assessment.voice.audioMissingTitle` | Api/AssessmentController.cs:181 | 缺少录音 | Recording missing | Enregistrement manquant |
| `assessment.voice.audioMissing` | Api/AssessmentController.cs:181 | 请上传非空的 audio 文件。 | Please upload a non-empty audio file. | Veuillez téléverser un fichier audio non vide. |
| `assessment.voice.tooLargeTitle` | Api/AssessmentController.cs:183 | 录音过大 | Recording too large | Enregistrement trop volumineux |
| `assessment.voice.tooLarge` | Api/AssessmentController.cs:183 | 录音不能超过 25 MB。 | Recordings cannot exceed 25 MB. | Les enregistrements ne peuvent pas dépasser 25 Mo. |
| `assessment.voice.unsupportedFormatTitle` | Api/AssessmentController.cs:186 | 录音格式不支持 | Unsupported recording format | Format d’enregistrement non pris en charge |
| `assessment.voice.unsupportedFormat` | Api/AssessmentController.cs:186 | 请使用 webm 或 ogg 录音。 | Please record in webm or ogg format. | Veuillez enregistrer au format webm ou ogg. |
| `assessment.voice.tooLongTitle` | Api/AssessmentController.cs:188 | 录音过长 | Recording too long | Enregistrement trop long |
| `assessment.voice.tooLong` | Api/AssessmentController.cs:189 | 单次口述作答不能超过 {0} 秒。 | A single spoken answer cannot exceed {0} seconds. | Une réponse orale ne peut pas dépasser {0} secondes. |
| `assessment.voice.notConfiguredTitle` | Api/AssessmentController.cs:206 | 尚未配置语音密钥 | Speech key not configured | Clé vocale non configurée |
| `assessment.voice.notConfigured` | Application/MockVoiceAnswer.cs:67 | 尚未配置语音密钥,请到设置页保存 Azure Speech 密钥后再口述作答。 | No speech key is configured. Save your Azure Speech key in Settings before answering by voice. | Aucune clé vocale n’est configurée. Enregistrez votre clé Azure Speech dans les paramètres avant de répondre à l’oral. |
| `assessment.voice.noSpeechTitle` | Api/AssessmentController.cs:208 | 没有识别到语音 | No speech detected | Aucune parole détectée |
| `assessment.voice.noSpeech` | Application/MockVoiceAnswer.cs:76 | 没有识别到语音内容,请再说一次或改用打字作答。 | No speech was detected. Please try again or type your answer. | Aucune parole n’a été détectée. Réessayez ou saisissez votre réponse. |
| `assessment.voice.upstreamFailedTitle` | Api/AssessmentController.cs:215 | 语音服务暂不可用 | Speech service unavailable | Service vocal indisponible |
| `assessment.voice.upstreamFailed` | Api/AssessmentController.cs:215 | Azure 语音服务调用失败,请稍后重试。 | The Azure speech service call failed. Please try again later. | L’appel au service vocal Azure a échoué. Veuillez réessayer plus tard. |
| `assessment.speech.notConfiguredTitle` | Api/AssessmentController.cs:288, :795, :861 ("Azure 语音未配置"), :892 | Azure Speech 未配置 | Azure Speech not configured | Azure Speech non configuré |
| `assessment.pronunciation.notConfigured` | Api/AssessmentController.cs:289 | 服务端缺少可用的 AzureSpeech key,发音评估不可用。请先在 AI 语音设置里保存密钥。 | The server has no usable Azure Speech key, so pronunciation assessment is unavailable. Save a key in AI speech settings first. | Le serveur n’a pas de clé Azure Speech utilisable : l’évaluation de la prononciation est indisponible. Enregistrez d’abord une clé dans les paramètres vocaux de l’IA. |
| `assessment.pronunciation.audioEmptyTitle` | Api/AssessmentController.cs:299 | 音频为空 | Empty audio | Audio vide |
| `assessment.pronunciation.audioEmpty` | Api/AssessmentController.cs:300 | 请先录音再提交评分。 | Please record before submitting for scoring. | Veuillez enregistrer avant de soumettre pour évaluation. |
| `assessment.pronunciation.audioFormatTitle` | Api/AssessmentController.cs:309 | 音频格式不支持 | Unsupported audio format | Format audio non pris en charge |
| `assessment.pronunciation.audioFormat` | Api/AssessmentController.cs:310 | 需要 PCM WAV,或改传 Float32 PCM 样本由服务端封装。 | PCM WAV is required, or send Float32 PCM samples for the server to wrap. | Un fichier PCM WAV est requis, ou envoyez des échantillons PCM Float32 que le serveur encapsulera. |
| `assessment.speech.invalidCredentialTitle` | Application/SpeechAiFailure.cs:35; Api/AssessmentController.cs:359 ("Azure 密钥/区域无效"), :822, :903 | 密钥或区域无效 | Invalid key or region | Clé ou région invalide |
| `assessment.speech.invalidCredentialDetail` | Application/SpeechAiFailure.cs:37 | Azure 拒绝了该密钥或区域,请核对密钥与区域后重试。 | Azure rejected the key or region. Check the key and region and try again. | Azure a refusé la clé ou la région. Vérifiez la clé et la région, puis réessayez. |
| `assessment.speech.credentialRejectedDetail` | Application/SpeechAiFailure.cs:41 | Azure 拒绝了该密钥或区域,凭据未保存。 | Azure rejected the key or region. The credentials were not saved. | Azure a refusé la clé ou la région. Les identifiants n’ont pas été enregistrés. |
| `assessment.speech.pronunciationFailedTitle` | Application/SpeechAiFailure.cs:45 | 发音评估失败 | Pronunciation assessment failed | Échec de l’évaluation de la prononciation |
| `assessment.speech.pronunciationFailedDetail` | Application/SpeechAiFailure.cs:47 | 发音评估失败:暂时无法完成评分,请稍后重试。 | Pronunciation assessment failed: scoring could not be completed right now. Please try again later. | Échec de l’évaluation de la prononciation : impossible de terminer l’évaluation pour le moment. Veuillez réessayer plus tard. |
| `assessment.speech.synthesisFailedTitle` | Application/SpeechAiFailure.cs:51 | 语音合成失败 | Speech synthesis failed | Échec de la synthèse vocale |
| `assessment.speech.synthesisFailedDetail` | Application/SpeechAiFailure.cs:53 | 语音合成失败:暂时无法完成合成,请稍后重试。 | Speech synthesis failed: audio could not be generated right now. Please try again later. | Échec de la synthèse vocale : impossible de générer l’audio pour le moment. Veuillez réessayer plus tard. |
| `assessment.speech.movedTitle` | Api/AssessmentController.cs:777 | 接口已迁移 | Endpoint moved | Point de terminaison déplacé |
| `assessment.speech.moved` | Api/AssessmentController.cs:778 | 语音凭据已迁入 AI 网关,请改用 /api/ai/speech/settings 与 /api/ai/speech/test-credential。 | Speech credentials have moved to the AI gateway. Use /api/ai/speech/settings and /api/ai/speech/test-credential instead. | Les identifiants vocaux ont été déplacés vers la passerelle IA. Utilisez /api/ai/speech/settings et /api/ai/speech/test-credential. |
| `assessment.speech.testNotConfigured` | Api/AssessmentController.cs:796 | 服务端还没有可用的密钥,请先在 AI 语音设置里保存密钥。 | The server has no usable key yet. Save a key in AI speech settings first. | Le serveur n’a pas encore de clé utilisable. Enregistrez d’abord une clé dans les paramètres vocaux de l’IA. |
| `assessment.speech.testOk` | Api/AssessmentController.cs:803 (success body message) | 连接正常,密钥可用。 | Connection OK, the key works. | Connexion établie, la clé fonctionne. |
| `assessment.speech.connectionFailedTitle` | Api/AssessmentController.cs:804 | 连接失败 | Connection failed | Échec de la connexion |
| `assessment.speech.unexpectedResponse` | Api/AssessmentController.cs:804 | Azure 未按预期响应。 | Azure did not respond as expected. | Azure n’a pas répondu comme prévu. |
| `assessment.tts.textEmptyTitle` | Api/AssessmentController.cs:848 | 文本为空 | Empty text | Texte vide |
| `assessment.tts.textEmpty` | Api/AssessmentController.cs:848; Application/PracticeDemoAudioHandlers.cs:69 | 请先选择要朗读的素材内容。 | Please select the material text to read aloud first. | Veuillez d’abord sélectionner le texte du support à lire. |
| `assessment.tts.textTooLong` | Application/PracticeDemoAudioHandlers.cs:72 | 文本 {0} 字符超过 {1} 上限。 | The text has {0} characters, which exceeds the {1}-character limit. | Le texte compte {0} caractères, ce qui dépasse la limite de {1}. |
| `assessment.tts.notConfigured` | Application/PracticeDemoAudioHandlers.cs:112, :130 (was ex.Message of PronunciationAssessor.cs:670); Api/AssessmentController.cs:892 (was ex.Message) | 服务端缺少可用的 AzureSpeech key,示范朗读不可用。请先在 AI 语音设置里保存密钥。 | The server has no usable Azure Speech key, so demo reading is unavailable. Save a key in AI speech settings first. | Le serveur n’a pas de clé Azure Speech utilisable : la lecture de démonstration est indisponible. Enregistrez d’abord une clé dans les paramètres vocaux de l’IA. |
| `assessment.suggest.defaultTopic` | Application/AssessmentHandlers.cs:624 | 综合 | General | Général |
| `assessment.suggest.title` | Application/AssessmentHandlers.cs:630 | 薄弱点强化 · {0} | Weakness focus · {0} | Renforcement des faiblesses · {0} |
| `assessment.suggest.rationaleNoHistory` | Application/AssessmentHandlers.cs:637 | 还没有历史练习记录,先从综合模拟起步建立基线分。 | No practice history yet — start with a general mock to build your baseline. | Aucun historique de pratique pour l’instant — commencez par une simulation générale pour établir votre score de base. |
| `assessment.suggest.rationaleTopDimension` | Application/AssessmentHandlers.cs:643 | 历史评分里 "{0}" 这一维扣分最多(共 {1} 条问题),优先强攻。 | "{0}" lost the most points in past scores ({1} issues) — focus here first. | « {0} » a perdu le plus de points dans les scores passés ({1} problèmes) — concentrez-vous d’abord ici. |
| `assessment.dimension.pronunciation.what` | Application/AssessmentHandlers.cs:265 | 术语读音、重音位置、清晰度。注意:历史数据显示发音通常**不是**瓶颈(92.8/100)。 | Pronunciation of terms, stress placement and clarity. Note: historical data shows pronunciation is usually **not** the bottleneck (92.8/100). | Prononciation des termes, place de l’accent et clarté. Remarque : l’historique montre que la prononciation n’est généralement **pas** le point bloquant (92,8/100). |
| `assessment.dimension.pronunciation.how` | Application/AssessmentHandlers.cs:266 | 只当低分集中在专业术语时才专项练:建术语发音表,C#=see-sharp、thread、algorithm、vision 逐个纠。 | Only drill it when low scores cluster on technical terms: build a term pronunciation list and fix C# = see-sharp, thread, algorithm, vision one by one. | Ne la travaillez spécifiquement que si les notes basses portent sur des termes techniques : dressez une liste de prononciation et corrigez C# = see-sharp, thread, algorithm, vision un par un. |
| `assessment.dimension.fluency.what` | Application/AssessmentHandlers.cs:269 | 停顿、填充词(um/uh)、语速、自我重复。压力下用重复换思考时间是典型问题。 | Pauses, filler words (um/uh), pace and self-repetition. Repeating yourself to buy thinking time under pressure is a typical issue. | Pauses, mots de remplissage (um/uh), débit et répétitions. Se répéter pour gagner du temps de réflexion sous pression est un problème typique. |
| `assessment.dimension.fluency.how` | Application/AssessmentHandlers.cs:270 | 用"Let me think for a second"的静默两秒替代填充词;宁可停顿,不要 um/uh。 | Replace filler words with a two-second silent "Let me think for a second"; pause rather than say um/uh. | Remplacez les mots de remplissage par deux secondes de silence avec « Let me think for a second » ; mieux vaut une pause qu’un um/uh. |
| `assessment.dimension.sentenceIntegrity.what` | Application/AssessmentHandlers.cs:273 | 句子是否完整、平均句长、有没有残句。平均句长 7.5 词 = 信息被切成碎片。 | Whether sentences are complete, average sentence length, and fragments. An average of 7.5 words per sentence means the information is chopped into pieces. | Phrases complètes ou non, longueur moyenne des phrases, phrases tronquées. Une moyenne de 7,5 mots par phrase signifie que l’information est morcelée. |
| `assessment.dimension.sentenceIntegrity.how` | Application/AssessmentHandlers.cs:274 | 练"结论句 + 两个支撑句"的三句话单元,把短句合并成带因果/让步关系的复合句。 | Practise three-sentence units of "conclusion + two supporting sentences" and merge short sentences into compound sentences that express cause or concession. | Entraînez-vous avec des blocs de trois phrases « conclusion + deux phrases d’appui » et fusionnez les phrases courtes en phrases complexes exprimant la cause ou la concession. |
| `assessment.dimension.structure.what` | Application/AssessmentHandlers.cs:277 | 有没有骨架:结论先行 + First/Second/Third + trade-off。缺骨架是最大增量项。 | Whether there is a skeleton: conclusion first + First/Second/Third + trade-off. A missing skeleton is the biggest opportunity for gains. | Présence d’une ossature : conclusion d’abord + First/Second/Third + compromis. L’absence d’ossature est le principal levier de progression. |
| `assessment.dimension.structure.how` | Application/AssessmentHandlers.cs:278 | 背万能骨架:"The short answer is X. Three things I'd focus on. First... Second... Third... The main trade-off is..." | Memorise the all-purpose skeleton: "The short answer is X. Three things I'd focus on. First... Second... Third... The main trade-off is..." | Mémorisez l’ossature universelle : « The short answer is X. Three things I'd focus on. First... Second... Third... The main trade-off is... » |
| `assessment.dimension.technicalDepth.what` | Application/AssessmentHandlers.cs:281 | 知识点是否正确、有没有讲到原理与权衡(而不是只给结论)。 | Whether the knowledge is correct and covers principles and trade-offs (not just conclusions). | Exactitude des connaissances et explication des principes et des compromis (pas seulement des conclusions). |
| `assessment.dimension.technicalDepth.how` | Application/AssessmentHandlers.cs:282 | 技术栈模块按 SM-2 复习;每题必须能说出"为什么这么做"和"代价是什么"。 | Review the tech stack module with SM-2; for every question you must be able to say "why do it this way" and "what does it cost". | Révisez le module de stack technique avec SM-2 ; pour chaque question, vous devez pouvoir dire « pourquoi faire ainsi » et « quel en est le coût ». |
| `assessment.dimension.relevance.what` | Application/AssessmentHandlers.cs:285 | 有没有答到点子上。答非所问(把 system design 题当项目回忆答)是历史重灾区。 | Whether you answered the actual question. Answering off-topic (treating a system design question as a project recap) has historically been the biggest problem. | Avez-vous répondu à la vraie question ? Répondre à côté (traiter une question de system design comme un récit de projet) a toujours été le principal écueil. |
| `assessment.dimension.relevance.how` | Application/AssessmentHandlers.cs:286 | 答题前先复述问题确认理解:"So you're asking about X, right?" 再开始。 | Before answering, restate the question to confirm understanding: "So you're asking about X, right?" Then begin. | Avant de répondre, reformulez la question pour confirmer votre compréhension : « So you're asking about X, right? », puis commencez. |
| `assessment.category.nameRequired` | Application/PracticeCategoryHandlers.cs:79 | 类别名不能为空 | Category name cannot be empty. | Le nom de la catégorie ne peut pas être vide. |
| `assessment.category.nameTooLong` | Application/PracticeCategoryHandlers.cs:81 | 类别名最长 100 字符 | Category names can be at most 100 characters. | Le nom de la catégorie ne peut pas dépasser 100 caractères. |
| `assessment.category.nameLength` | Application/PracticeCategoryHandlers.cs:115 | 类别名需为 1-100 字符 | Category names must be 1–100 characters. | Le nom de la catégorie doit comporter entre 1 et 100 caractères. |
| `assessment.category.duplicate` | Application/PracticeCategoryHandlers.cs:89, :126 | 类别「{0}」已存在 | Category "{0}" already exists. | La catégorie « {0} » existe déjà. |
| `assessment.category.unsupportedSource` | Domain/PracticeCategory.cs:65 (surfaced via ex.Message in PracticeCategoryHandlers.cs:152) | 不支持的数据源 | Unsupported data source. | Source de données non prise en charge. |
| `assessment.material.nameTooLong` | Application/PracticeMaterialHandlers.cs:103 (FluentValidation; {MaxLength} filled by FluentValidation) | 素材名长度不能超过 {MaxLength} 个字符 | Material names cannot exceed {MaxLength} characters. | Le nom du support ne peut pas dépasser {MaxLength} caractères. |
| `assessment.material.treeConflict` | Application/PracticeMaterialHandlers.cs:125 | 素材树已被其他页签修改,本次整树保存未生效,请刷新后重试 | The material tree was changed in another tab, so this save did not take effect. Refresh and try again. | L’arborescence des supports a été modifiée dans un autre onglet : cet enregistrement n’a pas été appliqué. Actualisez et réessayez. |
| `assessment.material.deleteGuard` | Application/PracticeMaterialHandlers.cs:233-234 | 为防止误删,本次保存被拦下:它将删除 {0}/{1} 个素材(超过 80%)。如确需删除请在请求中显式带上 force=true。 | To prevent accidental deletion, this save was blocked: it would delete {0}/{1} materials (more than 80%). If you really want to delete them, send force=true explicitly in the request. | Pour éviter une suppression accidentelle, cet enregistrement a été bloqué : il supprimerait {0}/{1} supports (plus de 80 %). Si vous voulez vraiment les supprimer, ajoutez explicitement force=true à la requête. |
| `assessment.material.unknownMarkColor` | Domain/PracticeMaterials.cs:170 (surfaced via ex.Message in PracticeMaterialHandlers.cs:284) | 未知的标记颜色: {0} | Unknown mark color: {0} | Couleur de marquage inconnue : {0} |
| `assessment.storage.notConfigured` | Application/PracticeRecordingHandlers.cs:160, :406 | 音频存储未配置(Storage:RootDirectory)。 | Audio storage is not configured (Storage:RootDirectory). | Le stockage audio n’est pas configuré (Storage:RootDirectory). |
| `assessment.recording.empty` | Application/PracticeRecordingHandlers.cs:175, :421 | 录音内容为空。 | The recording is empty. | L’enregistrement est vide. |
| `assessment.recording.tooLarge` | Application/PracticeRecordingHandlers.cs:178, :424 | 录音 {0}MB 超过 {1}MB 上限。 | The recording is {0} MB, which exceeds the {1} MB limit. | L’enregistrement fait {0} Mo, ce qui dépasse la limite de {1} Mo. |
| `assessment.recording.noAudioTitle` | Api/AssessmentController.cs:624, :697 | 没有收到音频 | No audio received | Aucun audio reçu |
| `assessment.recording.noAudio` | Api/AssessmentController.cs:624, :697 | 请先录音再上传。 | Please record before uploading. | Veuillez enregistrer avant de téléverser. |
| `assessment.shadow.durationPositive` | Application/PracticeRecordingHandlers.cs:245 | 行时长必须大于 0。 | Row duration must be greater than 0. | La durée de la ligne doit être supérieure à 0. |
| `assessment.shadow.takeRateRange` | Application/PracticeRecordingHandlers.cs:248 | 跟读倍速必须在 (0, 2] 区间内。 | The shadowing speed must be within (0, 2]. | La vitesse de répétition doit être comprise dans l’intervalle ]0, 2]. |
| `assessment.shadow.laneShiftFinite` | Application/PracticeRecordingHandlers.cs:251 | laneShift 必须是有限数值。 | laneShift must be a finite number. | laneShift doit être un nombre fini. |
| `assessment.recording.deleteConflict` | Application/PracticeRecordingHandlers.cs:340 | 录音已被其他页签修改,本次删除未生效,请刷新后重试 | The recording was changed in another tab, so this delete did not take effect. Refresh and try again. | L’enregistrement a été modifié dans un autre onglet : cette suppression n’a pas été appliquée. Actualisez et réessayez. |
| `assessment.recording.voiceTrackNotAudio` | Application/PracticeRecordingHandlers.cs:416 | 人声轨必须是音频文件。 | The voice track must be an audio file. | La piste vocale doit être un fichier audio. |
| `assessment.recording.voiceTrackVerifyFailed` | Application/PracticeRecordingHandlers.cs:451 | 人声轨写入后校验失败，请重试。 | The voice track failed verification after it was written. Please try again. | La piste vocale n’a pas passé la vérification après écriture. Veuillez réessayer. |
| `assessment.recording.shadowNotScored` | Application/PracticeRecordingHandlers.cs:541 | 跟读行不参与评分。 | Shadowing rows are not scored. | Les lignes de répétition ne sont pas notées. |
| `assessment.storage.homeShortcut` | Application/PracticeSettingsHandlers.cs:151 | 容器里识别不了 ~:请在 .env 里加 HOST_HOME=/Users/你的用户名 后重建 assessment 容器,或直接填写完整绝对路径。 | ~ cannot be resolved inside the container: add HOST_HOME=/Users/<your-username> to .env and rebuild the assessment container, or enter the full absolute path. | ~ ne peut pas être résolu dans le conteneur : ajoutez HOST_HOME=/Users/<votre-nom-utilisateur> au fichier .env et reconstruisez le conteneur assessment, ou saisissez le chemin absolu complet. |
| `assessment.storage.notAbsolute` | Application/PracticeSettingsHandlers.cs:157 | 请填写本机绝对路径,例如 /Users/你的用户名/Documents/your-interview/recordings | Enter an absolute local path, for example /Users/<your-username>/Documents/your-interview/recordings | Saisissez un chemin local absolu, par exemple /Users/<votre-nom-utilisateur>/Documents/your-interview/recordings |
| `assessment.storage.tooShallow` | Application/PracticeSettingsHandlers.cs:160 | 这个路径太浅(接近系统根目录),请指定一个专门的文件夹。 | This path is too shallow (close to the system root). Please choose a dedicated folder. | Ce chemin est trop proche de la racine du système. Veuillez choisir un dossier dédié. |
| `assessment.storage.hasDotDot` | Application/PracticeSettingsHandlers.cs:163 | 路径里不能包含 .. 。 | The path cannot contain "..". | Le chemin ne peut pas contenir « .. ». |
| `assessment.storage.notActive` | Application/PracticeSettingsHandlers.cs:202 | 新目录当前不可用,先按提示挂载好再迁移。 | The new folder is not available yet. Mount it as instructed before migrating. | Le nouveau dossier n’est pas encore disponible. Montez-le selon les instructions avant la migration. |
| `assessment.storage.sameRoot` | Application/PracticeSettingsHandlers.cs:205 | 当前生效的就是默认目录,无需迁移。 | The default folder is already in use; no migration needed. | Le dossier par défaut est déjà utilisé ; aucune migration n’est nécessaire. |
| `assessment.storage.recordingIdPlaceholder` | Application/PracticeSettingsHandlers.cs:94 (StorageSettingDto layout example) | {录音ID} | {recordingId} | {idEnregistrement} |
| `assessment.storage.pathEmpty` | Infrastructure/Storage/LocalStorageRules.cs:84 (StorageSettingDto reason) | 路径为空。 | The path is empty. | Le chemin est vide. |
| `assessment.storage.mustBeAbsolute` | Infrastructure/Storage/LocalStorageRules.cs:86 | 请填写绝对路径(以 / 开头)。 | Enter an absolute path (starting with /). | Saisissez un chemin absolu (commençant par /). |
| `assessment.storage.insideContainer` | Infrastructure/Storage/LocalStorageRules.cs:93 | 这个目录在容器内部,MAC 上看不到 —— 需要先把本机目录挂载进容器(见页面提示)。 | This folder is inside the container and not visible on your Mac. Mount a local folder into the container first (see the instructions on the page). | Ce dossier se trouve dans le conteneur et n’est pas visible sur votre Mac. Montez d’abord un dossier local dans le conteneur (voir les instructions sur la page). |
| `assessment.storage.notWritable` | Infrastructure/Storage/LocalStorageRules.cs:96 | 目录不可写。 | The folder is not writable. | Le dossier n’est pas accessible en écriture. |
| `assessment.storage.noWritePermission` | Infrastructure/Storage/LocalStorageRules.cs:115 | 没有写入权限,请换一个目录。 | No write permission. Please choose another folder. | Aucune autorisation d’écriture. Veuillez choisir un autre dossier. |
| `assessment.storage.createFailed` | Infrastructure/Storage/LocalStorageRules.cs:122 | 目录创建/写入失败,请换一个目录或检查权限后重试。 | Could not create or write to the folder. Choose another folder or check permissions and try again. | Impossible de créer le dossier ou d’y écrire. Choisissez un autre dossier ou vérifiez les autorisations, puis réessayez. |
| `assessment.storage.unavailable` | Infrastructure/Storage/LocalStorageRules.cs:126 | 目录不可用,请换一个目录或检查权限后重试。 | The folder is unavailable. Choose another folder or check permissions and try again. | Le dossier est indisponible. Choisissez un autre dossier ou vérifiez les autorisations, puis réessayez. |
| `assessment.storage.mountMismatch` | Infrastructure/Storage/IAudioStore.cs:144 | 容器当前挂载的是 {0},还不是你选的这个目录 —— 按 .env 配置改好后重建 assessment 容器即可。 | The container currently mounts {0}, not the folder you chose. Update .env accordingly and rebuild the assessment container. | Le conteneur monte actuellement {0}, et non le dossier que vous avez choisi. Mettez à jour le fichier .env en conséquence et reconstruisez le conteneur assessment. |

## B. Literals left in code (line numbers after migration)

| File:line (after migration) | Literal | Class |
|---|---|---|
| Api/AssessmentController.cs:151 | `"Mock AI 编排调用 AiGateway 失败(scoring={Scoring})"` | log — server log template (stays) |
| Api/AssessmentController.cs:220 | `"口述作答转写/评估上游失败"` | log — server log template (stays) |
| Api/AssessmentController.cs:366 | `"发音评估被 Azure 拒绝凭据"` | log — server log template (stays) |
| Api/AssessmentController.cs:374 | `"发音评估失败"` | log — server log template (stays) |
| Api/AssessmentController.cs:832 | `"语音连通性测试被 Azure 拒绝凭据"` | log — server log template (stays) |
| Api/AssessmentController.cs:903 | `"未配置"` | internal match on exception text (not output) |
| Api/AssessmentController.cs:916 | `"语音合成被 Azure 拒绝凭据"` | log — server log template (stays) |
| Api/AssessmentController.cs:924 | `"语音合成失败"` | log — server log template (stays) |
| Application/AssessmentHandlers.cs:155 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/AssessmentHandlers.cs:268 | `"发音"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Application/AssessmentHandlers.cs:269 | `"流利度"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Application/AssessmentHandlers.cs:270 | `"语句完整性"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Application/AssessmentHandlers.cs:271 | `"结构"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Application/AssessmentHandlers.cs:272 | `"技术深度"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Application/AssessmentHandlers.cs:273 | `"相关性"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Application/AssessmentHandlers.cs:358 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/AssessmentHandlers.cs:407 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/AssessmentHandlers.cs:466 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/AssessmentHandlers.cs:510 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/AssessmentHandlers.cs:536 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/AssessmentHandlers.cs:558 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/AssessmentHandlers.cs:574 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/MockAiOrchestration.cs:184 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/MockAiOrchestration.cs:217 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/MockAiOrchestration.cs:220 | `"题目"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/MockVoiceAnswer.cs:59 | `"模拟练习"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/MockVoiceAnswer.cs:62 | `"题目"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeCategoryHandlers.cs:55 | `"工作面试"` | seed data (default category names persisted as user data) |
| Application/PracticeCategoryHandlers.cs:56 | `"生活英语"` | seed data (default category names persisted as user data) |
| Application/PracticeDemoAudioHandlers.cs:129 | `"未配置"` | internal match on exception text (not output) |
| Application/PracticeRecordingHandlers.cs:168 | `"素材"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:243 | `"素材"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:282 | `"录音"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:287 | `"录音文件"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:291 | `"录音文件"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:333 | `"录音"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:355 | `"录音 {RecordingId} 的音频文件删除失败,留下孤儿文件 {Path};数据库行仍将删除"` | log — server log template (stays) |
| Application/PracticeRecordingHandlers.cs:366 | `"录音 {RecordingId} 的人声轨删除失败,留下孤儿文件 {Path};数据库行仍将删除"` | log — server log template (stays) |
| Application/PracticeRecordingHandlers.cs:374 | `"录音 {RecordingId} 已硬删除(文件={FileStatus})"` | log — server log template (stays) |
| Application/PracticeRecordingHandlers.cs:375 | `"已删"` | log — server log template (stays) |
| Application/PracticeRecordingHandlers.cs:375 | `"删除失败/孤儿"` | log — server log template (stays) |
| Application/PracticeRecordingHandlers.cs:415 | `"录音"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:455 | `"人声轨 {RecordingId} 写入后回读校验失败（新路径 {Path}），旧轨未动"` | log — server log template (stays) |
| Application/PracticeRecordingHandlers.cs:471 | `"录音 {RecordingId} 的旧人声轨删除失败，留下孤儿文件 {Path}；行已指向新轨"` | log — server log template (stays) |
| Application/PracticeRecordingHandlers.cs:495 | `"录音"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:498 | `"人声轨"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:502 | `"人声轨文件"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:537 | `"录音"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeRecordingHandlers.cs:612 | `"评分"` | error code (legacy `{what}.NotFound` value, kept stable; text migrated) |
| Application/PracticeSettingsHandlers.cs:243 | `"迁移录音失败 {File} → {Target}"` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:110 | `"未配置 AzureSpeech:Key，请先保存密钥。"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:127 | `"未提供可测试的密钥。"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:156 | `$"Azure 拒绝该密钥(HTTP {(int)res.StatusCode})。"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:205 | `"未配置 AzureSpeech:Key。请在 AI 语音设置里保存密钥后再评分。"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:212 | `$"音频 {audio.Length / 1024.0 / 1024.0:F1}MB 超过 {MaxAudioBytes / 1024 / 1024}MB 上限。"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:249 | `"发音评估:音频 {Sec:F1}s 超过单段 {Max}s 上限,切分为 {N} 段逐段评估"` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:264 | `$"段{i + 1}/{segments.Count}"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:294 | `"发音评估[段{Idx}/{N}]:读出={Spoken} Omission={Omit} 指针={Pointer}/{Total}"` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:316 | `"发音评估合并:A={Acc} F={Flu} P={Pro} C={Comp} 总词={Total} 读出={Spoken} 引用词={Ref}"` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:390 | `"发音评估{Label}被限流(429),{Wait}s 后重试"` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:400 | `$"Azure 发音评估{Label(label)} {(int)resp.StatusCode}: {Truncate(body, 300)}"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:419 | `"发音评估{Label}解析:词数={Total} 有词级数据={WithData} None={NoneOk} "` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:420 | `"Omission={Omitted} 样例=({Word}/{Acc}/{Err}) "` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:421 | `"Pron={Pron} Acc={Acc2} 识别文本长度={RecLen}"` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:434 | `"发音评估{Label}第 {Attempt} 次失败"` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:441 | `$"发音评估{Label(label)}失败(重试 3 次):{last?.Message}"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:663 | `"要合成的文本不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:665 | `$"文本 {text.Length} 字符超过 {MaxTextLength} 上限。"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:670 | `"未配置 AzureSpeech:Key,无法使用 Azure 神经语音。请前往 AI 语音设置保存密钥。"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:742 | `$"Azure 拒绝该密钥(HTTP {(int)res.StatusCode})。"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:752 | `"TTS 上游失败 {Status} \| url={Url} \| voice={Voice} \| rate={Rate} \| "` | log — server log template (stays) |
| Application/PronunciationAssessor.cs:759 | `$"Azure 语音合成失败(HTTP {(int)res.StatusCode}): {body[..Math.Min(body.Length, 300)]}"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Application/PronunciationAssessor.cs:763 | `"TTS 合成完成 {Chars} 字符 → {Bytes} 字节 (voice={Voice}, rate={Rate})"` | log — server log template (stays) |
| Application/UserDataPurgeConsumer.cs:64 | `"Assessment 账号清理完成 user={UserId} rows={Rows} files={Files}"` | log — server log template (stays) |
| Infrastructure/Speech/AzureSttClient.cs:9 | `$"Azure 语音服务返回 HTTP {statusCode}"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Infrastructure/Speech/AzureSttClient.cs:48 | `"Azure STT 返回 HTTP {Status}"` | log — server log template (stays) |
| Infrastructure/Storage/IAudioStore.cs:116 | `"读取用户自定义存储目录失败,退回部署默认目录"` | log — server log template (stays) |
| Infrastructure/Storage/IAudioStore.cs:168 | `"用户自定义存储目录 {Desired} 当前不可用({Reason}),本次录音仍写入默认目录 {Root}"` | log — server log template (stays) |
| Infrastructure/Storage/IAudioStore.cs:183 | `"录音已保存 {Relative} → {Root}({Bytes} 字节)"` | log — server log template (stays) |
| Infrastructure/Storage/IAudioStore.cs:225 | `"账号清理:用户 {UserId} 录音/缓存文件删除 {Count} 个"` | log — server log template (stays) |
| Infrastructure/Storage/IAudioStore.cs:251 | `"删除录音文件失败 {Relative}"` | log — server log template (stays) |
| Infrastructure/Storage/SpeechKeyProvider.cs:72 | `"无法从 AiGateway 解析用户语音凭据(网关不可用或凭据读取失败)"` | log — server log template (stays) |
| Infrastructure/Storage/SpeechKeyProvider.cs:89 | `"Speech:AllowEnvFallback 已开启(Development),使用环境变量 AZURE_SPEECH_KEY"` | log — server log template (stays) |
| Infrastructure/Dictionary/DictionaryService.cs:415 | `"过去式"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:415 | `"过去分词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:415 | `"第三人称单数"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:415 | `"现在分词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:416 | `"复数"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:416 | `"比较级"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:416 | `"最高级"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:644 | `"AI 朗读"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:710 | `"名词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:711 | `"动词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:712 | `"形容词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:713 | `"副词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:714 | `"介词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:715 | `"连词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:716 | `"代词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:717 | `"限定词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:718 | `"感叹词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:719 | `"感叹词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:720 | `"助动词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:721 | `"情态动词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:722 | `"系动词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:723 | `"冠词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:724 | `"定冠词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:725 | `"不定冠词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:726 | `"数词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:727 | `"数词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:728 | `"序数词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:729 | `"短语动词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:730 | `"缩略词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:731 | `"缩略形式"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:732 | `"符号"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:733 | `"前缀"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:734 | `"后缀"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:735 | `"构词成分"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:736 | `"不定式标记"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:753 | `"原形"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:753 | `"原形"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:754 | `"第三人称单数"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:754 | `"第三人称单数"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:755 | `"过去式"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:755 | `"过去式"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:756 | `"过去分词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:756 | `"过去分词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:757 | `"现在分词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:757 | `"现在分词"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:758 | `"复数"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:758 | `"复数"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:759 | `"比较级"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:759 | `"比较级"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:760 | `"最高级"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:760 | `"最高级"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:761 | `"否定形式"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:762 | `"缩略形式"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryService.cs:763 | `"罕用缩略形式"` | dictionary content (EN→ZH gloss data / labels; out of message scope, see note) |
| Infrastructure/Dictionary/DictionaryWarmup.cs:96 | `"Dictionary warmup complete in {TotalMs} ms (预热完成 warm): {Segments}"` | log — server log template (stays) |
| Infrastructure/Persistence/AssessmentDbSeeder.cs:28 | `"Assessment 数据库就绪(仅建表,不写入任何种子数据)"` | log — server log template (stays) |
| Domain/AssessmentAggregates.cs:118 | `"发音"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Domain/AssessmentAggregates.cs:118 | `"流利度"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Domain/AssessmentAggregates.cs:118 | `"语句完整性"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Domain/AssessmentAggregates.cs:119 | `"结构"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Domain/AssessmentAggregates.cs:119 | `"技术深度"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Domain/AssessmentAggregates.cs:119 | `"相关性"` | data contract (dimension NameZh / stored dimension value; frontend localises by key) |
| Domain/AssessmentAggregates.cs:137 | `"维度不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/AssessmentAggregates.cs:138 | `"标题不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/AssessmentAggregates.cs:174 | `"标题不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/AssessmentAggregates.cs:374 | `"题目内容不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeCategory.cs:22 | `"类别名不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeCategory.cs:49 | `"类别名不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeCategory.cs:65 | `"不支持的数据源"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:34 | `"名称不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:69 | `"id 不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:120 | `"名称不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:135 | `"文件夹不能设置正文"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:143 | `"不能把节点移动到它自己下面"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:170 | `$"未知的标记颜色: {color}"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:249 | `"存储路径不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:459 | `"缓存键不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Domain/PracticeMaterials.cs:461 | `"存储路径不能为空"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
| Localization/AssessmentMessages.cs:72 | `$"缺少嵌入的消息资源 {resourceName}"` | internal exception message (logged; never sent to client — controller maps to fixed localized text or global 400/500) |
