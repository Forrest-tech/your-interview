# S18 独立验收证据（remove hidden and dead parts）

- 验收对象：`origin/develop-new-features` tip `0dafd41`（Merge PR #32）
- 验收方式：独立会话，在 `verify/s18-evidence` 工作树（基于上述 tip）执行；**未修改任何产品代码**
- 对照清单：`docs/plans/2026-12-module-review/S18-remove-hidden-dead-parts.md` §9 Done when

## 0. 前置：PR #22–#32 已并入

`git log --merges origin/develop-new-features` 含以下 11 个合并提交：
#22 remove-dead-parts, #23 ui-hidden, #27 ticket166, #28 ticket174, #30 actions-cleanup, #31 reviewactivity, #32 i18n-cleanup；
另有 #24/#25/#26/#29 为 S02 相关，属同一 tip 历史。**结论：PASS**（#22–#32 全部已合入）。

## 1. Done-when 逐条结论

| # | Done-when | 结论 | 依据 |
|---|---|---|---|
| 1 | 票 166、174、138 的 UI 与代码路径已删；hide-flag 不再存在 | **FAIL（字面口径）** | 三个点名开关已删（见 §2 grep，命中 0）。但 `web/src` 仍有 10 个 `hide*` 开关（见 §3.1），分属 `playbook-detail.component.ts:232-240`、`redesign/round/round-card.component.ts:286-294`、`redesign/round/materials-list.component.ts:495`。spec 未明确这些是否在 S18 范围内，需要决定。 |
| 2 | 5 个死端点、action 端点、review-activity record/GET 已删 | **PASS** | `InterviewsController.cs` 无 `actions` 路由；5 个端点路径（analysis/trend、pass-probability、offer-probability、question-candidates、questions/{}/history）在非测试代码中 0 命中；`review-activity` 仅剩 `KnowledgeController.cs:313` 的 `review-activity/import`（按 spec 保留）。 |
| 3 | 2 个未使用的 dialog 已删 | **PASS** | `guidance-input-dialog.component` 与 `paste-text-dialog.component` 文件均不存在，`web/src` 无引用。 |
| 4a | E2E specs 退役 | **PASS** | `web/e2e/t81-playbook-round-todo.spec.ts`、`t81-techstack-review-heatmap.spec.ts` 均不存在。 |
| 4b | i18n 键清理 | **NOT VERIFIED** | 粗筛脚本（§3.4）得到 143 个候选，但多数疑似动态拼接键（如 `'ts.mastery.' + …`、`pb.v2.p.fw.*`），粗筛不可作为结论。spec 要求的"逐键脚本"未形成可信结果。 |
| 5 | 存量数据未动（前后行数作证） | **NOT VERIFIED** | 无改动前基线快照，无法做 before/after；未对 5432 库做查询（见 §4）。 |
| 6 | CI 绿、覆盖率门已处理 | **NOT VERIFIED** | `gh run list`：tip `#32` 的 CI 仍在 `in_progress`；`#31` 的 push 级 CI 为 `cancelled`；未查到覆盖率门结果。本地测试全绿（见 §2），但不能代替 CI。 |

## 2. 命令与输出

### 2.1 .NET 测试（测试库 5434，`scripts/dotnet-in-docker.sh test`）

```
src/Services.Interviews.Tests : Passed!  - Failed: 0, Passed: 576, Skipped: 0, Total: 576
src/Services.Knowledge.Tests  : Passed!  - Failed: 0, Passed: 168, Skipped: 0, Total: 168
src/Services.Gateway.Tests    : Passed!  - Failed: 0, Passed: 7,   Skipped: 0, Total: 7
```
三项退出码均为 0。测试库容器 `yourinterview-postgres-test` 0.0.0.0:5434 已在运行。

### 2.2 Web（`web/`，`npm ci` 后）

- `npx tsc --noEmit`：退出码 0，无输出。
- `npx jest --ci`：`Test Suites: 68 passed, 68 total`；`Tests: 1175 passed, 1175 total`。
- `npx ng build`：退出码 0，`Application bundle generation complete`。仅有既有 NG8102/NG8107 警告。

## 3. 残留引用 grep（代码与模板，排除 docs / node_modules / bin / obj）

### 3.1 字面要求的 6 个标识符

| 标识符 | 代码命中 |
|---|---|
| hideReviewTodos | 0 |
| hidePrepInputs | 0 |
| showReviewHeatmap | 0 |
| review-activity/record | 0 |
| createAction | 0 |
| listReviewActivity | 0 |

**注**：`recordReview` 的 grep 仅命中两处**注释**（`src/Services.Knowledge/Domain/TechStackLocalData.cs:38`、`web/src/app/core/api/techstack-local.helpers.ts:28`），文本为 `recordReviewActivity` 的历史说明，非调用。`actions` 端点 0 命中。

另：`web/src` 中仍有 `hideStatusBadge`、`hideTrackAddRound`、`hideOpenJd`、`hideFootDelete`、`hideEditBasic`、`hideCalBar`、`hideMatActions`、`hideLocation`、`hideTabCounts`、`hideMatDelete`（见 §1 第 1 行）。

### 3.2 docs 中的命中（仅文档，不计代码残留）

`docs/fix-program/FIX-STATUS.md` 与 `docs/plans/...S18...md` 中仍有上述标识符，为台账历史与计划文本，不属于代码残留。

### 3.3 `actions` 字样

`src/Services.Interviews/Infrastructure/Persistence/InterviewsDbContext.cs:311` 的 `e.ToTable("actions")` 与各 Migration 的 `b.ToTable("actions", "interviews")` 属于实体映射与迁移历史，spec §4 明确保留（S08 purge 仍需要）。

### 3.4 i18n 粗筛（非结论）

`i18n.service.ts` 共 2094 个形如 `'a.b.c':` 的键，粗筛在 `web/src` 中未找到字面引用的有 143 个（见 §1 第 4b 行，原因为动态拼接）。

## 4. 行数证据（Done-when 第 5 条）

- 测试库（5434）可达，但它是测试库，没有改动前基线快照，因此**无法**给出 before/after。
- 开发/真实库（5432）TCP 可达。本次验收**未查询**该库：仓库的 `scripts/dotnet-in-docker.sh` 明确规定测试工具不得连接 5432，且没有改动前的快照，只取一次"后"的数字不构成证据。
- 因此 `interviews actions`、`review_activities`、`tech_stack_categories` 三项行数**未报告任何数字**。
- 代码改动按 spec 定义为数据无关（不删表、不删列），但这一点**未经行数验证**。

## 5. 汇总

- 功能性测试与构建：全部通过（.NET 3 个项目、Jest、tsc、ng build）。
- 失败/未决项：
  1. **FAIL（字面）**：`hide*` 开关仍有 10 个，需要用户/计划作者裁定是否属于 S18 范围。
  2. **NOT VERIFIED**：i18n 键清理（需要能处理动态键的脚本）。
  3. **NOT VERIFIED**：存量数据行数前后对比（缺少改动前基线）。
  4. **NOT VERIFIED**：CI 绿与覆盖率门（tip 的 CI 仍在运行；#31 的 CI 为 cancelled）。
