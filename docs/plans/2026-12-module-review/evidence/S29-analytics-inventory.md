# S29 · Analytics — CJK literal inventory and migration

Base commit: `2d2e67eb` (develop-new-features). Scope: `src/Services.Analytics/**/*.cs` (excluding `obj/`, `bin/`, `Migrations/`); comments excluded.

> **Translations are drafts.** The `en` and `fr` texts below are drafts for owner review (spec §10/§11); zh is the original wording.

## Summary

| Class | Literals | Action |
|---|---|---|
| User-facing (FluentValidation `WithMessage`, `Error.Unexpected` descriptions returned as ProblemDetails `detail`, `ReconcileReportDto.PipelineNote`) | 8 | **Migrated** → 7 keys in `src/Services.Analytics/Localization/Messages{,.zh-CN,.fr}.resx` |
| Log templates (consumers, truth-source clients, seeder, purge) | 21 | kept |
| LLM prompts | 0 | n/a (Analytics calls no LLM) |

Base total: 29 CJK literals. Insight texts were already code-based (`InsightFactory` emits codes the frontend localises), so they are not in this table.

## Decisions
- Same mechanism as Assessment / Identity / Interviews: `AnalyticsMessages` renders at error-creation time in `RequestLanguage`, `MessageKey` stays null, codes unchanged (`Server.Unexpected` for the four truth-source failures).
- `MasteryReconciliation.PipelineNote` changes from a `const` to a property rendered per request.
- **No not-found path exists in Analytics** (read-model queries return empty 200 results, never 404). The per-service API test therefore covers the FluentValidation failures (radar `source`, funnel `from`/`to`) and the service's own 500 "truth source unreachable" error under `Accept-Language: fr`, instead of inventing a 404.

## A. Migrated keys (zh = original text; en/fr = drafts)

| Key | Source (base 2d2e67eb) | zh (original text) | en (draft) | fr (draft) |
|---|---|---|---|---|
| `analytics.ability.unknownSource` | Application/AbilityTrend.cs:86, Application/AnalyticsHandlers.cs:216 (FluentValidation) | 未知能力来源 | Unknown ability source. | Source de compétence inconnue. |
| `analytics.funnel.fromAfterTo` | Application/FunnelHandlers.cs:45 (FluentValidation) | from 不能晚于 to | 'from' cannot be later than 'to'. | « from » ne peut pas être postérieur à « to ». |
| `analytics.reconcile.knowledgeUnavailable` | Application/ProjectionReconciliation.cs:191 (Error.Unexpected → 500 detail) | Knowledge 真源不可达或返回不完整,对账中止(投影未做任何改动) | The Knowledge source is unreachable or returned incomplete data. Reconciliation was aborted (the projection was not changed). | La source Knowledge est inaccessible ou a renvoyé des données incomplètes. Le rapprochement a été interrompu (la projection n’a pas été modifiée). |
| `analytics.reconcile.jobsUnavailable` | Application/ProjectionReconciliation.cs:197 | Jobs 投递历史不可达,对账中止(投影未做任何改动) | The Jobs application history is unreachable. Reconciliation was aborted (the projection was not changed). | L’historique des candidatures Jobs est inaccessible. Le rapprochement a été interrompu (la projection n’a pas été modifiée). |
| `analytics.rebuild.knowledgeUnavailable` | Application/ProjectionReconciliation.cs:256 | Knowledge 真源不可达或返回不完整,重建中止(投影未做任何改动) | The Knowledge source is unreachable or returned incomplete data. The rebuild was aborted (the projection was not changed). | La source Knowledge est inaccessible ou a renvoyé des données incomplètes. La reconstruction a été interrompue (la projection n’a pas été modifiée). |
| `analytics.rebuild.jobsUnavailable` | Application/ProjectionReconciliation.cs:262 | Jobs 投递历史不可达,重建中止(投影未做任何改动) | The Jobs application history is unreachable. The rebuild was aborted (the projection was not changed). | L’historique des candidatures Jobs est inaccessible. La reconstruction a été interrompue (la projection n’a pas été modifiée). |
| `analytics.reconcile.pipelineNote` | Application/ProjectionReconciliation.cs:75 (ReconcileReportDto.PipelineNote, user-visible DTO string) | PipelineSnapshot 为状态流转事件逐日增量(累计到达)口径,与 Jobs 当前状态计数天然不同口径,不在本对账可比范围(见 replica/analytics-spec.md)。 | PipelineSnapshot counts status-transition events as daily increments (cumulative arrivals), which by design differs from the Jobs current-status counts, so it is outside the scope of this reconciliation (see replica/analytics-spec.md). | PipelineSnapshot compte les événements de changement de statut en incréments quotidiens (arrivées cumulées), ce qui diffère par conception des décomptes par statut actuel de Jobs ; il est donc hors du périmètre de ce rapprochement (voir replica/analytics-spec.md). |

## B. Literals left in code (line numbers after migration)

| File:line (after migration) | Literal | Class |
|---|---|---|
| Application/EventConsumers.cs:33 | `"事件 {EventId} 已处理过,跳过"` | log — server log template (stays) |
| Application/EventConsumers.cs:207 | `"未知投递状态 {Status},不计入漏斗"` | log — server log template (stays) |
| Application/EventConsumers.cs:247 | `"真实面试分析完成 Entry={Entry} 已写入六维中非空维度"` | log — server log template (stays) |
| Application/EventConsumers.cs:272 | `"模拟题评分 Session={Session} Question={Question} 口语维度{Measured}"` | log — server log template (stays) |
| Application/EventConsumers.cs:273 | `"已计入"` | log — server log template (stays) |
| Application/EventConsumers.cs:273 | `"跳过(文本作答)"` | log — server log template (stays) |
| Application/KnowledgeItemDeletedConsumer.cs:35 | `"条目删除但台账无此条目,分布不动 Item={Item} Topic={Topic} Mastery={Mastery}"` | log — server log template (stays) |
| Application/KnowledgeItemDeletedConsumer.cs:57 | `"条目删除已移出台账 Item={Item} Topic={Topic} Bucket={Bucket}"` | log — server log template (stays) |
| Application/UserDataPurgeConsumer.cs:40 | `"Analytics 账号清理完成 user={UserId} rows={Rows}"` | log — server log template (stays) |
| Infrastructure/Persistence/AnalyticsDbSeeder.cs:27 | `"Analytics 数据库就绪(仅建表,不写入任何种子数据)"` | log — server log template (stays) |
| Infrastructure/Services/HttpKnowledgeTruthSource.cs:33 | `"对账/重建缺少调用方 Authorization 头,无法向 Knowledge 取真源"` | log — server log template (stays) |
| Infrastructure/Services/HttpKnowledgeTruthSource.cs:53 | `"Knowledge 真源请求失败 HTTP {Status}"` | log — server log template (stays) |
| Infrastructure/Services/HttpKnowledgeTruthSource.cs:77 | `"Knowledge 真源读取异常,对账/重建中止"` | log — server log template (stays) |
| Infrastructure/Services/HttpKnowledgeTruthSource.cs:81 | `"Knowledge 真源分页未拉满(已拉 {Count} 条),对账/重建中止"` | log — server log template (stays) |
| Infrastructure/Services/JobsClients.cs:36 | `"未配置服务账号(ServiceAccount:Email/Password),无法取 Jobs 投递历史"` | log — server log template (stays) |
| Infrastructure/Services/JobsClients.cs:46 | `"服务账号登录失败 HTTP {Status}"` | log — server log template (stays) |
| Infrastructure/Services/JobsClients.cs:63 | `"获取服务账号令牌失败"` | log — server log template (stays) |
| Infrastructure/Services/JobsClients.cs:101 | `"Jobs 投递历史请求失败 HTTP {Status}"` | log — server log template (stays) |
| Infrastructure/Services/JobsClients.cs:120 | `"Jobs 投递历史读取异常,重建中止"` | log — server log template (stays) |
| Infrastructure/Services/JobsClients.cs:151 | `"Jobs stats 请求失败 HTTP {Status},漏斗 current 置空"` | log — server log template (stays) |
| Infrastructure/Services/JobsClients.cs:169 | `"Jobs stats 读取异常,漏斗 current 置空"` | log — server log template (stays) |
| Localization/AnalyticsMessages.cs:64 | `$"缺少嵌入的消息资源 {resourceName}"` | internal exception message (startup resource check) |
