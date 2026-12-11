# S29 · Knowledge · CJK literal inventory

Slice: S29 backend message i18n (module review 2026-12). Service: `src/Services.Knowledge`.

**Translations are drafts.** The en, zh-CN and fr texts in `src/Services.Knowledge/Localization/Messages*.resx`
were written by Claude and still need owner (Forrest) review. zh-CN keeps the original wording.

How each literal is classified:

- **user-facing → migrated**: Error descriptions and FluentValidation messages. These now read from a
  message key, resolved in the request language (Accept-Language → en / zh-CN / fr, default en).
- **log**: structured log templates. Left as is.
- **LLM prompt**: none in this service.
- **other: internal**: domain guard exceptions (`ArgumentException` / `InvalidOperationException` in
  `Domain/`). Handlers check these conditions first and never return `ex.Message`; an escaped guard is a
  500 whose production detail is the shared `common.unexpected` text. Left as is.

Error `code` values are unchanged. Codes historically derived from Chinese text (`知识点.NotFound`,
`分类.NotFound`, `知识点建议.NotFound`, …) keep that text as a fixed legacy code.

## Counts

| Category | Literals |
|---|---|
| log | 9 |
| other: internal | 9 |
| user-facing → migrated | 64 |
| **Total** | **82** |

## Inventory

Line numbers refer to the base commit (`origin/develop-new-features` before this change).

| File:line | Literal (truncated) | Category | Key / reason |
|---|---|---|---|
| `Application/KnowledgeCategories.cs:98` | 未分类不能删除 | user-facing → migrated | `knowledge.category.protected` |
| `Application/KnowledgeCategories.cs:150` | 分类名不能为空 | user-facing → migrated | `knowledge.category.nameEmpty` |
| `Application/KnowledgeCategories.cs:151` | 分类名不超过 100 字符 | user-facing → migrated | `knowledge.category.nameTooLong100` |
| `Application/KnowledgeCategories.cs:154` | 分类已存在 | user-facing → migrated | `knowledge.category.exists` |
| `Application/KnowledgeCategories.cs:168` | 分类名不能为空 | user-facing → migrated | `knowledge.category.nameEmpty` |
| `Application/KnowledgeCategories.cs:169` | 分类名不超过 100 字符 | user-facing → migrated | `knowledge.category.nameTooLong100` |
| `Application/KnowledgeCategories.cs:173` | 分类 | user-facing → migrated | `knowledge.category.notFound` |
| `Application/KnowledgeCategories.cs:177` | 已存在同名分类,请使用合并 | user-facing → migrated | `knowledge.category.existsUseMerge` |
| `Application/KnowledgeCategories.cs:190` | 分类 | user-facing → migrated | `knowledge.category.notFound` |
| `Application/KnowledgeCategories.cs:201` | 不能合并到自身 | user-facing → migrated | `knowledge.category.mergeIntoSelf` |
| `Application/KnowledgeCategories.cs:208` | 分类 | user-facing → migrated | `knowledge.category.notFound` |
| `Application/KnowledgeCommandHandlers.cs:56` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:83` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:98` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:111` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:125` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:139` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:153` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:170` | 分类名不能为空 | user-facing → migrated | `knowledge.category.nameEmpty` |
| `Application/KnowledgeCommandHandlers.cs:174` | 分类名不超过 100 字符 | user-facing → migrated | `knowledge.category.nameTooLong100` |
| `Application/KnowledgeCommandHandlers.cs:189` | 分类名不能为空 | user-facing → migrated | `knowledge.category.nameEmpty` |
| `Application/KnowledgeCommandHandlers.cs:205` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:209` | 复习结果无效 | user-facing → migrated | `knowledge.review.invalidResult` |
| `Application/KnowledgeCommandHandlers.cs:231` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:234` | 掌握度无效 | user-facing → migrated | `knowledge.mastery.invalid` |
| `Application/KnowledgeCommandHandlers.cs:249` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeCommandHandlers.cs:252` | 不能关联自己 | user-facing → migrated | `knowledge.relation.self` |
| `Application/KnowledgeCommandHandlers.cs:255` | 关联的知识点不存在 | user-facing → migrated | `knowledge.relation.targetNotFound` |
| `Application/KnowledgeCommandHandlers.cs:258` | 关联类型无效 | user-facing → migrated | `knowledge.relation.invalidType` |
| `Application/KnowledgeCommandHandlers.cs:272` | 导入内容为空 | user-facing → migrated | `knowledge.import.empty` |
| `Application/KnowledgeCommandHandlers.cs:275` | 单次最多导入 500 条 | user-facing → migrated | `knowledge.import.tooMany500` |
| `Application/KnowledgeDedupHandlers.cs:118` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeDedupHandlers.cs:186` | 不能与自己合并 | user-facing → migrated | `knowledge.merge.self` |
| `Application/KnowledgeDedupHandlers.cs:189` | 要保留的知识点 | user-facing → migrated | `knowledge.item.keepNotFound` |
| `Application/KnowledgeDedupHandlers.cs:191` | 要合并的知识点 | user-facing → migrated | `knowledge.item.mergeNotFound` |
| `Application/KnowledgeDedupHandlers.cs:228` | 没有待导入的题目 | user-facing → migrated | `knowledge.import.noQuestions` |
| `Application/KnowledgeDedupHandlers.cs:231` | 单次最多导入 300 条 | user-facing → migrated | `knowledge.import.tooMany300` |
| `Application/KnowledgeQueryHandlers.cs:104` | 知识点 | user-facing → migrated | `knowledge.item.notFound` |
| `Application/KnowledgeSuggestions.cs:81` | status 只支持 pending / accepted / dismissed / all | user-facing → migrated | `knowledge.suggestion.badStatus` |
| `Application/KnowledgeSuggestions.cs:119` | 知识点建议 | user-facing → migrated | `knowledge.suggestion.notFound` |
| `Application/KnowledgeSuggestions.cs:122` | 该建议已处理 | user-facing → migrated | `knowledge.suggestion.alreadyDecided` |
| `Application/KnowledgeSuggestions.cs:128` | 分类 | user-facing → migrated | `knowledge.category.notFound` |
| `Application/KnowledgeSuggestions.cs:202` | 知识点建议 | user-facing → migrated | `knowledge.suggestion.notFound` |
| `Application/KnowledgeSuggestions.cs:203` | 该建议已处理 | user-facing → migrated | `knowledge.suggestion.alreadyDecided` |
| `Application/KnowledgeValidators.cs:48` | 分类名必填 | user-facing → migrated | `knowledge.category.nameRequired` |
| `Application/KnowledgeValidators.cs:50` | 分类名长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.category.nameMaxLength` |
| `Application/KnowledgeValidators.cs:66` | 公司名称长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.candidate.companyTooLong` |
| `Application/KnowledgeValidators.cs:68` | 轮次阶段长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.candidate.stageTooLong` |
| `Application/KnowledgeValidators.cs:78` | 标题长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.candidate.titleTooLong` |
| `Application/KnowledgeValidators.cs:80` | 分类长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.candidate.topicTooLong` |
| `Application/KnowledgeValidators.cs:82` | 子分类长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.candidate.subTopicTooLong` |
| `Application/KnowledgeValidators.cs:84` | 问题长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.candidate.questionTooLong` |
| `Application/KnowledgeValidators.cs:86` | 标签长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.candidate.tagsTooLong` |
| `Application/KnowledgeValidators.cs:88` | 导入键长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.candidate.clientKeyTooLong` |
| `Application/KnowledgeValidators.cs:100` | 复习结果只能是 Again / Hard / Good / Easy | user-facing → migrated | `knowledge.review.resultOptions` |
| `Application/TechStackLocalDataHandlers.cs:135` | 分类名必填 | user-facing → migrated | `knowledge.category.nameRequired` |
| `Application/TechStackLocalDataHandlers.cs:137` | 分类名长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `knowledge.category.nameMaxLength` |
| `Application/TechStackLocalDataHandlers.cs:148` | 一次导入的分类数过多 | user-facing → migrated | `knowledge.category.tooManyImported` |
| `Application/TechStackLocalDataHandlers.cs:150` | 分类名不超过 100 字符 | user-facing → migrated | `knowledge.category.nameTooLong100` |
| `Application/TechStackLocalDataHandlers.cs:160` | 一次导入的复习天数过多 | user-facing → migrated | `knowledge.review.tooManyDays` |
| `Application/TechStackLocalDataHandlers.cs:165` | 日期必须是 YYYY-MM-DD 格式的真实日历日 | user-facing → migrated | `knowledge.review.invalidDate` |
| `Application/TechStackLocalDataHandlers.cs:168` | 单日复习次数须在 1..100000 | user-facing → migrated | `knowledge.review.dailyCountRange` |
| `Application/TechStackLocalDataHandlers.cs:199` | 分类名不能为空 | user-facing → migrated | `knowledge.category.nameEmpty` |
| `Application/TechStackLocalDataHandlers.cs:229` | 分类创建与并发请求冲突,请刷新后重试 | user-facing → migrated | `knowledge.category.createConflict` |
| `Application/UserDataPurgeConsumer.cs:38` | Knowledge 账号清理完成 user={UserId} rows={Rows} | log | structured log template |
| `Application/WeakQuestionsIdentifiedConsumer.cs:69` | 弱题建议入库:轮次 {RoundId} 新增 {Added} 条(收到 {Total} 条) | log | structured log template |
| `Infrastructure/Persistence/KnowledgeDbSeeder.cs:27` | Knowledge 数据库就绪(仅建表,不写入任何种子数据) | log | structured log template |
| `Infrastructure/Services/KnowledgeItemLifecyclePublisher.cs:39` | 新建/恢复的条目 {Id} 不存在,跳过集成事件 | log | structured log template |
| `Infrastructure/Services/KnowledgeItemLifecyclePublisher.cs:45` | 条目进入集合 ItemId={Id} Topic={Topic} Mastery={Mastery} | log | structured log template |
| `Infrastructure/Services/KnowledgeItemLifecyclePublisher.cs:58` | 被删除的条目 {Id} 不存在,跳过集成事件 | log | structured log template |
| `Infrastructure/Services/KnowledgeItemLifecyclePublisher.cs:64` | 条目删除 ItemId={Id} Topic={Topic} Mastery={Mastery} | log | structured log template |
| `Infrastructure/Services/KnowledgeMasteryChangedPublisher.cs:24` | 掌握度变化 ItemId={Id} {Prev} → {Now} | log | structured log template |
| `Infrastructure/Services/KnowledgeMasteryChangedPublisher.cs:35` | 掌握度变化的条目 {Id} 不存在,跳过集成事件 | log | structured log template |
| `Domain/KnowledgeAggregate.cs:42` | 知识点标题不能为空 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |
| `Domain/KnowledgeAggregate.cs:43` | 知识点分类不能为空 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |
| `Domain/KnowledgeAggregate.cs:163` | 分类 ID 不能为空 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |
| `Domain/KnowledgeAggregate.cs:209` | 知识点标题不能为空 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |
| `Domain/KnowledgeAggregate.cs:374` | 知识点不能关联自己 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |
| `Domain/KnowledgeAggregate.cs:406` | 引用地址不能为空 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |
| `Domain/KnowledgeCategory.cs:46` | 分类名不能为空 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |
| `Domain/KnowledgeSuggestion.cs:29` | 用户 ID 不能为空 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |
| `Domain/KnowledgeSuggestion.cs:30` | 题目不能为空 | other: internal | domain guard exception; handlers validate first and never surface ex.Message (prod 500 detail is the generic common.unexpected) |

## Message keys (drafts for owner review)

Status of every row: **draft, awaiting owner review**.

| Key | en | zh-CN | fr |
|---|---|---|---|
| `knowledge.item.notFound` | Knowledge item not found. | 知识点不存在 | Fiche de connaissance introuvable. |
| `knowledge.item.keepNotFound` | The knowledge item to keep was not found. | 要保留的知识点不存在 | La fiche de connaissance à conserver est introuvable. |
| `knowledge.item.mergeNotFound` | The knowledge item to merge was not found. | 要合并的知识点不存在 | La fiche de connaissance à fusionner est introuvable. |
| `knowledge.category.notFound` | Category not found. | 分类不存在 | Catégorie introuvable. |
| `knowledge.category.protected` | The Uncategorized category cannot be deleted. | 未分类不能删除 | La catégorie « Non classé » ne peut pas être supprimée. |
| `knowledge.category.nameEmpty` | Category name cannot be empty. | 分类名不能为空 | Le nom de la catégorie ne peut pas être vide. |
| `knowledge.category.nameTooLong100` | Category name must be 100 characters or fewer. | 分类名不超过 100 字符 | Le nom de la catégorie ne doit pas dépasser 100 caractères. |
| `knowledge.category.exists` | This category already exists. | 分类已存在 | Cette catégorie existe déjà. |
| `knowledge.category.existsUseMerge` | A category with this name already exists. Use merge instead. | 已存在同名分类,请使用合并 | Une catégorie portant ce nom existe déjà. Utilisez plutôt la fusion. |
| `knowledge.category.mergeIntoSelf` | A category cannot be merged into itself. | 不能合并到自身 | Une catégorie ne peut pas être fusionnée avec elle-même. |
| `knowledge.category.nameRequired` | Category name is required. | 分类名必填 | Le nom de la catégorie est obligatoire. |
| `knowledge.category.nameMaxLength` | Category name must be {MaxLength} characters or fewer. | 分类名长度不能超过 {MaxLength} 个字符 | Le nom de la catégorie ne doit pas dépasser {MaxLength} caractères. |
| `knowledge.category.createConflict` | Creating the category conflicted with a concurrent request. Refresh and try again. | 分类创建与并发请求冲突,请刷新后重试 | La création de la catégorie est entrée en conflit avec une requête simultanée. Actualisez puis réessayez. |
| `knowledge.category.tooManyImported` | Too many categories in one import. | 一次导入的分类数过多 | Trop de catégories dans une seule importation. |
| `knowledge.review.invalidResult` | Invalid review result. | 复习结果无效 | Résultat de révision invalide. |
| `knowledge.review.resultOptions` | The review result must be Again, Hard, Good or Easy. | 复习结果只能是 Again / Hard / Good / Easy | Le résultat de révision doit être Again, Hard, Good ou Easy. |
| `knowledge.review.tooManyDays` | Too many review days in one import. | 一次导入的复习天数过多 | Trop de jours de révision dans une seule importation. |
| `knowledge.review.invalidDate` | The date must be a real calendar day in YYYY-MM-DD format. | 日期必须是 YYYY-MM-DD 格式的真实日历日 | La date doit être un jour réel au format AAAA-MM-JJ. |
| `knowledge.review.dailyCountRange` | Daily review count must be between 1 and 100000. | 单日复习次数须在 1..100000 | Le nombre de révisions par jour doit être compris entre 1 et 100000. |
| `knowledge.mastery.invalid` | Invalid mastery level. | 掌握度无效 | Niveau de maîtrise invalide. |
| `knowledge.relation.self` | An item cannot be related to itself. | 不能关联自己 | Une fiche ne peut pas être liée à elle-même. |
| `knowledge.relation.targetNotFound` | The related knowledge item does not exist. | 关联的知识点不存在 | La fiche de connaissance liée n’existe pas. |
| `knowledge.relation.invalidType` | Invalid relation type. | 关联类型无效 | Type de relation invalide. |
| `knowledge.import.empty` | Nothing to import. | 导入内容为空 | Rien à importer. |
| `knowledge.import.tooMany500` | You can import at most 500 items at a time. | 单次最多导入 500 条 | Vous pouvez importer au maximum 500 éléments à la fois. |
| `knowledge.import.noQuestions` | There are no questions to import. | 没有待导入的题目 | Aucune question à importer. |
| `knowledge.import.tooMany300` | You can import at most 300 items at a time. | 单次最多导入 300 条 | Vous pouvez importer au maximum 300 éléments à la fois. |
| `knowledge.merge.self` | An item cannot be merged with itself. | 不能与自己合并 | Une fiche ne peut pas être fusionnée avec elle-même. |
| `knowledge.suggestion.badStatus` | status must be pending, accepted, dismissed or all. | status 只支持 pending / accepted / dismissed / all | status doit valoir pending, accepted, dismissed ou all. |
| `knowledge.suggestion.notFound` | Knowledge suggestion not found. | 知识点建议不存在 | Suggestion de connaissance introuvable. |
| `knowledge.suggestion.alreadyDecided` | This suggestion has already been handled. | 该建议已处理 | Cette suggestion a déjà été traitée. |
| `knowledge.candidate.companyTooLong` | Company name must be {MaxLength} characters or fewer. | 公司名称长度不能超过 {MaxLength} 个字符 | Le nom de l’entreprise ne doit pas dépasser {MaxLength} caractères. |
| `knowledge.candidate.stageTooLong` | Round stage must be {MaxLength} characters or fewer. | 轮次阶段长度不能超过 {MaxLength} 个字符 | L’étape du tour ne doit pas dépasser {MaxLength} caractères. |
| `knowledge.candidate.titleTooLong` | Title must be {MaxLength} characters or fewer. | 标题长度不能超过 {MaxLength} 个字符 | Le titre ne doit pas dépasser {MaxLength} caractères. |
| `knowledge.candidate.topicTooLong` | Category must be {MaxLength} characters or fewer. | 分类长度不能超过 {MaxLength} 个字符 | La catégorie ne doit pas dépasser {MaxLength} caractères. |
| `knowledge.candidate.subTopicTooLong` | Subcategory must be {MaxLength} characters or fewer. | 子分类长度不能超过 {MaxLength} 个字符 | La sous-catégorie ne doit pas dépasser {MaxLength} caractères. |
| `knowledge.candidate.questionTooLong` | Question must be {MaxLength} characters or fewer. | 问题长度不能超过 {MaxLength} 个字符 | La question ne doit pas dépasser {MaxLength} caractères. |
| `knowledge.candidate.tagsTooLong` | Tags must be {MaxLength} characters or fewer. | 标签长度不能超过 {MaxLength} 个字符 | Les étiquettes ne doivent pas dépasser {MaxLength} caractères. |
| `knowledge.candidate.clientKeyTooLong` | Import key must be {MaxLength} characters or fewer. | 导入键长度不能超过 {MaxLength} 个字符 | La clé d’importation ne doit pas dépasser {MaxLength} caractères. |
