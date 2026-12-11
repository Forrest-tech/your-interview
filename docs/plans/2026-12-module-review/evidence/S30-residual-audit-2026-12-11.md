# S30 残留导入端点审计(2026-12-11)

> 仅分类,未删除任何端点。方法:`grep` 后端 `[Http*]` 路由属性(`src/Services.*`),再 `grep -F` 前端 `web/src`(排除 spec)定位调用方。

## 结论

- **当前没有任何一个端点可以按 S30 计划直接删除。**
- S30 列出的 8 个导入端点,全部被仍在运行的前端「本地旧数据一次性导入」路径调用。删除前必须先完成 PLAN.md 的 P9 门禁:「每个浏览器和设备在 Local data status 中显示 imported」(Forrest 操作,当前未勾选,`evidence/` 下也没有对应证据文件)。
- 在 P9 完成前,这些端点仍然承载真实用户数据路径(尚未导入的浏览器里的 localStorage 旧数据)。
- 另有若干端点不在 S30 范围内(实时功能或运维工具),应保留,或由 owner 另行决定。

## 一、S30 列出的 8 个导入端点

| # | 端点 | 后端位置 | 前端调用方 | 仍依赖真实用户数据? | 按 S30 可删? |
|---|---|---|---|---|---|
| 1 | `POST /api/jobs/favorites/import` | `Services.Jobs/Api/JobsController.cs:948` | `core/api/jobs-api.service.ts:374` `importFavorites` ← `tracker-preferences.service.ts:219`(`ensureFavoritesLoaded`) | 是。本地有收藏且 `FAV_IMPORTED_KEY` 未打标时触发 | 否,需 owner(P9 后) |
| 2 | `POST /api/jobs/applications/{id}/questions/import` | `JobsController.cs:1049` | `jobs-api.service.ts:397` `importQuestions` ← `tracker-preferences.service.ts:277`(`loadQuestions`,按投递逐条) | 是。按投递 id 的 imported 标记 | 否,需 owner(P9 后) |
| 3 | `POST /api/jobs/preferences/import` | `JobsController.cs:977`(S16) | `jobs-api.service.ts:413` `importPreferences` ← `tracker-preferences.service.ts:102`(`ensurePreferencesLoaded`) | 是。本地目标值或「不再提示」未打标 | 否,需 owner(P9 后) |
| 4 | `POST /api/interviews/star-stories/import` | `Services.Interviews/Api/InterviewsController.cs:764` | `playbook-local.service.ts:74` ← `ensureStarStoriesLoaded`(`playbook.component.ts:257`) | 是 | 否,需 owner(P9 后) |
| 5 | `POST /api/interviews/legacy-debriefs/import` | `InterviewsController.cs:790` | `playbook-local.service.ts:155` ← `importLegacyOnce`(`playbook.component.ts:258`) | 是 | 否,需 owner(P9 后) |
| 6 | `POST /api/interviews/legacy-pasted/import` | `InterviewsController.cs:811` | `playbook-local.service.ts:160` ← `importLegacyOnce` | 是 | 否,需 owner(P9 后) |
| 7 | `POST /api/knowledge/custom-categories/import` | `Services.Knowledge/Api/KnowledgeController.cs:386` | `techstack-local.service.ts:222`(`ensureLoaded` 链路,`techstack.component.ts:425`) | 是。`ts.customCategories` 本地存量 | 否,需 owner(P9 后) |
| 8 | `POST /api/knowledge/review-activity/import` | `KnowledgeController.cs:398` | `techstack-local.service.ts:244` `importActivityIfNeeded`(`:117`) | 是。`ts.reviewActivity` 本地存量 | 否,需 owner(P9 后);S18 也明确要求保留到 S30 |

补充说明:

- 第 7 项的同一控制器上还有 `custom-categories` 的 GET/PUT/DELETE 端点,前端仍在调用(`techstack-local.service.ts:106,155,170,200,203`)。S30 §4 计划删除这些 CRUD 端点,但它们目前仍是分类功能的主路径。**在 S19/S28 把分类读写迁到替代端点之前,不可删除。**
- 第 4 至 6 项对应的 GET(`GET /api/interviews/legacy-debriefs`、`GET /api/interviews/legacy-pasted`,`InterviewsController.cs:777,802`)前端无调用方。S30 §3 要求保留 legacy 两表为只读,因此这两个 GET 应保留。

## 二、其他仍存在的导入类端点(不在 S30 的 8 个之内)

| 端点 | 位置 | 前端调用方 | 分类 | 处理建议 |
|---|---|---|---|---|
| `POST /api/jobs/applications/bulk-import` | `JobsController.cs:314` | 无(web/src 中无调用) | **保留**。S30 §4 明确把它作为备份恢复的导入通道(「Import goes through the existing bulk-import (JobsController.cs:309)」) | 不删 |
| `GET /api/interviews/mailbox/imports` | `Services.Interviews/Api/MailboxController.cs:196` | `interviews-api.service.ts:177` ← `features/settings/mailbox-setting.component.ts:119` | **保留**。这是邮箱同步运行记录的实时读取,与 S30 的「旧数据导入」无关 | 不删 |
| `POST /api/knowledge/import-candidates` | `KnowledgeController.cs:119` | `knowledge-api.service.ts:93` ← `qa-import.component.ts:203`、`prep-report.component.ts:778` | **保留**。当前功能路径,非遗留 | 不删 |
| `POST /api/knowledge/import` | `KnowledgeController.cs:407` | 无 | 不在 S30 范围。通用批量题目导入,前端当前无调用。需 owner 决定是否仍保留 | 需 owner |
| `POST users/import`(Logto 回滚重导) | `Services.Identity/Api/LogtoAdminController.cs:139` | 无 | 运维回滚工具(灰度回滚时按映射表重建账号),不是 localStorage 旧数据导入,不在 S30 范围 | 需 owner;不随 S30 删除 |

## 三、需要 owner 处理的事项

1. **完成 P9 门禁**:在每个使用过的浏览器和设备上确认 Local data status 显示 imported,并留存证据(截图或行数对账)。没有这一步,第 1 至 8 项都不能删。
2. 确认 P9 之后,8 个 S30 端点可以按上表依次删除,并同步删除 shim 服务(`PlaybookLocalService`、`TechStackLocalService`、`TrackerPreferencesService` 中的导入分支)。
3. 第 7 项的 custom-categories CRUD 端点需要先由 S19/S28 完成替代,之后才能进入 S30 删除范围。
4. 「其他仍存在的导入类端点」中的 `knowledge/import` 与 Logto `users/import`:不在 S30 范围内,是否保留由 owner 决定。
5. 文档漂移:`playbook-local.service.ts` 文件头注释写「Tracker 备份导出仍读这些键」,但 `tracker.component.ts:313` 已改为走后端 `/api/jobs/backup` 与 `/api/interviews/backup`,不再读 localStorage。该注释应在 S31 中修正。

## 四、本次审计未做的事

- 没有在任何浏览器中检查 imported 标记(需要 Forrest 在真实浏览器中操作)。
- 没有查询数据库行数(本次只做代码与调用方分类)。
