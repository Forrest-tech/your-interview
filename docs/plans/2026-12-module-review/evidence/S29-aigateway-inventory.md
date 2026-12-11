# S29 · AiGateway — CJK literal inventory and migration

Base commit: `2d2e67eb`. Scope: `src/Services.AiGateway/**/*.cs` (excluding `obj/`, `bin/`, `Migrations/`); comments excluded.

> **Translations are drafts.** `en` and `fr` below are drafts for owner review (spec §10/§11); zh is the original wording.

## Summary

| Class | Literals | Action |
|---|---|---|
| User-facing (FluentValidation messages, Error descriptions, DTO message strings, ProblemDetails title/fallback detail) | 31 | **Migrated** → 31 keys in `src/Services.AiGateway/Localization/Messages{,.zh-CN,.fr}.resx` |
| Log templates | 15 | kept |
| Internal exception messages (never sent to clients) | 8 | kept |
| LLM prompts | 0 | n/a (the probe prompts are English; callers own real prompts) |

Base total: 55 CJK literals.

## Decisions
- Same mechanism as the other S29 slices: `AiGatewayMessages` renders at error-creation time in `RequestLanguage`, `MessageKey` null, codes unchanged.
- `SpeechCredentialRules.RejectedMessage` changes from `const` to a per-request property.
- **Residual (needs a BuildingBlocks follow-up):** `Ai.CredentialRejected` / `Ai.CallFailed` still pass `LlmCallException.Message` through; those texts are Chinese and live in `BuildingBlocks/Ai/*Client.cs` (out of scope). The new localized framing is used only for `Ai.ProbeUnexpected`.
- **Residual:** `AiGatewayClient` (BuildingBlocks) does not forward `Accept-Language`, so service-to-service calls (e.g. Jobs cover letter, which surfaces the gateway `detail`) now receive English instead of Chinese. Forwarding the header next to `Authorization` fixes it; `AiGatewayClient`'s `isConfig` detection uses the `Ai.NotConfigured` code, so it is unaffected.
- AiGateway has no not-found path; the API test covers a FluentValidation failure and a handler-level validation failure (+ zh/en header) instead.

## A. Migrated keys

| Key | Source (base 2d2e67eb) | zh (original text) | en (draft) | fr (draft) |
|---|---|---|---|---|
| `aiGateway.settings.modelRequired` | Application/AiHandlers.cs:109 (FluentValidation) | 模型名不能为空。 | Model name cannot be empty. | Le nom du modèle ne peut pas être vide. |
| `aiGateway.settings.modelTooLong` | Application/AiHandlers.cs:110 | 模型名长度不能超过 {MaxLength} 个字符 | Model names cannot exceed {MaxLength} characters. | Le nom du modèle ne peut pas dépasser {MaxLength} caractères. |
| `aiGateway.settings.protocolRequired` | Application/AiHandlers.cs:111 | 协议类型不能为空。 | Protocol cannot be empty. | Le protocole ne peut pas être vide. |
| `aiGateway.settings.protocolTooLong` | Application/AiHandlers.cs:112 | 协议类型长度不能超过 {MaxLength} 个字符 | Protocol cannot exceed {MaxLength} characters. | Le protocole ne peut pas dépasser {MaxLength} caractères. |
| `aiGateway.settings.apiKeyRequired` | Application/AiHandlers.cs:113 | API Key 不能为空。 | API key cannot be empty. | La clé API ne peut pas être vide. |
| `aiGateway.settings.baseUrlTooLong` | Application/AiHandlers.cs:115 | 端点地址长度不能超过 {MaxLength} 个字符 | Endpoint URL cannot exceed {MaxLength} characters. | L’URL du point de terminaison ne peut pas dépasser {MaxLength} caractères. |
| `aiGateway.settings.endpointTooLong` | Application/AiHandlers.cs:117 | Azure 资源端点长度不能超过 {MaxLength} 个字符 | Azure resource endpoint cannot exceed {MaxLength} characters. | Le point de terminaison de la ressource Azure ne peut pas dépasser {MaxLength} caractères. |
| `aiGateway.settings.apiVersionTooLong` | Application/AiHandlers.cs:119 | API 版本长度不能超过 {MaxLength} 个字符 | API version cannot exceed {MaxLength} characters. | La version de l’API ne peut pas dépasser {MaxLength} caractères. |
| `aiGateway.settings.displayNameTooLong` | Application/AiHandlers.cs:121 | 显示名称长度不能超过 {MaxLength} 个字符 | Display name cannot exceed {MaxLength} characters. | Le nom d’affichage ne peut pas dépasser {MaxLength} caractères. |
| `aiGateway.llm.endpointRequired` | Application/AiHandlers.cs:136, :211 | Azure OpenAI 需要填写资源端点(Endpoint)。 | Azure OpenAI requires the resource endpoint (Endpoint). | Azure OpenAI nécessite le point de terminaison de la ressource (Endpoint). |
| `aiGateway.llm.probeFailedBeforeSave` | Application/AiHandlers.cs:157 ({0} = upstream exception text) | 保存前验证失败:{0} | Verification before saving failed: {0} | La vérification avant l’enregistrement a échoué : {0} |
| `aiGateway.llm.probeOk` | Application/AiHandlers.cs:225 (AiProbeResultDto.Message) | 连接正常,模型可用({0})。 | Connection OK, the model is available ({0}). | Connexion établie, le modèle est disponible ({0}). |
| `aiGateway.llm.probeFailed` | Application/AiHandlers.cs:235 ({0} = upstream exception text) | 连通性验证失败:{0} | Connectivity check failed: {0} | La vérification de la connexion a échoué : {0} |
| `aiGateway.complete.promptRequired` | Application/AiHandlers.cs:264 (FluentValidation) | prompt 不能为空。 | prompt cannot be empty. | Le prompt ne peut pas être vide. |
| `aiGateway.complete.purposeRequired` | Application/AiHandlers.cs:265 (FluentValidation) | 用途标签不能为空。 | Purpose tag cannot be empty. | L’étiquette d’usage ne peut pas être vide. |
| `aiGateway.llm.notConfigured` | Application/AiHandlers.cs:283 | 尚未配置 LLM 凭据。请先在设置里填写 API Key。 | No LLM credentials are configured yet. Add an API key in Settings first. | Aucun identifiant LLM n’est encore configuré. Ajoutez d’abord une clé API dans les paramètres. |
| `aiGateway.prep.providerTooLong` | Application/AiHandlers.cs:406 (FluentValidation) | 搜索服务商长度不能超过 {MaxLength} 个字符 | Search provider cannot exceed {MaxLength} characters. | Le fournisseur de recherche ne peut pas dépasser {MaxLength} caractères. |
| `aiGateway.prep.providerUnsupported` | Application/AiHandlers.cs:419 | 搜索服务商只支持 tavily / serper。 | The search provider must be tavily or serper. | Le fournisseur de recherche doit être tavily ou serper. |
| `aiGateway.prep.sourceUnsupported` | Application/AiHandlers.cs:457 | source 只支持 web / glassdoor。 | source must be web or glassdoor. | source doit être web ou glassdoor. |
| `aiGateway.prep.searchFailed` | Application/AiHandlers.cs:489 (PrepSourceSearchDto.Error, user-visible DTO string) | 搜索服务暂时不可用或密钥无效。 | The search service is temporarily unavailable or the key is invalid. | Le service de recherche est momentanément indisponible ou la clé est invalide. |
| `aiGateway.speech.rejected` | Application/SpeechAndCredentialHandlers.cs:31 | 密钥或区域无效,凭据未保存。请核对 Azure 门户里的密钥与区域。 | Invalid key or region; the credentials were not saved. Check the key and region in the Azure portal. | Clé ou région invalide ; les identifiants n’ont pas été enregistrés. Vérifiez la clé et la région dans le portail Azure. |
| `aiGateway.speech.keyRequired` | Application/SpeechAndCredentialHandlers.cs:36 | 密钥不能为空。 | The key cannot be empty. | La clé ne peut pas être vide. |
| `aiGateway.speech.keyTooShort` | Application/SpeechAndCredentialHandlers.cs:38 | 密钥长度明显不足,请核对 Azure 门户里的密钥。 | The key is clearly too short. Check the key in the Azure portal. | La clé est manifestement trop courte. Vérifiez la clé dans le portail Azure. |
| `aiGateway.speech.regionRequired` | Application/SpeechAndCredentialHandlers.cs:40 | 区域不能为空。 | The region cannot be empty. | La région ne peut pas être vide. |
| `aiGateway.speech.regionInvalid` | Application/SpeechAndCredentialHandlers.cs:42 | 区域格式不合法(例如 canadacentral)。 | Invalid region format (for example canadacentral). | Format de région invalide (par exemple canadacentral). |
| `aiGateway.speech.saveUnexpected` | Application/SpeechAndCredentialHandlers.cs:102 | Azure 未按预期响应,凭据未保存,请稍后重试或核对密钥与区域。 | Azure did not respond as expected, so the credentials were not saved. Try again later or check the key and region. | Azure n’a pas répondu comme prévu : les identifiants n’ont pas été enregistrés. Réessayez plus tard ou vérifiez la clé et la région. |
| `aiGateway.speech.testOk` | Application/SpeechAndCredentialHandlers.cs:157 (SpeechTestResultDto.Message) | 连接正常,密钥可用。 | Connection OK, the key works. | Connexion établie, la clé fonctionne. |
| `aiGateway.speech.testUnexpected` | Application/SpeechAndCredentialHandlers.cs:169 | Azure 未按预期响应,请稍后重试。 | Azure did not respond as expected. Please try again later. | Azure n’a pas répondu comme prévu. Veuillez réessayer plus tard. |
| `aiGateway.speech.invalidCredentialTitle` | Api/AiController.cs:139 (ProblemDetails title) | 密钥或区域无效 | Invalid key or region | Clé ou région invalide |
| `aiGateway.speech.verifyFailedNotSaved` | Api/AiController.cs:140 (fallback detail) | 凭据验证失败,未保存。 | Credential verification failed; nothing was saved. | La vérification des identifiants a échoué ; rien n’a été enregistré. |
| `aiGateway.credential.unknownKind` | Application/SpeechAndCredentialHandlers.cs:216 (internal service endpoint) | kind 只支持 llm / speech / search。 | kind must be llm, speech or search. | kind doit être llm, speech ou search. |

## B. Literals left in code (line numbers after migration)

| File:line (after migration) | Literal | Class |
|---|---|---|
| Application/AiHandlers.cs:152 | `"保存 LLM 凭据前的连通性验证失败"` | log — server log template (stays) |
| Application/AiHandlers.cs:309 | `"LLM 调用失败 purpose={Purpose}"` | log — server log template (stays) |
| Application/AiHandlers.cs:488 | `"备考数据源检索失败 source={Source} provider={Provider}"` | log — server log template (stays) |
| Application/AiHandlers.cs:512 | `$"Tavily 返回 {(int)resp.StatusCode}"` | internal exception message (caught by handlers → fixed localized text, or global handler; never sent to client) |
| Application/AiHandlers.cs:542 | `$"Serper 返回 {(int)resp.StatusCode}"` | internal exception message (caught by handlers → fixed localized text, or global handler; never sent to client) |
| Application/AiHandlers.cs:612 | `"视觉 OCR 调用失败(协议 {Protocol})"` | log — server log template (stays) |
| Application/AiHandlers.cs:649 | `"视觉 OCR 上游 {Status}:{Body}"` | log — server log template (stays) |
| Application/AiHandlers.cs:693 | `"视觉 OCR(anthropic)上游 {Status}:{Body}"` | log — server log template (stays) |
| Application/SpeechAndCredentialHandlers.cs:97 | `"保存语音凭据被 Azure 拒绝,未写库"` | log — server log template (stays) |
| Application/SpeechAndCredentialHandlers.cs:103 | `"保存语音凭据时 Azure 令牌端点不可达,未写库"` | log — server log template (stays) |
| Application/SpeechAndCredentialHandlers.cs:164 | `"测试候选语音凭据被 Azure 拒绝"` | log — server log template (stays) |
| Application/SpeechAndCredentialHandlers.cs:170 | `"测试语音凭据时 Azure 令牌端点不可达"` | log — server log template (stays) |
| Application/UserDataPurgeConsumer.cs:37 | `"AiGateway 账号清理完成 user={UserId} rows={Rows}"` | log — server log template (stays) |
| Infrastructure/Speech/AzureSpeechCredentialProbe.cs:30 | `"未提供可测试的密钥。"` | internal exception message (caught by handlers → fixed localized text, or global handler; never sent to client) |
| Infrastructure/Speech/AzureSpeechCredentialProbe.cs:31 | `"区域格式不合法。"` | internal exception message (caught by handlers → fixed localized text, or global handler; never sent to client) |
| Infrastructure/Speech/AzureSpeechCredentialProbe.cs:46 | `$"Azure 拒绝该密钥(HTTP {(int)resp.StatusCode})。"` | internal exception message (caught by handlers → fixed localized text, or global handler; never sent to client) |
| Infrastructure/Speech/AzureSpeechCredentialProbe.cs:48 | `$"Azure 令牌端点返回 {(int)resp.StatusCode}。"` | internal exception message (caught by handlers → fixed localized text, or global handler; never sent to client) |
| Infrastructure/Storage/AiKeyProvider.cs:67 | `"读取用户 {UserId} 的 LLM 配置失败,回退到环境变量/appsettings"` | log — server log template (stays) |
| Infrastructure/Persistence/AiGatewayDbSeeder.cs:37 | `"S03 结构迁移未开启(Migrations:S03SpeechEnabled=false),已跳过 speech_settings 建表与复制。"` | log — server log template (stays) |
| Infrastructure/Persistence/AiGatewayDbSeeder.cs:50 | `"凭据静态加密迁移完成:LLM {Llm} 行,搜索 {Search} 行,语音 {Speech} 行。请把 Credentials:ReencryptOnStartup 改回 f` | log — server log template (stays) |
| Infrastructure/Persistence/AiGatewayDbSeeder.cs:54 | `"AiGateway 数据库就绪(仅建表,不写入任何种子数据)"` | log — server log template (stays) |
| Domain/AiSetting.cs:70 | `"protocol 不能为空"` | internal exception message (caught by handlers → fixed localized text, or global handler; never sent to client) |
| Domain/AiSetting.cs:71 | `"model 不能为空"` | internal exception message (caught by handlers → fixed localized text, or global handler; never sent to client) |
| Localization/AiGatewayMessages.cs:64 | `$"缺少嵌入的消息资源 {resourceName}"` | internal exception message (startup resource check) |
