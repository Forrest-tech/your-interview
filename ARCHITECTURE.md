# Your Interview — 代码框架总览

个人求职与面试全流程平台。主要模块:

1. Tracker 投递跟踪(看板、轮次、提醒、邮箱导入)
2. 实战机经(面试条目、录音/转写、六维分析、短板)
3. 技术栈(知识点、九块结构、SM-2 复习、弱题建议)
4. AI 实战模拟(AI 提问、作答、六维评分;口语练习录音评分)
5. 数据分析(雷达、漏斗、掌握度;由事件维护的读模型)
6. 管理后台(用户、角色、权限、审计、授权内容查看)

规模(2026-12-11 统计,命令见文末"规模统计口径"):

- 后端 C#(不含测试项目、不含 EF 迁移):338 个文件,约 6.2 万行。
- 前端 `web/src`:TypeScript 269 个文件约 6.9 万行(含 spec)、HTML 约 7.8 千行、SCSS 约 1.4 万行。

---

## 一、整体架构

    浏览器 (Angular 17 SPA, 开发端口 4200)
        │  /api/*  (开发:proxy.conf.json;容器:直连网关)
        ▼
    Gateway (YARP, 宿主机 5200 → 容器 8080)  ← 唯一对外入口
        │  JWT 验签 · 限流 · CORS · 内部路径拒绝 · 按路径前缀分发
        ├──► identity    (5262)  认证、用户、角色、审计、邮件出站、账号清理、Logto 对接
        ├──► jobs        (5263)  投递跟踪、公司、Cover Letter、简历文件
        ├──► interviews  (5264)  面试条目/轮次、录音与转写、分析编排、邮箱导入、轮次提醒
        ├──► knowledge   (5265)  技术栈知识点、SM-2 复习、弱题建议
        ├──► assessment  (5266)  AI 模拟、练习录音与发音评分、词典
        ├──► analytics   (5267)  读模型(雷达/漏斗/仪表盘)
        ├──► aigateway   (5268)  LLM / Speech / 搜索源代理;用户 BYO 凭据加密库
        └──► ocr         (5300)  Python 服务(RapidOCR,无业务库)

    Analysis.Worker (无 HTTP 端点)
        ├── 消费 RabbitMQ:InterviewAnalysisRequested(并发 2)、InterviewEntriesPurged
        ├── HTTP 调 Interviews:读条目/转写稿,回写分析结果或失败原因
        └── HTTP 调 AiGateway / Identity:解析录音所属用户的 Speech 凭据、取服务账号令牌

    PostgreSQL 单库 yourinterview,每服务独立 schema(见第十节)
    RabbitMQ(MassTransit,统一 exchange `your-interview.events`,见第七节)
    Logto(可选,身份双轨,见第九节)

端口说明:上图端口取自 `src/Services.Gateway/appsettings.json` 的 `ReverseProxy:Clusters`(宿主机直跑)与 `src/ocr-service/app.py`。
各服务 `Properties/launchSettings.json` 里的调试端口与此不同,以网关配置为准。容器内各 .NET 服务统一监听 8080,由 `docker-compose.yml` 覆盖集群地址为服务名。

设计取向:Clean Architecture(Api / Application / Domain / Infrastructure 四层)+ CQRS(MediatR)+ 事件驱动(MassTransit/RabbitMQ)。
跨服务契约集中在 `SharedContracts`,横切能力集中在 `BuildingBlocks`。

---

## 二、解决方案分层

    src/
      BuildingBlocks/            跨服务共享的技术底座(无业务)
      SharedContracts/           跨服务契约:集成事件、权限常量、AI 网关 DTO、消息拓扑
      Services.Identity/         ┐
      Services.Jobs/             │
      Services.Interviews/       │
      Services.Knowledge/        │ 业务服务,每个都是 Api / Application / Domain / Infrastructure 四层
      Services.Assessment/       │
      Services.Analytics/        │
      Services.AiGateway/        ┘
      Services.Gateway/          YARP 反向代理 + 网关鉴权/限流/路由(Program.cs + Middleware/)
      Analysis.Worker/           后台消费者 + AI 分析管线(无 HTTP 端点)
      ocr-service/               Python FastAPI 服务(RapidOCR)
      *.Tests                    各服务与 BuildingBlocks 的 xUnit 测试项目
      TestShared/                测试共享夹具
      YourInterview.sln
      Directory.Build.props      统一 TargetFramework / LangVersion / 编译规范
      Directory.Packages.props   集中管理 NuGet 版本(不写在各 csproj 里)

其他:`Dockerfile.service`(.NET 服务共用的多阶段构建,参数 `SERVICE`)、`docker-compose.yml`(全栈)、
`docker-compose.hybrid.yml`(部分服务混合模式)、`docker-compose.test.yml`、`docker-compose.s08-live.yml`。

---

## 三、BuildingBlocks —— 技术底座

不含业务,所有服务共用:

    Domain/           Entity、AggregateRoot、ValueObject、IDomainEvent、DomainEventBase
    Behaviors/        MediatR 管道(日志 / 事务 / 性能)、ValidationBehavior(FluentValidation)
                      注意:校验器要反射注册 IValidator<T>,否则静默失效
    Persistence/      DomainEventDispatchInterceptor(SaveChanges 时派发进程内领域事件)
    Results/          Result(替代异常做业务失败)
    Security/         CurrentUser、PermissionPolicy、ContentGrant(管理员内容查看)、TurnstileVerifier、
                      ServiceAccountTokenProvider、CredentialCipher(AES-256-GCM)、LogtoAuth
    Email/            邮件出站表 EmailOutboxMessage、派发器 EmailOutboxDispatcher、发信器(Ses / Log)
    Ai/               AiGatewayClient(服务调用 AiGateway 的唯一客户端)
    ServiceClients/   UserBearerServiceClient 系列(以调用方 JWT 转发的只读客户端)
    Speech/           语音指标计算等纯逻辑
    Storage/          存储根解析与文件存储
    Localization/     后端消息本地化
    Web/              ResultExtensions(Result → HTTP 响应映射,ProblemDetails)
    Hosting/          ServiceDefaults.cs —— 统一服务基座(日志、OpenTelemetry、异常处理、CORS、
                      健康检查 /health/live 与 /health/ready、Swagger、JWT 注册、ContentGrantMiddleware)

关键点:每个服务的 `Program.cs` 都调用 `AddServiceDefaults` / `UseServiceDefaults`,基座只配置一次。
JWT 校验参数只有一个入口 `JwtValidation.Build`(SharedContracts),网关与下游共用同一份参数。

---

## 四、SharedContracts —— 跨服务契约

    Events/IntegrationEvents.cs       集成事件(见第八节事件目录)
    Events/UserDataPurgeEvents.cs     账号清理事件(UserDataPurgeRequested / UserDataPurged / InterviewEntriesPurged)
    Analysis/                         AI 分析报告与语音指标契约(Worker → Interviews)
    Ai/                               AiGateway 的 DTO 与 ILlmClient 抽象
    Messaging/MessageTopology.cs      exchange 名与常量(见第七节的注意事项)
    Messaging/MessagingExtensions.cs  MassTransit + RabbitMQ 配置扩展
    Security/                         权限常量 Permissions.cs、JwtValidation.cs(前后端共用语义)

---

## 五、单个服务的四层结构

以 Interviews 为例:

    Services.Interviews/
      Api/
        InterviewsController.cs       HTTP 端点,薄;只做请求 → Command/Query → 响应
        MailboxController.cs          邮箱导入(Gmail / Microsoft Graph)端点
      Application/
        InterviewCommandHandlers.cs   MediatR Handler:写用例
        InterviewQueryHandlers.cs     MediatR Handler:读用例
        EventConsumers.cs             消费 InterviewInviteRecorded
        ReminderDueDispatcher.cs      轮次提醒派发(BackgroundService,每分钟一轮)
        QuestionReviewJobs.cs         逐题复盘任务派发
        InterviewsUserDataPurgeConsumer.cs  账号清理
      Domain/
        InterviewAggregates.cs        聚合根 + 实体 + 值对象 + 领域事件
        AnalysisJob.cs, QuestionReviewJob.cs, RoundReminder.cs, Mailbox.cs
      Infrastructure/
        Persistence/                  EF Core 上下文、映射、Migrations、AnalysisJobOutboxInterceptor
        Services/                     InterviewsIntegrationEventPublisher、AnalysisJobDispatcher 等
      Program.cs                      组合根:DI 装配
      appsettings.json                连接串 / JWT / RabbitMQ / 播种开关

分层依赖方向:Api → Application → Domain ← Infrastructure。Domain 不依赖外层,也不依赖 EF。

### 各服务的领域模型(以代码为准)

    Identity     AppUser、AdminContentGrant(管理员内容查看授权)、EmailVerificationToken、
                 PasswordResetToken、LogtoUserMapping、email_outbox(邮件出站表,见第十节)
    Jobs         JobAggregates(公司、投递及状态历史)、CoverLetter、ResumeFile、TrackerPreferences、
                 BackupSnapshots、ApplicationContextCache
    Interviews   InterviewEntry + 轮次 + 问题 + 分析报告 + 资产、AnalysisJob、QuestionReviewJob、
                 RoundReminder、Mailbox / MailboxOAuthCredential、PlaybookLocalData
    Knowledge    KnowledgeAggregate(知识点 + SM-2 复习排期)、KnowledgeCategory、KnowledgeSuggestion
    Assessment   AssessmentAggregates(模拟会话与题目、六维评分)、PracticeMaterials、PracticeCategory
    Analytics    AnalyticsReadModels(只读读模型;由事件维护,不承载业务写入)
    AiGateway    AiSetting、PrepSourceSetting、SpeechSetting、用户凭据(加密存储)

---

## 六、网关(Services.Gateway)

### 6.1 路由表

来源:`src/Services.Gateway/appsettings.json` 的 `ReverseProxy:Routes`。`anonymous` 表示显式匿名放行,其余为 `authenticated`(需有效 JWT)。

    路径前缀                                   → 集群 (宿主机地址)           鉴权
    /api/auth/login|register|verify-email|resend-verification
    /api/auth/forgot-password|reset-password|restore|client-config  → identity  匿名 + 限流 auth
    /api/auth/refresh                          → identity                    匿名 + 限流 auth-refresh
    /api/auth/dev/**                           → identity                    匿名(仅 Gateway:AllowDevRoutes=true,否则 404)
    /api/auth/google/**                        → identity                    匿名 + 限流 auth
    /api/webhooks/**                           → identity                    匿名
    /api/auth/**(其余)                         → identity                    authenticated
    /api/admin/**                              → identity                    authenticated
    /api/logto/**                              → identity                    authenticated
    /api/jobs/companies/local-logos/**         → jobs                        匿名
    /api/jobs/**                               → jobs (5263)                 authenticated
    /api/interviews/mailbox/callback           → interviews                  匿名(OAuth 回调)
    /api/interviews/**                         → interviews (5264)           authenticated
    /api/knowledge/**                          → knowledge (5265)            authenticated
    /api/assessment/**                         → assessment (5266)           authenticated
    /api/analytics/**                          → analytics (5267)            authenticated
    /api/ai/**                                 → aigateway (5268)            authenticated
    /api/ocr/**                                → ocr (5300),转换为 /**       authenticated + 限流 ocr

网关在 YARP 之外直接处理的路径(不转发):

    /api/gateway/info                   网关自身信息
    /health/live、/health/ready         网关健康检查(只探 EnabledClusters 列出的集群)
    /api/jobs/internal/**               404 gateway.routeNotFound(仅服务间使用,Service 角色)
    /api/ai/internal/**                 404 gateway.routeNotFound(含未认证请求,明文凭据端点)
    /api/auth/dev/**(未开启时)         404
    其他未匹配的 /api/**                404 ProblemDetails(不再兜底转发到 Identity)

Identity 的 `/api/internal/**`(服务账号登录、内容授权核验)没有对应的网关路由,外部请求落到网关的 404 兜底,不可达。

默认健康检查清单(`HealthChecks:EnabledClusters`)为 identity、jobs、interviews、knowledge、assessment、analytics、aigateway。OCR 不在清单内,由其自身的金标准集守护。

### 6.2 网关职责

- **JWT 验签**:`AddJwtBearer` 使用 `JwtValidation.Build`,与下游同一份参数;下游仍会验签(纵深防御)。
- **限流**(`AddRateLimiter`,`RejectionStatusCode` = 429):
  - 全局:按已认证用户(否则按 IP)分区,固定窗口 300 次 / 10 秒,不排队。
  - `auth` 策略:按 IP,每分钟 `RateLimiting:AuthPermitPerMinute`(默认 20)次。
  - `auth-refresh` 策略:按 IP,每分钟 `RateLimiting:AuthRefreshPermitPerMinute`(默认 60)次;与登录分桶。
  - `ocr` 策略:按用户,令牌桶容量 30,每分钟回填 30。
- **CORS**:只有网关处理浏览器 Origin,白名单来自 `Cors:AllowedOrigins`。生产为空则启动失败;禁止通配符;开发环境回落到 localhost 三项。
- **关联 ID**:`CorrelationIdMiddleware` 沿用或生成 `X-Correlation-Id`,写回响应并透传给下游。
- **内部路径拒绝**:见 6.1 表格中的 404 规则。

---

## 七、通信规则:同步 HTTP 与异步事件

规则:**状态变化通知与跨服务最终一致走 RabbitMQ 事件;需要即时返回结果、或数据量大的走同步 HTTP。**
服务之间是可以直接调用的(旧文档"服务之间不直接调用"已不成立)。

### 7.1 同步 HTTP

| 调用方 → 被调方 | 用途 | 身份 |
|---|---|---|
| 浏览器 → Gateway → 各服务 | 全部 `/api/**` 请求 | 用户 JWT |
| Interviews / Jobs / Assessment / Analysis.Worker → AiGateway | LLM 调用(`/api/ai/complete`)、Speech 状态、凭据解析(`/api/ai/internal/**`,直连不经网关) | 调用者 JWT(用户级调用);服务账号(凭据解析) |
| Assessment → Jobs / Interviews / Analytics / Knowledge | 出题上下文的只读取数(`UserBearerServiceClient`) | 转发用户 JWT;失败返回 null,降级为"不可用"来源 |
| Analysis.Worker → Interviews | 读条目与转写稿;写入分析结果(`/analysis`)、触发分析(`/analyze`)、失败回报(`/failure`)、开始转写 | 服务账号 + `ownerUserId` 查询参数(服务端校验条目归属) |
| Analytics → Jobs | 投递状态历史 `/api/jobs/internal/status-history` | 服务账号(网关不转发) |
| 所有服务 → Identity | 服务账号登录 `/api/internal/auth/service-login`;内容授权核验 `/api/internal/content-grants/{id}/verify` | 服务账号令牌(不过 Turnstile) |
| 浏览器 → ocr | 图片 OCR(经网关 `/api/ocr`,或配置的共享 OCR 基址) | 用户 JWT |

服务账号令牌由 `ServiceAccountTokenProvider` 统一获取与缓存。

### 7.2 异步事件(RabbitMQ / MassTransit)

- 统一 exchange:`your-interview.events`(`MessageTopology.ExchangeName`)。
- 端点名由 MassTransit 的 kebab-case 格式化器生成。
- 全局重试:指数退避 3 次(1s 起,上限 15s),之后进入 MassTransit 的 `_error` 队列。
- 消费端的 `UseInMemoryOutbox` 只保证"消费过程中产生的发布在消费成功后才发出";它不是跨进程的持久去重。消费端的幂等键由各消费者自己实现(见下)。

注意:`MessageTopology.Queues`、`RoutingKeys` 与 `DeadLetterExchange` 常量在代码中**没有被引用**(只有定义),实际队列与路由名由 MassTransit 生成。以代码为准,不要按这些常量找队列。

### 7.3 进程内事件

`DomainEventDispatchInterceptor` 在 `SaveChanges` 时把聚合的领域事件通过 MediatR 派发到同一进程内的处理器,不经过消息总线。

---

## 八、事件目录

列出代码中真实存在的集成事件(契约在 `SharedContracts/Events/IntegrationEvents.cs` 与 `UserDataPurgeEvents.cs`)。
发布方与消费方已对照代码核实(截至 2026-12-11)。

| 事件 | 发布方 | 消费方 | 语义 |
|---|---|---|---|
| InterviewAnalysisRequested | Interviews(`AnalysisJobDispatcher` 按 `AnalysisJob` 行派发;行与状态变更同事务落库) | Analysis.Worker(`InterviewAnalysisRequestedConsumer`) | 材料转写完成,请求六维分析 |
| InterviewAnalysisCompleted | Interviews(`InterviewsIntegrationEventPublisher`,分析结果落库后) | Analytics(`InterviewAnalysisCompletedConsumer`) | 面试条目分析完成,刷新雷达(interview 来源);维度可空 |
| InterviewOutcomeRecorded | Interviews | Jobs(`InterviewOutcomeRecordedConsumer`) | 用户登记轮次结果,Jobs 回写轮次 Outcome;被拒则申请转 Rejected |
| InterviewRoundScheduled | Interviews | Jobs(`InterviewRoundScheduledConsumer`) | 轮次排期变化(S10 单一事实源);仅日期变化时发布 |
| InterviewInviteRecorded | Jobs(`JobStatusChangedPublisher`、智能粘贴、回填) | Interviews(`InterviewInviteRecordedConsumer`) | 投递进入面试或登记轮次,Interviews 自动建 Playbook 条目(S11) |
| JobApplicationStatusChanged | Jobs(`JobStatusChangedPublisher`) | Analytics(`JobApplicationStatusChangedConsumer`) | 投递状态流转,刷新漏斗读模型 |
| WeakQuestionsIdentified | Interviews(`QuestionReviewJobDispatcher` 与发布器) | Knowledge(`WeakQuestionsIdentifiedConsumer`) | 逐题 AI 复盘后的弱题建议(S20);Knowledge 幂等入库,不直接建卡 |
| RoundReminderDue | Interviews(`ReminderDueDispatcher`,每提醒只发布一次) | Identity(`RoundReminderDueConsumer`) | 轮次提醒到期(S15);Identity 按用户偏好入邮件出站表,以 ReminderId 幂等 |
| KnowledgeLevelChanged | Knowledge(`KnowledgeMasteryChangedPublisher`、`KnowledgeItemLifecyclePublisher`) | Analytics(`KnowledgeLevelChangedConsumer`) | 掌握度等级变化(S22 掌握度聚合) |
| KnowledgeItemDeleted | Knowledge(`KnowledgeItemLifecyclePublisher`) | Analytics(`KnowledgeItemDeletedConsumer`) | 知识点删除,移出掌握度台账 |
| MockAnswerScored | Assessment(`ScoreQuestionCommandHandler`) | Analytics(`MockAnswerScoredConsumer`) | 模拟答题评分,刷新雷达(mock 来源);text 作答时跳过口语维度(S21/S23) |
| PracticeTakeScored | Assessment(`SaveRecordingScoreCommandHandler`) | Analytics(`PracticeTakeScoredConsumer`) | 练习录音发音评分,刷新雷达(practice 来源) |
| UserDataPurgeRequested | Identity(`MassTransitUserPurgePublisher`,账号注销清理) | Jobs、Interviews、Knowledge、Assessment、Analytics、AiGateway(各自的 `*UserDataPurgeConsumer`) | 请求各服务清理该用户数据(S08) |
| UserDataPurged | 上一行的各消费者(回报结果) | Identity(`UserDataPurgedConsumer`) | 某服务已完成清理,Identity 汇总 |
| InterviewEntriesPurged | Interviews(`InterviewsUserDataPurgeConsumer`) | Analysis.Worker(`InterviewEntriesPurgedConsumer`,删除本地 scratch 目录) | 面试条目清理(S08) |

**已定义但代码中无发布方或消费方的契约**(保留为兼容,不要依赖):`InterviewRecordingUploaded`、`InterviewAnalysisFailed`、`UserRegistered`、`AuditRecorded`(后两者只在 `MessageTopology` 中有路由键常量)。
分析失败改走 Interviews 的 HTTP `/failure` 端点。

一致性注意:Analytics 的消费者(`AnalyticsConsumerBase`)把读模型更新与台账记录放在同一次 SaveChanges 中提交,重投不会重复计数。其余事件的幂等键见各消费者实现(例如 RoundReminderDue 以 ReminderId、WeakQuestionsIdentified 以 (UserId, 指纹, RoundId))。

---

## 九、安全

### 9.1 认证与 JWT

- 默认:本地签发的 HS256 JWT,签名密钥 `Jwt:SigningKey`(环境变量 `Jwt__SigningKey`),由 Identity 签发,网关与各服务用 `JwtValidation.Build` 验签。
- Logto 双轨(可选):`ServiceDefaults.AddJwtAuthentication` 在配置 Logto issuer 时注册双 scheme,由 `iss` 选择校验方式;未配置时保持单 scheme 旧口径。
- Google 登录:`/api/auth/google/**` 匿名放行,由 Identity 的 `GoogleAuthController` 处理回调。

### 9.2 网关层

见第六节:路由鉴权策略、限流、CORS、内部路径 404、开发路由默认关闭。

### 9.3 Cloudflare Turnstile(人机验证)

- 实现:`BuildingBlocks/Security/TurnstileVerifier`,调用 `challenges.cloudflare.com/.../siteverify`,超时与异常一律**失败关闭**。
- 校验点:注册、登录(人机验证失败不计入账号失败次数)、忘记密码(`PasswordReset`)。
- 站点密钥经 `/api/auth/client-config` 下发给前端;服务端密钥 `Turnstile__SecretKey` 保密。
- `Enabled=false` 仅允许在 Development 环境;其他环境启动即失败。
- 服务账号登录不过 Turnstile。

### 9.4 管理员内容查看授权(ContentGrantMiddleware)

- 管理员只能在授权范围内只读查看用户内容。授权以带 `view_grant` 声明的 JWT 表示,`act` 为发起的管理员,`sub` 为被查看的用户。
- `UseServiceDefaults` 在认证之后、授权之前挂载 `ContentGrantMiddleware`:
  - 非 GET/HEAD 请求返回 403 `admin.grantReadOnly`。
  - 通过服务账号调用 Identity `/api/internal/content-grants/{id}/verify` 核验授权仍有效(未撤销、未过期),同时写审计。核验不可用返回 503(失败关闭)。
  - 授权已撤销或过期返回 401 `admin.grantRevoked`。
- **AiGateway 的 `RefuseAll = true`**:AiGateway 持有用户 BYO 密钥,一律拒绝授权令牌。
- 目前内容查看的覆盖范围以 S09 记录为准(台账中记载主要覆盖 Tracker)。

### 9.5 凭据与服务间身份

- 用户 BYO 凭据(LLM、Speech 等)在 AiGateway 以 AES-256-GCM 加密存储(`CredentialCipher`),主密钥 `Credentials__MasterKey`(环境变量注入,不入库)。
- 服务间解析凭据走 `/api/ai/internal/**`:网关对外一律 404,且需要调用方持有 `ai.credentials.resolve` 权限。
- 服务账号令牌由 Identity 的 `/api/internal/auth/service-login` 签发,只用于服务间调用。
- 面试条目的服务间回写(Analysis.Worker → Interviews)带 `ownerUserId`,Interviews 校验条目归属;服务账号不是条目主人,不获得全量豁免。

### 9.6 权限

`SharedContracts/Security/Permissions.cs` 定义权限常量(前后端共用语义);后端策略真正拦截,前端路由守卫只是体验层。

---

## 十、邮件出站(Email outbox)

- 出站表 `EmailOutboxMessage`(表名 `email_outbox`),由 BuildingBlocks 定义,**当前只有 Identity 使用**(`IdentityDbContext.EmailOutbox`,schema `identity`)。
- 写入方:邮箱验证、忘记/重置密码、轮次提醒(`RoundReminderDueConsumer`)、账号注销相关通知(`AccountDeletion`)。
- 幂等:`IdempotencyKey` 唯一;同一业务事件只入队一次(例如每张验证令牌一封邮件)。
- 正文在发送时才渲染,不落库;`ModelJson` 保存渲染所需的取值。
- 派发器 `EmailOutboxDispatcher`(BackgroundService):
  - 每 10 秒轮询,每批最多 20 条。
  - 失败按指数退避,基准 30 秒;最多尝试 6 次,耗尽后标记为 Dead,留痕不静默丢弃。
  - 错误信息截断至 1000 字符;日志只记 id、模板与错误类型,不记收件人与正文。
- 发信器:`Email:Provider` 为 `Ses` 或 `Log`。`Ses` 必须配置 `Email:FromAddress` 与 `AWS_REGION`。
- 投递语义:至少一次。

另有一个与出站表无关的"提醒派发":Interviews 的 `ReminderDueDispatcher` 把到期提醒作为 RoundReminderDue 发布,之后才由 Identity 入出站表。

---

## 十一、其他一致性机制

| 机制 | 位置 | 语义 |
|---|---|---|
| 分析任务行(同事务) | Interviews `AnalysisJobOutboxInterceptor` → `AnalysisJob` 行 → `AnalysisJobDispatcher` 后台派发 | 业务变更与任务行同一次 SaveChanges 提交;派发到 MQ 可能重试,至少一次 |
| 逐题复盘任务 | Interviews `QuestionReviewJob` / `QuestionReviewJobDispatcher` | 状态机 Pending → Succeeded / Dead,指数退避,耗尽后 Dead |
| 轮次提醒 | Interviews `RoundReminder` / `ReminderDueDispatcher` | 发布成功后记 EmailDispatchedAt,失败的下一轮重试 |
| 邮件出站 | Identity `email_outbox` / `EmailOutboxDispatcher` | 见第十节 |
| 直接发布 | Jobs、Knowledge、Assessment 的业务处理器中直接 `IPublishEndpoint.Publish` | **没有事务性出站表**;发布发生在业务写入之后,进程在两者之间崩溃会丢事件。这是已知缺口(台账 OPEN-318 登记了"跨服务事件的事务性出站"工作) |

---

## 十二、数据库

单库 `yourinterview`(PostgreSQL),每服务独占一个 schema,不跨库查询:

    schema: identity / jobs / interviews / knowledge / assessment / analytics / aigateway

- 每个服务的迁移历史表为 `<schema>.__ef_migrations_history`(各服务 `UseNpgsql(...MigrationsHistoryTable(..., Schema))` 配置),迁移互不干扰。
- 服务启动时 `Database.MigrateAsync()` 建表并播种(各服务 `*DbSeeder` / `*DbContextSeed`),不需要手工初始化。
- 连接串用 `Search Path=<schema>` 指定默认 schema。
- 分析 Worker 与 OCR 服务不持有业务库:Worker 通过 Interviews 的 HTTP 读写,OCR 无状态(任务状态在内存,带 TTL)。

---

## 十三、前端结构(Angular 17 standalone)

    web/src/app/
      core/
        api/                      typed 服务层:每个后端域一个 *-api.service.ts(组件不自己拼 /api/ 路径)
                                  例:jobs-api / interviews-api / knowledge-api / assessment-api / analytics-api /
                                  ai-api / admin-api / auth-api / ocr-api / practice-api / content-view-api
                                  api-client.ts 为统一 HTTP 底座,ApiClient.rethrow 统一转可读文案
        auth/                     auth.service、auth.guard、content-grant(管理员内容查看会话)、logto.service
        interceptors/            auth.interceptor(Bearer、401 刷新)、accept-language.interceptor
        i18n/ match/ models/ qa-zoom/ recorder/ title/ tts/ utils/
      layout/                     shell.component(登录后的侧边栏 + 顶栏 + 内容区)、public-layout.component
      features/                   懒加载模块:admin、ai-practice、analytics、auth、dashboard、forbidden、legal、
                                  mock、playbook、profile、resume、settings、techstack、tracker
      shared/                     通用组件
      app.routes.ts              路由表(懒加载 + 守卫)
      app.config.ts              应用级 Provider

路由设计:布局父路由只初始化一次(切模块不重建侧边栏),子模块全部懒加载。
权限控制双保险:路由守卫(前端不给进)+ 后端策略(真拦住)。

---

## 十四、开发与运行

- Mac 全栈:`docker compose up -d --build`(改哪个服务只编哪个:`docker compose up -d --build <service>`);前端 `cd web && npm start`。
- `docker-compose.yml` 容器:postgres、rabbitmq、logto(3001,可选)、identity、jobs、interviews、knowledge、assessment、analytics、aigateway、ocr-service、gateway(唯一对外端口 5200)、analysis-worker。
- 本机原生运行(不用 Docker)的步骤见 `README-本地运行Mac.md`。
- 测试:后端 `dotnet test src/YourInterview.sln`(各 `*.Tests` 项目);前端 `npm test`、`npx tsc --noEmit`、`npx ng build`。

---

## 规模统计口径

以下命令在仓库根目录执行(2026-12-11):

    后端 C#:   find src -name '*.cs' -not -path '*/obj/*' -not -path '*/bin/*' -not -path '*Tests*' -not -path '*/Migrations/*'
    前端 TS:   find web/src -name '*.ts'      (HTML / SCSS 同理)

数字会随代码变化;需要精确值时以上述命令为准。

---

## 核查来源

本文件与代码的对应关系,修改时请同步检查:

- 网关路由与内部路径规则:`src/Services.Gateway/appsettings.json`、`src/Services.Gateway/Program.cs`
- 事件契约:`src/SharedContracts/Events/IntegrationEvents.cs`、`UserDataPurgeEvents.cs`;发布与消费点以 `grep -rn "IConsumer<\|IPublishEndpoint"` 为准
- 消息配置:`src/SharedContracts/Messaging/MessagingExtensions.cs`
- 内容授权:`src/BuildingBlocks/Security/ContentGrant.cs`、`src/BuildingBlocks/Hosting/ServiceDefaults.cs`
- 验证码:`src/BuildingBlocks/Security/TurnstileVerifier.cs`
- 邮件出站:`src/BuildingBlocks/Email/`
- 本机端口与容器:`docker-compose.yml`、`src/ocr-service/app.py`
