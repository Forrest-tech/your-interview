# helpers-specs 本机验证（2026-12-16）

分支 claude/helpers-specs，tip `90b3fefc`，基于 develop-new-features `90e0549a`。只加 11 个 spec，无业务代码改动（`git diff --stat 90e0549a..HEAD -- ':!*.spec.ts'` 为空）。

## 命令与关键输出
```
$ cd web && npx jest
Test Suites: 104 passed, 104 total
Tests:       1630 passed, 1630 total
$ npx tsc --noEmit
exit 0
$ npx tsc --noEmit -p tsconfig.app.json
exit 0
$ node tools/check-templates.mjs
✅ 34 个模板结构通过(HtmlParser)
```

## 新增 spec 与用例数

- `web/src/app/core/api/techstack-local.helpers.spec.ts` 37/37
- `web/src/app/core/api/tracker-preferences.helpers.spec.ts` 16/16
- `web/src/app/core/i18n/localized-messages.helpers.spec.ts` 27/27
- `web/src/app/core/title/page-title.helpers.spec.ts` 9/9
- `web/src/app/features/ai-practice/material-trash.helpers.spec.ts` 13/13
- `web/src/app/features/ai-practice/sentence-select.helpers.spec.ts` 25/25
- `web/src/app/features/ai-practice/waveform.helpers.spec.ts` 21/21
- `web/src/app/features/playbook/redesign/comm-items.helpers.spec.ts` 8/8
- `web/src/app/features/resume/resume.helpers.spec.ts` 11/11
- `web/src/app/features/tracker/tracker-form.helpers.spec.ts` 14/14
- `web/src/app/features/tracker/tracker-goal.helpers.spec.ts` 10/10

新增合计 191 例；全量 1630 = 基线 1439（台账 S08 条记录）+ 191。

## 现状特征（以测试锁定，未改业务代码；均不影响现有调用方，未登记待拍板）

- `isValidLocalDateKey`：0000–0099 年会被 `new Date(y, …)` 映射到 19xx，判为非法；真实复习日期不涉及。
- `topicDetailsAfterCategoryRename`：新旧名只差大小写时原样返回（行名不改）；该行只有 `total` 被分类管理器消费。
- `computeWaveBarsFromSamples`：样本数不能被柱数整除时尾部余数样本不参与（源码注明与 session 现行规则逐字一致）。
- `wordIndexOfSelectionNode`：`data-wi=""` 时 `Number('')` 为 0，解析为第 0 个词；模板总会写入整数，不会出现空值。
