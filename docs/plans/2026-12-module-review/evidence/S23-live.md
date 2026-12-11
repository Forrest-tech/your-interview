# S23 活体验证记录(部分完成)

状态:**活体验证未完成**。隔离的 compose 栈(独立项目名与网关端口,不使用 4200 / 5200 / 5432)未启动。原因:完整栈需从源码构建约 13 个服务镜像,另需 Logto 引导、AiGateway 的语音与 LLM 端点桩(Azure 与模型调用需指向本地 stub)。本次未能在时限内完成。因此没有真实网关、Azure Speech、LLM 的活体结果。下列为实际执行的验证,不替代活体检查。拆卸:无栈可拆。

## 已执行(合并 develop-new-features 之后)

| 项目 | 命令 / 环境 | 结果 |
|---|---|---|
| Assessment 迁移(仅测试库 5434) | `dotnet-in-docker.sh ef database update --connection <5434>` | `20261210210900_S23_NullableMockScoresAndAnswerMode` 已记入历史;数据步 NOTICE 行数未留存 |
| Assessment 测试 | `dotnet-in-docker.sh test src/Services.Assessment.Tests` | 580 / 587 通过;7 失败均为 `GitIgnoreDictionaryTests`(本机环境项,未触及 S23) |
| S23 纯逻辑单测 | `S23MockVoiceScoringTests` | 12 / 12(含于上条) |
| Worker 测试 | `dotnet-in-docker.sh test src/Analysis.Worker.Tests` | 117 / 117 通过 |
| 前端类型检查 | `npx tsc --noEmit` | 通过 |
| 前端构建 | `npx ng build` | 通过 |
| 前端单测 | `npm test` | 76 套件 / 1308 例通过 |
| S23 E2E | `web/e2e/s23-mock-voice.spec.ts`,Chromium,ng dev 127.0.0.1:4300,后端 `page.route` 桩住 | 2 / 2 通过(非活体) |

## 决定与实现(协调者指示)

- 口述作答上限 5 分钟(规格)。风险:Azure 短音频 REST 单次上限 60 秒,超过 60 秒的录音可能被上游拒绝,需活体核实。
- 接受 webm(浏览器录音格式)与 ogg。Azure 对 webm 的接受性未经活体验证。
- 发音:规格未定义无脚本口述的发音参考文本,故不做逐词发音评估,发音一律 null(界面显示"—")。流利度与语句完整性由转写文本的指标规则评分。
- 已发布 `MockAnswerScored`(S21 契约),AnswerMode 取题目实际作答方式。

## 合并记录

- 合并 `origin/develop-new-features`(非 rebase)。冲突:`.env.example`(保留两侧)、`Permissions.cs`(保留三项权限)、`InterviewAnalysisConsumer.cs`(采用 develop,S21 已删除死路径)。
- `ServiceTokenProvider.cs` 与 `Analysis.Worker/Program.cs` 采用 develop 版本(develop 的消费者依赖之)。
- `ocr-runner.ts` 依赖的 `PracticeApi.getAiSettings` 在 S03 线已迁出;在 `PracticeApi` 补回一个返回 `{configured}` 的委托(同一端点 `/api/ai/settings`)。

## 需要说明的事件

1. 第一次运行 Playwright 时用了默认 `E2E_API`(5200),`globalSetup` 探测了该网关并尝试默认测试账号登录,返回 401。未创建任何账号或会话。此后改用去掉 `globalSetup` 的临时配置,`E2E_API` 指向不存在的端口。
2. 一次 `ef database update` 未传 `--connection`,回落到应用默认连接串(5432)。容器内连接失败,未改动真实库;随后以显式 5434 重新执行。
3. 一次 Playwright 运行误跑了 `e2e/` 下全部用例(临时配置覆盖了 `testDir`),其余用例需活体 API 而失败,与本切片无关。

## 未完成

- 隔离 compose 栈的活体验证。
- 真实 Azure Speech 下的转写与 webm 接受性、60 秒上限的实际表现。
- score-ai 在真实 LLM 下的内容分输出。
