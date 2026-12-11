# S23 活体验证记录

日期:2026-12-11(容器日志时间为 UTC)。分支 `docs/s23-live-evidence`,基于 `origin/develop-new-features` @ `026a4177`(含 PR #51 的 S23 实现)。

状态:**打字评分与口述上传在隔离栈上活体跑通;真实 Azure Speech 与真实 LLM 未运行,由本地桩替代。** 下列每一条都注明了是活体结果还是替代结果。

## 1. 隔离环境

- compose 项目名 `yi-s23live`,容器名均为 `yi-s23-*`。未触碰真实栈(`yourinterview-*`,5200 / 5432 / 5672)与 `yi-test` 栈。
- 使用 `docker-compose.yml` 的服务定义,叠加一个放在仓库外的覆盖文件;只起 `rabbitmq identity jobs interviews knowledge assessment analytics aigateway gateway`(`--no-deps`)。未起 logto、analysis-worker、ocr-service(S23 流程不需要)。
- 数据库:测试库容器 `yourinterview-postgres-test`(5434)上新建的独立库 `yi_s23live`,不是真实库,也不是 `yourinterview` 共享库。
- 宿主端口全部绑定 127.0.0.1:网关 5231,RabbitMQ 5680 / 管理界面 15680,前端开发服务器 4227(`ng serve`,代理到 5231)。
- 种子管理员 `admin@your-interview.local` 的密码、JWT 签名密钥、凭据主密钥、服务账号密码均为本次新生成的测试值,存放在仓库外的 scratchpad 目录,不入库、不写入本文件。未使用真实拥有者的 `.env` 密钥或账号。
- 拆除:`docker compose -p yi-s23live ... down`(不加 `-v`)。结果:容器全部移除(0 个残留),网络已移除;三个命名卷 `yi-s23live_pgdata`、`yi-s23live_rabbitdata`、`yi-s23live_interview-recordings` 按要求保留。测试库 `yi_s23live` 保留未删。

## 2. 为完成活体而做的替代与配置(均为本地隔离,不是产品改动)

| 项 | 替代 / 配置 | 理由 |
|---|---|---|
| LLM | AiGateway 的 LLM 设置选 `DeepSeek` 预设后改为 `BaseUrl=http://host.docker.internal:5290/v1`、模型 `stub-model`,经"测试连接"后保存 | 本机无真实模型密钥。桩为 OpenAI 兼容的 `/chat/completions`,返回固定夹具 JSON(评分:structure 72 / technicalDepth 64 / relevance 80;出题:一道题)。**分数是夹具值,不是模型判断。** |
| Azure Speech STS | `AzureSpeech__StsBaseUrl=http://host.docker.internal:5290`(AiGateway 覆盖项) | 用于密钥"测试连接"与保存时的校验,桩返回 200 |
| Azure Speech STT | 语音密钥的 `endpoint` 设为 `http://host.docker.internal:5290`(经 `PUT /api/ai/speech/settings`,UI 无此字段) | 转写走桩,返回固定识别文本 "I would use a write-through cache and invalidate the key on every write." |
| 语音密钥 | 假密钥 `s23stub…`(32 位),区域 canadacentral | 无真实 Azure 资源。**真实 Azure 转写、webm 接受性、60 秒上限均未验证。** |
| 服务账号 | 在隔离库经管理接口 `POST /api/admin/users` 创建 `service.analysis@your-interview.local`,角色 `Service` | 代码不会播种服务账号,需手工创建(见第 4 节) |
| 迁移开关 | `Migrations__S03SpeechEnabled=true`(AiGateway) | 默认关闭时 `aigateway.speech_settings` 不存在,语音设置接口 500 |
| Turnstile | 仅隔离的 identity 容器 `Turnstile__Enabled=false`(ASPNETCORE_ENVIRONMENT=Development) | 见第 4 节缺陷 1;不影响浏览器登录的其它逻辑 |

## 3. 活体结果

| # | 流程 | 结果 | 证据 |
|---|---|---|---|
| L1 | 登录(经网关) `POST /api/auth/login` 携带 Turnstile 测试哑令牌 | 200 | 浏览器 `http://127.0.0.1:4227/login` 登录成功,跳转 `/dashboard` |
| L2 | 创建模拟练习并出题(经 AiGateway 桩 LLM) | 成功,题目 "Explain cache invalidation." | 浏览器 `http://127.0.0.1:4227/mock`,会话 `4545525f-ceda-416b-9d64-d5c8938fcbf7` |
| L3 | 打字作答 → 提交 → 评分 | **通过**。口述三维(发音 / 流利度 / 语句完整性)显示 "—",内容三维显示 72 / 64 / 80,总分 72。 | `S23-live-01-typed-score.png`。页面读数 `["—","—","—","72","64","80"]` |
| L4 | 无语音密钥时的口述作答 | **通过(409)**。`POST /api/assessment/sessions/{id}/questions/{qid}/answer`(multipart)→ `409`,`code: speech.notConfigured`,detail "No speech key is configured…"。界面在无密钥时默认打字并提示。 | 浏览器内 fetch 结果(响应见 §3 L4);界面提示见浏览器会话。**未另存截图,见第 5 节。** |
| L5 | 保存语音密钥(UI 表单,"测试连接"→"保存密钥") | 通过。设置页显示已保存(`source: database`,掩码 `s23s••••cdef`)。 | 浏览器 `http://127.0.0.1:4227/settings/voice` |
| L6 | 口述作答端到端:假麦克风录音 → multipart 上传 → 转写(桩 STT)→ 规则 + LLM 评分 | **通过(替代 STT)**。上传 `204`,`Content-Type: multipart/form-data`。口述三维:发音 "—"(设计如此,见 §4 注 2),流利度 78、语句完整性 82(由桩转写文本经规则计算),内容三维 72 / 64 / 80,总分 75。 | `S23-live-02-voice-ready.png`、`S23-live-03-voice-recording.png`、`S23-live-04-voice-scored.png` |

采集方式:L1–L5 在内置浏览器中手工走完。L6 的假麦克风需要 Chromium 启动参数 `--use-fake-device-for-media-stream`,内置浏览器没有麦克风设备(`getUserMedia` 报 NotFoundError),故 L6 与截图由一段 Playwright 脚本(仓库外,Chromium headless shell,同一套隔离栈)完成,与 `web/e2e/s23-mock-voice.spec.ts` 所用的假设备方式一致,但这次**不桩后端**。截图由该脚本直接写入 evidence 目录。

## 4. 发现的问题

1. **服务账号登录因 Turnstile 必然失败(需修复,未在本分支修改)**。`src/BuildingBlocks/Security/ServiceAccountTokenProvider.cs` 登录时只发 `{ email, password }`,不带 `turnstileToken`。S07 之后 Identity 对登录强制人机校验(`AuthHandlers.cs`),于是服务账号令牌获取恒失败(`auth.botCheckFailed`),Assessment 的语音凭据解析随之失败(`无法获取服务账号令牌`,语音作答返回 502 而非 409/200)。在隔离栈上只能通过关闭 Turnstile 绕过。**真实栈若 Turnstile 开启,同样受影响,需在真实栈核实后修复。** 本次未改代码。
2. **服务账号不会自动播种**。代码与 Identity 播种器都不创建 `ServiceAccount:Email`,需要手工建账号(README-本地运行Mac.md 只写了 .env 变量)。建议文档补一步,或播种器按配置创建。
3. **新库必须打开 S03 迁移开关**。`Migrations__S03SpeechEnabled` 默认 false,此时 `/api/ai/speech/settings` 返回 500(`relation "aigateway.speech_settings" does not exist`)。
4. **语音密钥"无密钥"结论有约 5 分钟缓存**。保存密钥后,Assessment 仍返回 409 直到缓存过期;本次为继续测试重启了隔离的 assessment 容器。AiGateway 文档写明最迟 5 分钟生效,但 Assessment 的 `SpeechKeyProvider` 对"无密钥"结果同样缓存,用户会感觉保存无效。
5. 注 2(设计): 发音一律 null,界面显示 "—"。这与 S23 实现的决定一致(规格未定义无脚本口述的参考文本)。

## 5. 未运行 / 未验证

- **真实 Azure Speech**:未调用。转写、webm 接受性、超过 60 秒录音的上游行为均未验证。
- **真实 LLM**:未调用。内容分数为夹具值,未验证模型输出的诚实性。
- **无语音密钥 409 的截图**:未保存(界面提示与 409 响应已在浏览器中核对,但未截图成文件)。
- **Logto / 邮件 / OCR / 分析 Worker**:未起,S23 流程不涉及。
- **真实栈**:未触碰,也未验证第 4 节问题 1 在真实栈上的表现。

## 6. 证据文件

- `docs/plans/2026-12-module-review/evidence/S23-live-01-typed-score.png`:打字评分(发音/流利度/语句完整性显示 —)
- `docs/plans/2026-12-module-review/evidence/S23-live-02-voice-ready.png`:口述模式就绪
- `docs/plans/2026-12-module-review/evidence/S23-live-03-voice-recording.png`:假麦克风录音中
- `docs/plans/2026-12-module-review/evidence/S23-live-04-voice-scored.png`:口述上传后评分(发音 —,其余五维有值)

URL(仅 localhost):前端 `http://127.0.0.1:4227`;网关 `http://127.0.0.1:5231`;桩 `http://127.0.0.1:5290`(宿主进程,经 host.docker.internal 访问);测试库 `127.0.0.1:5434`。

## 2026-12-11 补充:模拟提供方(opt-in)与未完成项

分支 `feature/s23-s21-mock-speech-llm`。为在没有真实 Azure Speech / LLM 密钥时完成开发与测试,新增两个**默认关闭**的模拟提供方。默认(未配置)行为与生产一致。

- **语音(Assessment)**:`Speech:Provider=Fake` 时注册 `FakeSttClient`(`src/Services.Assessment/Infrastructure/Speech/FakeSttClient.cs`)。不联网、不取密钥;接受 webm/ogg,返回固定转写与逐词时间轴。默认 `Speech:Provider=Azure`,走 `AzureSttClient`。
- **LLM(AiGateway)**:`Llm:Provider=Fake` 时 `CompleteCommandHandler` 不取用户密钥、不出站,返回 `src/BuildingBlocks/Ai/FakeLlmClient.cs` 的固定 JSON(内容维度分 72/64/80,出题 2 道)。默认 `Llm:Provider=Real`。
- 口述作答的 `AnswerVoiceQuestionCommandHandler` 仅在 `RequiresUserKey=true`(真实 Azure)时检查用户 Speech 密钥。

**仍为模拟的部分**:Azure 转写(含 webm 是否被 Azure REST 接受)、Azure 发音评估、LLM 的内容判断质量。假分数是夹具值,不代表模型或 Azure 的判断。

**verify 阶段仍需真实密钥核实**:(1) 用真实 Azure Speech 上传 webm 与 ogg,确认被接受且转写正确;(2) 真实 LLM 对内容维度的输出是否符合 JSON 结构并给出合理分数;(3) 真实链路下打字作答的口述三维保持 null。

**测试(2026-12-11,本机,测试库 5434)**:`S23FakeProvidersTests` 8/8 通过(含 webm 经假语音、诚实评分为 null、假 LLM 输出解析为 DTO、MockAnswerScored 以 voice 模式发布)。全量:AiGateway.Tests 61/61,BuildingBlocks.Tests 352/352,Assessment.Tests 624/631;其余 7 个失败为 `GitIgnoreDictionaryTests`,在容器内调用 `git check-ignore`,而 worktree 的 `.git` 指针在容器内无法解析,属环境问题,与本改动无关。

**未做**:语音模拟仅覆盖 Assessment 的模拟口述作答,未覆盖 Worker 的面试音频分析路径(见 evidence/S21-live.md)。
