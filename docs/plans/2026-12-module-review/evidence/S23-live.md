# S23 活体验证记录(部分完成)

状态:**未完成活体验证**。本次未启动隔离的 compose 栈(独立项目名与网关端口),因此没有真实网关 / Azure Speech / LLM 的活体结果。下列为已实际执行的验证,均不替代活体检查。

## 已执行

| 项目 | 命令 / 环境 | 结果 |
|---|---|---|
| Assessment 迁移(仅测试库) | `scripts/dotnet-in-docker.sh ef database update --connection <5434 测试库>` | 迁移 `20261210210900_S23_NullableMockScoresAndAnswerMode` 已记入 `__ef_migrations_history`;数据步 `RAISE NOTICE` 的影响行数未留存 |
| Worker 测试 | `scripts/dotnet-in-docker.sh test src/Analysis.Worker.Tests` | 116 / 116 通过 |
| Assessment 测试 | `scripts/dotnet-in-docker.sh test src/Services.Assessment.Tests` | 576 / 584 通过;8 失败均为 `GitIgnoreDictionaryTests`(7) 与 `DictionaryStartupBudgetTests`(1),属本机环境项,未触及 S23 代码 |
| S23 纯逻辑单测 | `S23MockVoiceScoringTests` | 12 / 12 通过(包含在上条 576 中) |
| 前端类型检查 | `cd web && npx tsc --noEmit` | 通过 |
| 前端构建 | `cd web && npx ng build` | 通过 |
| 前端单测 | `cd web && npm test` | 68 套件 / 1175 例通过 |
| S23 E2E | `web/e2e/s23-mock-voice.spec.ts`,Chromium,ng dev server 127.0.0.1:4300,后端经 `page.route` 桩住 | 2 / 2 通过(打字作答显示"—";口述作答 multipart 上传并显示口述分值) |

## 需要说明的事件

1. 第一次运行 Playwright 时用了默认 `E2E_API`(5200),`globalSetup` 探测了该网关并尝试用默认测试账号登录,返回 401。没有创建任何账号或会话,此后改用去掉 `globalSetup` 的临时配置,并把 `E2E_API` 指向不存在的端口。
2. 一次 `ef database update` 未传 `--connection`,回落到应用默认连接串(5432)。容器内连接失败,未对真实库产生改动;随后以显式 5434 连接重新执行。

## 未完成(活体)

- 隔离 compose 栈(独立项目名 + 独立网关端口,不使用 4200 / 5200 / 5432)未启动。
- 未用真实 Azure Speech 密钥验证:短音频 REST 对 `audio/webm` 是否接受、转写与发音评估的真实返回格式。
- 未验证 score-ai 在真实 LLM 下的内容分输出。
- 拆卸:未执行(无栈可拆)。
