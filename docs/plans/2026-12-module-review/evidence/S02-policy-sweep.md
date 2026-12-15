# S02 策略 sweep（端点策略 vs 默认 User 角色）

生成依据：`grep 'Policy = PermissionPolicy.Prefix + Permissions.*' src/Services.*/Api`，在 develop 上（PR #18 与 S02 测试合并之后）。
User 角色当前权限：JobsRead/Write、InterviewsRead/Write/Analyze、KnowledgeRead/Write、MockRead、MockAnswer、AnalyticsRead、SettingsWrite。

> **2026-12-13 更新(PR #144,Forrest 决定)**:`User` 角色已加 `mock.manage`,下文把练习素材/分类列为"管理员/策展专用"的结论已作废。素材按 UserId 隔离。

## 1. User 角色已覆盖的全部端点
Interviews（InterviewsRead/Write/Analyze）、Jobs（JobsRead/Write）、Knowledge（KnowledgeRead/Write）、Assessment MockRead/MockAnswer、AiGateway SettingsWrite 与 JobsWrite、Analytics AnalyticsRead。

## 2. User 角色拿不到的端点（已逐类确认）

| 类别 | 权限 | 端点 | 结论 |
|---|---|---|---|
| 管理：用户 | AdminUsersRead/Write | Identity AuthController（用户列表、封禁等 6 个） | 管理员专用，保留 |
| 管理：角色 | AdminRolesWrite | Identity AuthController（3 个） | 管理员专用，保留 |
| 管理：审计 | AdminAuditRead | Identity AuthController（1 个） | 管理员专用，保留 |
| 管理：系统 | AdminSystemWrite | Jobs backfill-logos（1 个） | 管理员专用，保留 |
| 服务回写 | AnalyticsWrite | Analytics ability / rebuild / reset（3 个） | 仅服务账号（Worker、Analytics 内部）使用，保留 |
| 题库策展 | MockManage | Assessment：素材树保存、素材标记/恢复、分类新增/改名/排序/挂接、影子行、录音编辑、加题、人工评分、语音与 TTS 测试（约 13 个） | 题库是共享策展资产，保留；用户自有设置已迁到 SettingsWrite |
| 分析 | InterviewsAnalyze 之外的 Analyze | 无 | — |

## 3. 本次 S02 的变更（自有数据与设置）
- 新增 `settings.write`，授予 User、PowerUser；Admin 为全量。
- Assessment 自有数据删除（会话、分类、录音）：MockManage → MockAnswer。
- Assessment `speech/settings` PUT、`speech/test-credential`：→ SettingsWrite。
- AiGateway settings PUT/DELETE、prep-sources PUT、test-credential：→ SettingsWrite；两个 GET 改为仅登录。
- Interviews、Knowledge 删除：InterviewsDelete / KnowledgeDelete → *Write（PR #17）。

## 4. 未解释的缺口
无。上表之外不存在 User 角色被拒的端点。

## 5. 测试证据
- Interviews 删除 WAF：`DeleteAuthorizationApiTests`（4 例，PR #24）
- Knowledge 删除 WAF：`KnowledgeDeleteAuthorizationApiTests`（4 例，PR #25）
- 策略反射：Interviews/Knowledge `OwnDataDeletePolicyTests`，AiGateway `SettingsPolicyTests`，Assessment `AssessmentEndpointPermissionsTests`
- AiGateway 与 Assessment 设置写入的 WAF 测试：**未补**（见 S02 完成标准）。

## 5. 更正(2026-12-13,所有者决定)
第 2 节"题库策展"行的依据不成立:练习素材、分类、会话都带 UserId 且查询按用户过滤,并非共享资产。User 角色现授予 `mock.manage`,管理自己的素材库;端点策略未改。系统角色权限在 Identity 启动时同步,已登录用户在访问令牌刷新后生效。
