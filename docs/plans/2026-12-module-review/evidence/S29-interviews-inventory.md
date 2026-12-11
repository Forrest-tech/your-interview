# S29 · Interviews · CJK literal inventory

Slice: S29 backend message i18n (module review 2026-12). Service: `src/Services.Interviews`.

**Translations are drafts.** The en, zh-CN and fr texts in `src/Services.Interviews/Localization/Messages*.resx`
were written by Claude and still need owner (Forrest) review. zh-CN keeps the original wording wherever it
already read well (a few NotFound texts lose the old `"面试条目 不存在"` space).

How each literal is classified:

- **user-facing → migrated**: Error descriptions, validation messages, ProblemDetails titles/details,
  mailbox refresh `failedReasons` and provider error messages shown in the UI. These now read from a message
  key, resolved in the request language (Accept-Language → en / zh-CN / fr, default en).
- **log**: structured log templates and log-only arguments. Left as is.
- **LLM prompt**: prompt text sent to the model. Left as is.
- **other: …**: literals that are not messages. Input parsing patterns, data persisted on a row (a code is
  stored next to it or the text is background job output with no request), internal guard exceptions that
  never reach the user, and texts already chosen by an explicit report `lang`. Left as is.

Error `code` values are unchanged. Codes historically derived from Chinese text (`面试条目.NotFound`,
`轮次不存在.NotFound`, …) keep that text as a fixed legacy code.

## Counts

| Category | Literals |
|---|---|
| LLM prompt | 69 |
| log | 39 |
| other: already localised | 126 |
| other: input parsing | 48 |
| other: internal | 8 |
| other: persisted data | 17 |
| user-facing → migrated | 201 |
| **Total** | **508** |

## Inventory

Line numbers refer to the base commit (`origin/develop-new-features` before this change).

| File:line | Literal (truncated) | Category | Key / reason |
|---|---|---|---|
| `Api/InterviewsController.cs:71` | ids 含非法 Guid | user-facing → migrated | `interviews.request.invalidIds` |
| `Api/InterviewsController.cs:172` | 没有收到音频文件 | user-facing → migrated | `interviews.audio.noFileTitle` |
| `Api/InterviewsController.cs:173` | 请在表单里带上 file 字段。 | user-facing → migrated | `interviews.audio.noFileDetail` |
| `Api/InterviewsController.cs:197` | 请求体为空 | user-facing → migrated | `interviews.request.emptyBody` |
| `Api/InterviewsController.cs:407` | from / to 须为 yyyy-MM-dd | user-facing → migrated | `interviews.rounds.rangeInvalid` |
| `Application/EventConsumers.cs:53` | 邀请登记自动建稿:{Company} · {Role} 第 {Round} 轮(申请 {AppId}) | log | structured log template |
| `Application/EventConsumers.cs:67` | 邀请登记补全草稿:{Company} 第 {Round} 轮(申请 {AppId}) | log | structured log template |
| `Application/EventConsumers.cs:72` | 申请 {AppId} 条目已推进到 {Status},仅处理轮次(第 {Round} 轮) | log | structured log template |
| `Application/EventConsumers.cs:85` | 申请 {AppId} 条目补建第 {Round} 轮 | log | structured log template |
| `Application/GmailMailboxProvider.cs:157` | Gmail 授权失效（401），请重新连接邮箱。 | user-facing → migrated | `interviews.mailbox.gmailAuthExpired` |
| `Application/GmailMailboxProvider.cs:164` | Gmail API 错误 {(int)status}：{Truncate(body)} | user-facing → migrated | `interviews.mailbox.gmailApiError` |
| `Application/GmailMailboxProvider.cs:166` | Gmail 配额已耗尽，请稍后重试。 | user-facing → migrated | `interviews.mailbox.gmailQuotaExhausted` |
| `Application/GmailMailboxProvider.cs:208` | Gmail 增量锚点已过期（historyId 超出保留期），须回落回填重拉。 | other: internal | cursor-expired exception caught to trigger a backfill |
| `Application/GmailMailboxProvider.cs:542` | Gmail token 响应缺 access_token。 | user-facing → migrated | `interviews.mailbox.gmailNoAccessToken` |
| `Application/GmailMailboxProvider.cs:555` | Gmail 授权失效（401），请重新连接邮箱。 | user-facing → migrated | `interviews.mailbox.gmailAuthExpired` |
| `Application/GmailMailboxProvider.cs:559` | Gmail 限流（429），请稍后重试。 | user-facing → migrated | `interviews.mailbox.gmailRateLimited` |
| `Application/GmailMailboxProvider.cs:563` | Gmail API 错误 {(int)resp.StatusCode}：{Truncate(body)} | user-facing → migrated | `interviews.mailbox.gmailApiError` |
| `Application/GraphMailboxProvider.cs:305` | Graph token 响应缺 access_token。 | user-facing → migrated | `interviews.mailbox.graphNoAccessToken` |
| `Application/GraphMailboxProvider.cs:318` | Outlook 授权失效（401），请重新连接邮箱。 | user-facing → migrated | `interviews.mailbox.outlookAuthExpired` |
| `Application/GraphMailboxProvider.cs:322` | Outlook 限流（429），请稍后重试。 | user-facing → migrated | `interviews.mailbox.outlookRateLimited` |
| `Application/GraphMailboxProvider.cs:326` | Graph API 错误 {(int)resp.StatusCode}：{Truncate(body)} | user-facing → migrated | `interviews.mailbox.graphApiError` |
| `Application/InterviewCommandHandlers.cs:95` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:121` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:134` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:153` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:156` | 材料类型无效 | user-facing → migrated | `interviews.asset.invalidKind` |
| `Application/InterviewCommandHandlers.cs:163` | 阶段只能是 Pre / Post | user-facing → migrated | `interviews.asset.invalidPhase` |
| `Application/InterviewCommandHandlers.cs:192` | 没有收到音频内容 | user-facing → migrated | `interviews.audio.empty` |
| `Application/InterviewCommandHandlers.cs:196` | 录音超过上限 {LocalInterviewAudioStore.MaxFileBytes / 1024 / 1024}MB | user-facing → migrated | `interviews.audio.tooLarge` |
| `Application/InterviewCommandHandlers.cs:201` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:220` | 阶段只能是 Pre / Post | user-facing → migrated | `interviews.asset.invalidPhase` |
| `Application/InterviewCommandHandlers.cs:239` | 登记录音元数据失败,清理已落盘文件 {Path} | log | structured log template |
| `Application/InterviewCommandHandlers.cs:248` | 清理孤儿录音文件失败 {Path} | log | structured log template |
| `Application/InterviewCommandHandlers.cs:261` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/InterviewCommandHandlers.cs:266` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/InterviewCommandHandlers.cs:270` | 该材料没有本地文件(可能是外部链接或纯文本) | user-facing → migrated | `interviews.asset.noLocalFile` |
| `Application/InterviewCommandHandlers.cs:275` | 录音文件已丢失,可重新上传;系统巡检会标记此类资产 | user-facing → migrated | `interviews.audio.fileMissing` |
| `Application/InterviewCommandHandlers.cs:296` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:298` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/InterviewCommandHandlers.cs:310` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:369` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:398` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:433` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:457` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:460` | 问题类型无效 | user-facing → migrated | `interviews.question.invalidCategory` |
| `Application/InterviewCommandHandlers.cs:487` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:490` | 问题类型无效 | user-facing → migrated | `interviews.question.invalidCategory` |
| `Application/InterviewCommandHandlers.cs:520` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:540` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:601` | to 不能早于 from | user-facing → migrated | `interviews.rounds.rangeReversed` |
| `Application/InterviewCommandHandlers.cs:605` | 日期范围最多 {MaxSpanDays} 天 | user-facing → migrated | `interviews.rounds.rangeTooLong` |
| `Application/InterviewCommandHandlers.cs:672` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewCommandHandlers.cs:676` | 轮次结果无效 | user-facing → migrated | `interviews.round.invalidOutcome` |
| `Application/InterviewCommandHandlers.cs:680` | 轮次时区无效 | user-facing → migrated | `interviews.round.invalidTimeZone` |
| `Application/InterviewCommandHandlers.cs:718` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:35` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:49` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:84` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:107` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:130` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:153` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:155` | 轮次 | user-facing → migrated | `interviews.round.notFound` |
| `Application/InterviewDetailHandlers.cs:157` | 没有可恢复的上一版 | user-facing → migrated | `interviews.prepReport.noHistory` |
| `Application/InterviewDetailHandlers.cs:175` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:198` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:221` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:223` | 轮次 | user-facing → migrated | `interviews.round.notFound` |
| `Application/InterviewDetailHandlers.cs:228` | 本轮还没有题目,请先从转写抽取问答或手工添加题目。 | user-facing → migrated | `interviews.review.noQuestions` |
| `Application/InterviewDetailHandlers.cs:234` | 公司:{e.CompanyName} 岗位:{e.Role} 轮次:Round {round.Order}({round.Stage}) | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:235` | 面试官:{round.Interviewers} | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:237` | 本轮有录音:发音维度可评分(依据原声)。 | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:238` | ★本轮无录音(转写来自粘贴文本):发音维度必须输出 null,禁止猜测发音。 | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:240` | ## 转写原文\n{Trunc(transcript, 12000)} | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:241` | ## 逐题(序号\|提问人\|问题\|我的回答) | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:246` | 你是北美科技公司面试复盘教练。只输出一个 JSON 对象,不要任何额外文字,不要 Markdown 代码块。\n | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:247` | 硬规矩:每个维度的 comment 里每句判断都必须给出依据——引用候选人原话片段、指出时间点、或写明『全段未出现 X』;没有依据的话不要写。\n | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:248` | 输出结构:{\"round\":{\"overall\":0-100整数,\"passProbability\":0-100整数(AI估计),\"passBasis\":\"依据\ | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:249` | \"questions\":[{\"sequence\":题序,\"overall\":0-10一位小数,\"verdict\":\"一句话总评\", | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:250` | \"dims\":{\"relevance\":{\"score\":0-10,\"comment\":\"\",\"fix\":\"\"},\"depth\":{同},\"exp | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:251` | \"pronunciation\":{\"score\":0-10或null,\"comment\":\"\",\"fix\":\"\"}}, | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:252` | \"stdSpoken\":\"北美口语版标准回答(第一人称,可直接朗读)\",\"stdTechnical\":\"技术版标准回答(要点式)\"}]}\n | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:253` | 无录音时 pronunciation.score 必须为 null,comment 说明『无录音,不评分』。 | LLM prompt | round review prompt |
| `Application/InterviewDetailHandlers.cs:263` | AI 未配置:请先在设置里配置模型凭据。 | user-facing → migrated | `interviews.ai.notConfigured` |
| `Application/InterviewDetailHandlers.cs:272` | AI 返回内容无法解析为 JSON,请重试。 | user-facing → migrated | `interviews.ai.badJson` |
| `Application/InterviewDetailHandlers.cs:302` | AI 返回 JSON 结构不完整,请重试。 | user-facing → migrated | `interviews.ai.incompleteJson` |
| `Application/InterviewDetailHandlers.cs:359` | 会议号 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:359` | 会议密码 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:359` | 参会密码 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:359` | 入会密码 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:359` | 电话拨入 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:359` | 参会链接 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:359` | 会议链接 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:371` | 加入会议 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:371` | 加入会议 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:374` | 会议 | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:393` | passcode\s*[:：]\s*\d | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:397` | ^\s*join\b.*(meeting\|teams\|zoom\|会议) | other: input parsing | meeting-metadata filter matched against transcript text |
| `Application/InterviewDetailHandlers.cs:414` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:416` | 轮次 | user-facing → migrated | `interviews.round.notFound` |
| `Application/InterviewDetailHandlers.cs:420` | 本轮还没有转写材料可抽取。 | user-facing → migrated | `interviews.extract.noTranscript` |
| `Application/InterviewDetailHandlers.cs:430` | 下面是 {e.CompanyName} {e.Role} Round {round.Order}({round.Stage})的面试转写,面试官:{round.Interviewe | LLM prompt | Q&A extraction prompt |
| `Application/InterviewDetailHandlers.cs:431` | 抽取全部问答对,只输出 JSON 数组:[{\"question\":\"面试官原话\",\"answer\":\"候选人回答原话\",\"askedBy\":\"提问人真名,分不 | LLM prompt | Q&A extraction prompt |
| `Application/InterviewDetailHandlers.cs:432` | 闲聊寒暄不要抽。会议邀约/会议元数据（Join、会议链接、会议号、密码、时间地点、参会方式）不要抽，只抽面试官向候选人提出的真实问题。转写:\n | LLM prompt | Q&A extraction prompt |
| `Application/InterviewDetailHandlers.cs:434` | 只输出 JSON 数组,不要其它文字。 | LLM prompt | Q&A extraction prompt |
| `Application/InterviewDetailHandlers.cs:488` | ^([^:：]{1,40})[:：]\s*(.+)$ | other: input parsing | speaker-label parsing of transcript; default speaker names fed to AI/stored |
| `Application/InterviewDetailHandlers.cs:497` | 我 | other: input parsing | speaker-label parsing of transcript; default speaker names fed to AI/stored |
| `Application/InterviewDetailHandlers.cs:511` | 面试官 | other: input parsing | speaker-label parsing of transcript; default speaker names fed to AI/stored |
| `Application/InterviewDetailHandlers.cs:543` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewDetailHandlers.cs:545` | 轮次 | user-facing → migrated | `interviews.round.notFound` |
| `Application/InterviewDetailHandlers.cs:566` | AI 返回内容无法解析为 JSON | other: internal | exception swallowed; falls back to local report |
| `Application/InterviewDetailHandlers.cs:569` | AI 返回 JSON 不是对象 | other: internal | exception swallowed; falls back to local report |
| `Application/InterviewDetailHandlers.cs:630` | AI 返回内容无法解析为 JSON | other: internal | exception swallowed; falls back to local report |
| `Application/InterviewDetailHandlers.cs:633` | AI 返回增量 JSON 不是对象 | other: internal | exception swallowed; falls back to local report |
| `Application/InterviewDetailHandlers.cs:733` | 未启用 | other: persisted data | prep-report sources note stored in report JSON next to a status code the UI uses |
| `Application/InterviewDetailHandlers.cs:736` | 读取失败，已用其余来源继续 | other: persisted data | prep-report sources note stored in report JSON next to a status code the UI uses |
| `Application/InterviewDetailHandlers.cs:737` | 未关联投递 | other: persisted data | prep-report sources note stored in report JSON next to a status code the UI uses |
| `Application/InterviewDetailHandlers.cs:739` | 仅本条目 | other: persisted data | prep-report sources note stored in report JSON next to a status code the UI uses |
| `Application/InterviewGuidanceHandlers.cs:45` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewGuidanceHandlers.cs:53` | 你是资深面试教练,只输出 Markdown,不要多余寒暄。 | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:58` | AI 未配置:请先在设置里配置模型凭据。 | user-facing → migrated | `interviews.ai.notConfigured` |
| `Application/InterviewGuidanceHandlers.cs:74` | # 面试对象:{e.CompanyName} —— {e.Role} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:76` | ## 公司情况\n{e.CompanyProfile} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:80` | ## JD(本次提供)\n{jd[..Math.Min(jd.Length, 8000)]} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:82` | ## JD 要点\n{e.JdSummary} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:84` | ## JD 原文(截断)\n{e.JdText[..Math.Min(e.JdText.Length, 6000)]} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:87` | ## 候选人简历\n{req.ResumeText[..Math.Min(req.ResumeText.Length, 8000)]} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:90` | ## 相关面经(全网检索)\n{req.InterviewExperiences[..Math.Min(req.InterviewExperiences.Length, 8000) | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:93` | ## 用户特别要求\n{req.CustomRequirements} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:98` | ## 已知轮次 | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:100` | - 第{r.Order}轮 {r.Stage}:面试官 {r.Interviewers ??  | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:100` | },形式 {r.Format ??  | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:100` | },结果 {r.Outcome} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:104` | ## AI 总评\n{e.AnalysisSummary} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:105` | ## 六维分数:发音 {e.PronunciationScore},流利 {e.FluencyScore}, | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:106` | 结构 {e.StructureScore},技术深度 {e.TechnicalDepthScore},相关度 {e.RelevanceScore} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:111` | ## 历史问答(重点看答得不好的) | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:116` |   我的回答:{q.MyAnswerText[..Math.Min(q.MyAnswerText.Length, 500)]} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:118` |   诊断:{q.Assessment} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:119` |   ⚠️ 当场卡壳:{q.StuckReason} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:121` |   推荐答案:{q.RecommendedAnswer[..Math.Min(q.RecommendedAnswer.Length, 500)]} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:128` | ## 短板清单 | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:130` | - [{w.Category} 严重度{w.Severity}] {w.Title}: {w.Suggestion} | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:134` | 请输出一份面试指导材料(Markdown),结构: | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:135` | ## 1. 公司与岗位速览(3-5 条要点) | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:136` | ## 2. 必准备的高频问题(5-8 个,带答题要点,不是完整背稿) | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:137` | ## 3. 我的短板针对性补救(结合上面的短板和卡壳点) | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:138` | ## 4. 每轮的注意事项(结合已知轮次) | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:139` | ## 5. 临场 checklist(开场 30 秒 / 结构骨架 / trade-off 话术) | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:140` | 要求:具体、可执行、不说空话;英文术语保留原文。 | LLM prompt | guidance prompt |
| `Application/InterviewGuidanceHandlers.cs:151` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewGuidanceHandlers.cs:157` | 指导材料 | user-facing → migrated | `interviews.guidance.notFound` |
| `Application/InterviewGuidanceHandlers.cs:169` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewMapping.cs:173` | 等回复 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:173` | 等待 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:173` | 进行中 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:175` | 未通过 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:175` | 不通过 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:175` | 拒 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:175` | 挂 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:176` | 没过 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:176` | 淘汰 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:176` | 黄了 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:178` | 通过 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:178` | 录用 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:178` | 录取 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:178` | 成功 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:181` | 失联 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:181` | 无回复 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:183` | 放弃 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:183` | 取消 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:183` | 结束 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewMapping.cs:183` | 完结 | other: input parsing | keywords matched against user-entered outcome text |
| `Application/InterviewPlaybookHandlers.cs:28` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewPlaybookHandlers.cs:59` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewPlaybookHandlers.cs:117` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewPrepPlanHandlers.cs:61` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewPrepPlanHandlers.cs:63` | 轮次 | user-facing → migrated | `interviews.round.notFound` |
| `Application/InterviewPrepPlanHandlers.cs:71` | 你是资深面试教练。只输出中文 Markdown 备考方案,结构清晰、可直接执行,不要多余寒暄。 | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:77` | AI 未配置:请先在设置里配置模型凭据。 | user-facing → migrated | `interviews.ai.notConfigured` |
| `Application/InterviewPrepPlanHandlers.cs:88` | 备考方案-Round{round.Order}.md | other: persisted data | stored asset file name |
| `Application/InterviewPrepPlanHandlers.cs:106` | # 备考目标:{e.CompanyName} —— {e.Role}(第 {round.Order} 轮 / {round.Stage}) | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:108` | 面试官:{round.Interviewers} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:110` | 形式:{round.Format} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:117` | ## JD 要点\n{e.JdSummary} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:119` | ## JD 原文(截断)\n{Trunc(e.JdText, 6000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:121` | ## 公司情况\n{Trunc(e.CompanyProfile, 4000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:123` | ## 候选人简历\n{Trunc(req.ResumeText, 8000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:125` | ## 全网机经(候选人提供)\n{Trunc(req.Experiences, 6000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:127` | ## 本轮面试要求\n{Trunc(req.Requirements, 4000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:133` | ## 之前轮次复盘(重点:吸取教训,本轮针对性改进) | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:136` | ### 第 {r.Order} 轮({r.Stage},结果:{r.Outcome}) | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:138` | 反馈:{Trunc(r.Feedback, 2000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:140` | 转录:{Trunc(r.Transcript, 3000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:143` | 材料({a.Kind},{a.FileName}):{Trunc(a.TranscriptText!, 3000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:151` | ## 曾卡壳的题目(重点补强) | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:159` | ## 已识别短板 | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:164` | ## 分析报告摘要\n{Trunc(e.AnalysisSummary, 3000)} | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:167` | 请输出备考方案,包含:1)本轮考察重点预测 2)必准备的题目清单(带答题要点)  | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:168` | 3)简历针对性包装建议 4)上一轮教训的改进动作(如有) 5)面试当天 Checklist。 | LLM prompt | prep plan prompt |
| `Application/InterviewPrepPlanHandlers.cs:181` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewPrepPlanHandlers.cs:189` | 备考方案 | user-facing → migrated | `interviews.prepPlan.notFound` |
| `Application/InterviewQueryHandlers.cs:78` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewQueryHandlers.cs:107` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewQueryHandlers.cs:134` | 一次最多查询 {MaxIds} 个投递 | user-facing → migrated | `interviews.query.tooManyIds` |
| `Application/InterviewQueryHandlers.cs:217` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewQueryHandlers.cs:239` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewRequests.cs:122` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/InterviewValidators.cs:27` | 公司名不能为空 | user-facing → migrated | `interviews.entry.companyRequired` |
| `Application/InterviewValidators.cs:28` | 公司名长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `interviews.entry.companyTooLong` |
| `Application/InterviewValidators.cs:29` | 岗位名不能为空 | user-facing → migrated | `interviews.entry.roleRequired` |
| `Application/InterviewValidators.cs:30` | 岗位名长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `interviews.entry.roleTooLong` |
| `Application/InterviewValidators.cs:42` | 轮次应在 1-20 之间 | user-facing → migrated | `interviews.round.numberRange` |
| `Application/InterviewValidators.cs:57` | 材料类型无效 | user-facing → migrated | `interviews.asset.invalidKind` |
| `Application/InterviewValidators.cs:62` | 文本类材料必须提供内容 | user-facing → migrated | `interviews.asset.textRequired` |
| `Application/InterviewValidators.cs:67` | 阶段只能是 Pre(面试前) / Post(面试后) | user-facing → migrated | `interviews.asset.invalidPhaseHint` |
| `Application/InterviewValidators.cs:76` | 请选择要上传的录音文件 | user-facing → migrated | `interviews.audio.fileRequired` |
| `Application/InterviewValidators.cs:77` | 文件名长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `interviews.audio.fileNameTooLong` |
| `Application/InterviewValidators.cs:82` | 录音时长不能超过 24 小时 | user-facing → migrated | `interviews.audio.durationTooLong` |
| `Application/InterviewValidators.cs:87` | 阶段只能是 Pre(面试前) / Post(面试后) | user-facing → migrated | `interviews.asset.invalidPhaseHint` |
| `Application/InterviewValidators.cs:133` | 掌握度只能是 0-3(0=待练,1=练习中,2=已掌握,3=还卡壳) | user-facing → migrated | `interviews.question.masteryRange` |
| `Application/InterviewValidators.cs:143` | emails 不能为空 | user-facing → migrated | `interviews.emails.required` |
| `Application/InterviewsUserDataPurgeConsumer.cs:85` | Interviews 账号清理完成 user={UserId} entries={Entries} rows={Rows} files={Files} | log | structured log template |
| `Application/MailHtmlHandlers.cs:29` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:44` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:59` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:62` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:76` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:84` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:90` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:152` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:155` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:161` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:166` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailHtmlHandlers.cs:170` | 材料 | user-facing → migrated | `interviews.asset.notFound` |
| `Application/MailboxHandlers.cs:41` | 邮箱类型无效 | user-facing → migrated | `interviews.mailbox.invalidProvider` |
| `Application/MailboxHandlers.cs:44` | IMAP 兜底尚未落地（票 240 剩余项），本轮仅支持 Gmail / Outlook。 | user-facing → migrated | `interviews.mailbox.imapNotAvailableConnect` |
| `Application/MailboxHandlers.cs:51` | 未配置 {kind} 的 OAuth 凭据，请先在 Mailbox 页的 OAuth 凭据卡中填写。 | user-facing → migrated | `interviews.mailbox.oauthNotConfigured` |
| `Application/MailboxHandlers.cs:72` | 授权会话已过期或无效，请重新连接。 | user-facing → migrated | `interviews.mailbox.stateInvalid` |
| `Application/MailboxHandlers.cs:75` | IMAP 兜底尚未落地。 | user-facing → migrated | `interviews.mailbox.imapNotAvailable` |
| `Application/MailboxHandlers.cs:96` | 未拿到 refresh token（可能未勾选离线访问）。请断开后重新连接，并在授权页确认允许离线访问。 | user-facing → migrated | `interviews.mailbox.noRefreshToken` |
| `Application/MailboxHandlers.cs:100` | 无法读取授权账号邮箱，请重新连接。 | user-facing → migrated | `interviews.mailbox.noAccountEmail` |
| `Application/MailboxHandlers.cs:128` | 邮箱连接 | user-facing → migrated | `interviews.mailbox.connectionNotFound` |
| `Application/MailboxHandlers.cs:196` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/MailboxHandlers.cs:255` | 待确认邮件 | user-facing → migrated | `interviews.mailbox.pendingNotFound` |
| `Application/MailboxHandlers.cs:258` | 请先选择要归档的面试条目。 | user-facing → migrated | `interviews.mailbox.chooseEntry` |
| `Application/MailboxHandlers.cs:261` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/MailboxHandlers.cs:265` | 邮箱连接已失效，请重新连接。 | user-facing → migrated | `interviews.mailbox.connectionExpired` |
| `Application/MailboxHandlers.cs:268` | 邮件原文（可能已在邮箱中删除） | user-facing → migrated | `interviews.mailbox.originalNotFound` |
| `Application/MailboxHandlers.cs:272` | 该邮件已导入过（去重键命中）。 | user-facing → migrated | `interviews.mailbox.duplicate` |
| `Application/MailboxHandlers.cs:297` | 待确认邮件 | user-facing → migrated | `interviews.mailbox.pendingNotFound` |
| `Application/MailboxMatching.cs:70` | 已排除发件人 | other: persisted data | match reason stored with the pending email; a reason code (StrongDomain, …) is stored alongside |
| `Application/MailboxMatching.cs:76` | 公司域 {domainHits[0].Domains.First(d => domains.Contains(d))} | other: persisted data | match reason stored with the pending email; a reason code (StrongDomain, …) is stored alongside |
| `Application/MailboxMatching.cs:79` | 多条目同域，待用户选择 | other: persisted data | match reason stored with the pending email; a reason code (StrongDomain, …) is stored alongside |
| `Application/MailboxMatching.cs:84` | 已知往来人 {from} | other: persisted data | match reason stored with the pending email; a reason code (StrongDomain, …) is stored alongside |
| `Application/MailboxMatching.cs:92` | 招聘平台通知 + 公司名 | other: persisted data | match reason stored with the pending email; a reason code (StrongDomain, …) is stored alongside |
| `Application/MailboxMatching.cs:92` | 主题/正文含公司名 | other: persisted data | match reason stored with the pending email; a reason code (StrongDomain, …) is stored alongside |
| `Application/MailboxMatching.cs:95` | 多条目关键词命中，待用户选择 | other: persisted data | match reason stored with the pending email; a reason code (StrongDomain, …) is stored alongside |
| `Application/MailboxMatching.cs:98` | 无信号 | other: persisted data | match reason stored with the pending email; a reason code (StrongDomain, …) is stored alongside |
| `Application/MailboxMatching.cs:127` | ^(re\|fwd\|fw\|回复\|转发\|答复)\s*[:：]\s* | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:150` | reschedule\|postpone\|改期\|重新安排\|another time | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:151` | regret\|unfortunately\|not (be )?moving forward\|未通过\|很抱歉\|遗憾地通知\|other candidates | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:158` | invit\|interview\|安排面试\|邀请您参加\|book your\|confirm your interview | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:165` | this week\|upcoming\|digest\|summary\|roundup\|newsletter\|本周\|下周\|汇总\|周报\|upcoming meetin | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:167` | invit\|面邀\|面试邀请\|邀请您参加\|interview invitation\|interview request | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:168` | interview\|面试 | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:171` | we would like to invite you\|you are invited to (an? )?interview\|we invite you to intervi | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:176` | unsubscribe\|退订\|取消订阅\|view in browser\|在浏览器中查看\|you received this (email )?because\|您收到此邮 | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:181` | follow ?up\|checking in\|跟进\|想确认\|touching base | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:191` | [.,;:!?'"")\]}>，。；：！？、]+$ | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:213` | (20\d{2})年(\d{1,2})月(\d{1,2})日\s*(?:(?:星期\|周)[一二三四五六日天]\s*)?(\d{1,2})[:：](\d{2}) | other: input parsing | regex matched against email subject/body |
| `Application/MailboxMatching.cs:220` | (20\d{2})[-/](\d{1,2})[-/](\d{1,2})(?:[ T]\|\s*(?:星期\|周)[一二三四五六日天]\s*)(\d{1,2})[:：](\d{2}) | other: input parsing | regex matched against email subject/body |
| `Application/MailboxModels.cs:159` | IMAP 兜底尚未落地（票 240 剩余项），暂不支持 provider={kind}。 | user-facing → migrated | `interviews.mailbox.providerNotSupported` |
| `Application/MailboxOAuthHandlers.cs:72` | 邮箱类型无效 | user-facing → migrated | `interviews.mailbox.invalidProvider` |
| `Application/MailboxOAuthHandlers.cs:76` | Client ID 与 Redirect URI 均不能为空。 | user-facing → migrated | `interviews.mailbox.oauthFieldsRequired` |
| `Application/MailboxOAuthHandlers.cs:93` | 首次保存必须填写 Client Secret。 | user-facing → migrated | `interviews.mailbox.clientSecretRequired` |
| `Application/MailboxOAuthHandlers.cs:121` | 邮箱类型无效 | user-facing → migrated | `interviews.mailbox.invalidProvider` |
| `Application/MailboxOAuthResolver.cs:37` | IMAP 兜底尚未落地。 | user-facing → migrated | `interviews.mailbox.imapNotAvailable` |
| `Application/MailboxOAuthResolver.cs:49` | 已保存的 OAuth 凭据无法解密，请清除后重新保存。 | user-facing → migrated | `interviews.mailbox.secretUnreadable` |
| `Application/MailboxRefreshHandler.cs:52` | 邮箱限流，请 {ra.TotalSeconds:0} 秒后重试。 | user-facing → migrated | `interviews.mailbox.rateLimitedRetryIn` |
| `Application/MailboxRefreshHandler.cs:52` | 邮箱限流，请稍后重试。 | user-facing → migrated | `interviews.mailbox.rateLimited` |
| `Application/MailboxRefreshHandler.cs:70` | 面试条目 | user-facing → migrated | `interviews.entry.notFound` |
| `Application/MailboxRefreshHandler.cs:152` | 邮箱限流，请 {ra.TotalSeconds:0} 秒后重试。 | user-facing → migrated | `interviews.mailbox.rateLimitedRetryIn` |
| `Application/MailboxRefreshHandler.cs:152` | 邮箱限流，请稍后重试。 | user-facing → migrated | `interviews.mailbox.rateLimited` |
| `Application/MailboxRefreshHandler.cs:158` | 刷新已取消。 | user-facing → migrated | `interviews.mailbox.refreshCancelled` |
| `Application/MailboxRefreshHandler.cs:192` | 邮箱限流，请 {ra.TotalSeconds:0} 秒后重试。 | user-facing → migrated | `interviews.mailbox.rateLimitedRetryIn` |
| `Application/MailboxRefreshHandler.cs:193` | 邮箱限流，请稍后重试。 | user-facing → migrated | `interviews.mailbox.rateLimited` |
| `Application/MailboxRefreshHandler.cs:361` | 邮箱限流，请 {ra.TotalSeconds:0} 秒后重试。 | user-facing → migrated | `interviews.mailbox.rateLimitedRetryIn` |
| `Application/MailboxRefreshHandler.cs:362` | 邮箱限流，请稍后重试。 | user-facing → migrated | `interviews.mailbox.rateLimited` |
| `Application/MailboxRefreshHandler.cs:612` | 《{label}》取信失败：{detail} | user-facing → migrated | `interviews.mailbox.fetchFailed` |
| `Application/MailboxRefreshHandler.cs:637` | 《{label}》保存失败：{detail} | user-facing → migrated | `interviews.mailbox.saveFailed` |
| `Application/MailboxRefreshHandler.cs:694` | 《{Truncate(message.Subject)}》导入失败：{ex.Message} | user-facing → migrated | `interviews.mailbox.importFailed` |
| `Application/MailboxRefreshHandler.cs:774` | 邮箱未返回原文（$value/format=raw 失败），不存假原文。 | user-facing → migrated | `interviews.mailbox.noRawMessage` |
| `Application/MailboxRefreshHandler.cs:777` | 原文解码失败，不存假原文。 | user-facing → migrated | `interviews.mailbox.rawDecodeFailed` |
| `Application/MailboxRefreshHandler.cs:785` | 邮件无正文内容。 | user-facing → migrated | `interviews.mailbox.emptyBody` |
| `Application/PlaybookLocalDataHandlers.cs:155` | 故事 id 必填 | user-facing → migrated | `interviews.story.idRequired` |
| `Application/PlaybookLocalDataHandlers.cs:156` | 故事 id 长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `interviews.story.idTooLong` |
| `Application/PlaybookLocalDataHandlers.cs:157` | 故事标题必填 | user-facing → migrated | `interviews.story.titleRequired` |
| `Application/PlaybookLocalDataHandlers.cs:158` | 故事标题长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `interviews.story.titleTooLong` |
| `Application/PlaybookLocalDataHandlers.cs:181` | 一次导入的故事数过多 | user-facing → migrated | `interviews.story.tooMany` |
| `Application/PlaybookLocalDataHandlers.cs:201` | 一次导入的复盘数过多 | user-facing → migrated | `interviews.debrief.tooMany` |
| `Application/PlaybookLocalDataHandlers.cs:205` | 复盘必须带归档键 | user-facing → migrated | `interviews.debrief.keyRequired` |
| `Application/PlaybookLocalDataHandlers.cs:206` | 归档键长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `interviews.import.keyTooLong` |
| `Application/PlaybookLocalDataHandlers.cs:208` | 复盘内容过长 | user-facing → migrated | `interviews.debrief.tooLong` |
| `Application/PlaybookLocalDataHandlers.cs:219` | 一次导入的粘贴材料数过多 | user-facing → migrated | `interviews.pasted.tooMany` |
| `Application/PlaybookLocalDataHandlers.cs:223` | 粘贴材料必须带归档键 | user-facing → migrated | `interviews.pasted.keyRequired` |
| `Application/PlaybookLocalDataHandlers.cs:224` | 归档键长度不能超过 {MaxLength} 个字符 | user-facing → migrated | `interviews.import.keyTooLong` |
| `Application/PlaybookLocalDataHandlers.cs:226` | 粘贴材料过长 | user-facing → migrated | `interviews.pasted.tooLong` |
| `Application/PlaybookLocalDataHandlers.cs:343` | 故事保存与并发请求冲突,请刷新后重试 | user-facing → migrated | `interviews.story.saveConflict` |
| `Application/PlaybookLocalDataHandlers.cs:394` | 故事导入与并发请求冲突,请重试 | user-facing → migrated | `interviews.story.importConflict` |
| `Application/PlaybookLocalDataHandlers.cs:498` | 复盘导入与并发请求冲突,请重试 | user-facing → migrated | `interviews.debrief.importConflict` |
| `Application/PlaybookLocalDataHandlers.cs:567` | 粘贴材料导入与并发请求冲突,请重试 | user-facing → migrated | `interviews.pasted.importConflict` |
| `Application/PrepReportStructure.cs:280` | 本轮速览与公司/岗位调研 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 开场寒暄 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 听对方介绍 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 自我介绍 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 项目深挖 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 技术问答 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 编程轮打法 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 系统设计轮打法 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 行为题 · 故事银行 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 弱点与历史题预案 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 反问环节 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 薪资与流程 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:280` | 收尾与注意事项 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:281` | 本轮无公司背景输入 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:281` | 本轮无 JD 输入 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:281` | 面经未取到 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:281` | 未提供简历，本节为通用框架 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:282` | 暂无已识别弱点与卡壳原题 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:282` | 故事银行需 AI 生成或按清单自行填写，系统不代编故事 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:282` | 逐项比对需 AI 生成 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:283` | 暂无内容 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:284` | 筛选轮侧重：先问清岗位职责、团队结构与流程时间线 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:284` | 设计轮侧重：先澄清需求与规模估算，再画数据模型与 API | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:284` | 编程轮侧重：先听全问题再答，边写边说、收尾自验 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:284` | 行为轮侧重：STAR 结构，Result 带数字 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:284` | 终面侧重：动机与契合——为什么是我们、为什么是现在 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:284` | 按对方介绍确认本轮考察重点，再调整答题深度 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:285` | 逐词对照简历找证据，找不到的词会落到弱点预案 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:285` | 公司背景 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:285` | JD 摘录 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:286` | 公司： | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:286` | 岗位： | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:286` | 第{0}轮 · {1} | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:286` | 面试官： | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:286` | 形式： | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:286` | 日期： | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:287` | 提前 5 分钟进入会议 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:287` | 开场一句：Hi, thanks for taking the time to speak with me today. | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:287` | 名字确认一句：Before we start — could you let me know how to pronounce your name correctly? | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:287` | 没人进会时：等 15 分钟 → 给 recruiter 发邮件留时间戳 → 当天等改期。邮件开口：Hi — I joined the call at [time] and have | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:288` | 线下：提前到场、带水与纸质简历，先到前台签到 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:289` | 记下团队规模、在招岗位的职责边界、当前项目关键词 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:289` | 回应一句：That sounds great — the part about X is exactly what I've been doing. | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:289` | 三栏笔记：团队现状 / 当前挑战 / 他们要这个人解决什么——回应与反问都从后两栏取词 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:290` | 30 秒版 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:290` | 60 秒版 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:290` | 120 秒版 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:291` | 三档结构恒为 Present–Past–Future：Present 一句封顶、Past 落与 JD 对位的经历、Future 落目标公司具体变化 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:291` | 钩子纪律：只埋两个钩子（主项目 + 与 JD 最对位的一项） | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:291` | 按方括号槽位填真实经历，不要编造数字与公司名 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:292` | 四段式：背景 → 难点 → 方案 → 结果，数字先行 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:292` | 每项目先备齐规模、提速或降本、影响范围三个数字再进门，缺数字的项目不做主打 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:292` | 每个技术选型准备一句取舍：为什么选它、放弃了什么 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:293` | 架构层追问 → 第一句开口：The system is structured as … | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:293` | 数据层追问 → 第一句开口：The data flows as … | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:293` | 故障层追问 → 第一句开口：When X failed, we … | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:293` | 取舍层追问 → 第一句开口：We chose X over Y because … | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:294` | 规模：用户量 / 数据量 / QPS | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:294` | 提速或降本：百分比与绝对值 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:294` | 影响范围：团队、业务线、客户 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:295` | 概念题四拍：定义一句 → 机制一句 → 取舍一句 → 项目一句 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:295` | 不会时开口：先明说边界，再 bridge 到最近的可迁移经验。英文原句：I haven't worked with X directly, but the closest expe | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:296` | 设计讨论卡 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:297` | ① 题目 + 需求澄清：一句话一个概念，问题要能决定设计方向 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:297` | ② Functional（只取 TOP 3）/ Non-functional（3–5 条、必须量化，数字没给就问）+ Core Entities + API | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:297` | ③ High-level design 按每个 functional 逐个讲 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:297` | ④ NFR 逐条落到图上组件 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:297` | ⑤ Bonus deep dives：带数字、模式与 trade-off，画进终图 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:297` | 轮内被问设计题时按此五步答 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:298` | ① 先听全问题再答，不抢答 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:298` | ② 一句话一个概念地复述确认 + 澄清。英文开口：Let me restate the problem to make sure I got it right … | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:298` | ③ 先讲 approach 再动手 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:298` | ④ 边写边说、边界（空输入 / 大小写 / 标点）先行说出口 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:298` | ⑤ 收尾自验：小例子跑一遍 + 一句复杂度 + 输出格式逐字对题面 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:298` | 纪律：输出格式逐字对题面，一个字符都不要自作主张 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:299` | ① 题目 + 需求澄清：一句话一个概念，不给选择题，问题要能决定设计方向 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:299` | ② Functional：\"Users should be able to…\"，只取 TOP 3；Non-functional：\"The system should be a | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:299` | ③ High-level design 按每个 functional 逐个讲 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:299` | ④ NFR 逐条落到图上组件 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:299` | ⑤ Bonus deep dives：带数字、模式与 trade-off，画进终图 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:299` | 话术纪律：边画边说，Narrative > diagram | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:299` | 话术纪律：收尾不展开新话题 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:301` | STAR+L：Situation 两句封顶、Action 占一半且为具体复数动作、Result 带数字、末句 Learnings | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:301` | 全文目标 ≤2 分钟口述量（约 ≤300 英文词） | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:301` | 只许用简历 / 面经中真实出现的经历，提取不到的考点明示暂无故事 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:302` | ownership（主导） | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:302` | conflict（冲突） | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:302` | failure（失败） | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:302` | influence（影响力） | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:302` | ambiguity（模糊） | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:303` | 概念弱点卡区 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:303` | 栈差距区 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:303` | Weakness 自述题区 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:303` | 其他已识别弱点区 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:304` | 明说边界 + bridge 到最近可迁移经验 + 补课状态 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:304` | 英文开口框架：I haven't worked with X in production, but the closest experience I have is … and I | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:305` | 选真实、在改、有证据的点：点名问题 → 已采取的动作 → 可验证的改善 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:305` | 禁用假答案句式：不说「我最大的弱点是太追求完美」这类套话 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:306` | 每轮备 3 问：一问交付、一问挑战、一问流程 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:306` | 至少一问回收对方介绍里出现的真实关键词 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:306` | 按对象分层：Manager / Tech Lead / Director / Recruiter·HR | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:307` | 给 Manager | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:307` | 给 Tech Lead | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:307` | 给 Director | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:307` | 给 Recruiter·HR | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:308` | 先问区间再表态。英文原句：Could you share the range budgeted for this role? | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:308` | 只报目标区间、一句封顶、不报历史低点、不用单个数字自我锚定。目标区间句架：My target is [range]. | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:308` | JD 写有 band 时只引用 JD 原文 band，不许出现其他金额数字 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:309` | 工作授权句架：My work authorization is [type], valid until [date]. | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:309` | 是否需要 sponsorship 句架：I [do / do not] require sponsorship. | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:309` | 到岗时间句架：I can start within [timeframe]. | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:310` | 每轮结束前确认 next steps 与时间线（与反问环节 recruiter 层互引，不重复备题） | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:311` | 筛选轮提示：薪资探询最常发生在筛选轮，先问区间再表态 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:312` | 结束前重申兴趣：Based on what I've heard, this role is exactly what I'm looking for. | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:312` | 当天：提前测试设备与网络，水杯与简历放手边 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:312` | 临场异常：不会的题先请复述争取时间。英文原句：Could you rephrase that? I want to make sure I understand the quest | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:312` | 面后跟进（只给骨架、不代发）：当天 thank-you——短、相关、点名一个本轮具体话题、不堆履历；check-in 按对方给的时间窗 +2 天、一封为限 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:313` | 原题 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:313` | 通用 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:313` | 抓取到的面经来源 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:315` | 桶 + 哈希函数 + 冲突链/开放寻址，扩容时 rehash | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:315` | 结构化与事务强 → SQL；海量半结构化与横向扩展 → NoSQL | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:315` | 先看指标与日志定位层，再复现、加观测、逐段收窄 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:315` | 状态机 + 同步上下文；死锁与 ConfigureAwait 是常见坑 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:315` | 洋葱模型：请求进出各经过一次，认证/日志/异常放外层 | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:315` | WHERE 过滤行、HAVING 过滤分组，聚合后筛选只能用 HAVING | other: already localised | zh branch of PrepReportLocalTexts.For(lang); report language is chosen per request |
| `Application/PrepReportStructure.cs:685` | 未知规范节位 | other: internal | ArgumentOutOfRangeException guard, never surfaced |
| `Application/PrepReportStructure.cs:717` | Simplified Chinese (简体中文) | LLM prompt | language name inside the prompt |
| `Application/QuestionReviewJobs.cs:202` | 抽题失败:{extracted.Error.Description} | other: persisted data | background job error stored on the job row (no request language) |
| `Application/QuestionReviewJobs.cs:217` | 逐题复盘失败:{reviewed.Error.Description} | other: persisted data | background job error stored on the job row (no request language) |
| `Application/QuestionReviewJobs.cs:266` | 复盘任务 {jobId} 的执行租约已丢失,停止处理。 | other: persisted data | background job error stored on the job row (no request language) |
| `Application/ReminderDueDispatcher.cs:85` | 轮次提醒发布失败 reminder={ReminderId} 类型={Error},下一轮重试 | log | structured log template |
| `Application/ReminderDueDispatcher.cs:115` | 轮次提醒派发器已启动(轮询 {Interval}s) | log | structured log template |
| `Application/ReminderDueDispatcher.cs:125` | 轮次提醒已发布 {Count} 条 | log | structured log template |
| `Application/ReminderDueDispatcher.cs:133` | 轮次提醒派发循环异常,下一轮重试 | log | structured log template |
| `Application/ReminderHandlers.cs:83` | 提醒 | user-facing → migrated | `interviews.reminder.notFound` |
| `Infrastructure/Storage/InterviewAudioStore.cs:95` | 面试录音已保存 {Relative} ({Bytes} 字节, SHA256={Sha}…) | log | structured log template |
| `Infrastructure/Storage/InterviewAudioStore.cs:122` | 删除面试录音失败 {Relative} | log | structured log template |
| `Infrastructure/Storage/InterviewAudioStore.cs:143` | 不支持的文件格式 {e}。允许:{string.Join( | user-facing → migrated | `interviews.asset.unsupportedFormat` |
| `Infrastructure/Persistence/InterviewsDbSeeder.cs:48` | Interviews 列回填检查完成 | log | structured log template |
| `Infrastructure/Persistence/InterviewsDbSeeder.cs:50` | Interviews 数据库就绪(仅建表,不写入任何种子数据) | log | structured log template |
| `Infrastructure/Persistence/JobsRoundsReconciler.cs:39` | S10 对账:未找到 jobs.interview_rounds(Jobs 迁移未执行或已删表),跳过 | log | structured log template |
| `Infrastructure/Persistence/JobsRoundsReconciler.cs:84` | S10 对账完成:缺失候选 {Missing},插入 {Inserted},跳过(无条目,待 S11 建条目后再补写){NoEntry},跳过(多条目歧义,不猜){Ambiguou | log | structured log template |
| `Infrastructure/Services/AnalysisJobDispatcher.cs:38` | 分析任务派发器已启动(轮询 {Interval}s,卡单阈值 {Stuck}m) | log | structured log template |
| `Infrastructure/Services/AnalysisJobDispatcher.cs:55` | 任务派发循环异常,下一轮重试 | log | structured log template |
| `Infrastructure/Services/AnalysisJobDispatcher.cs:107` | 任务 {JobId}(条目 {EntryId})派发后 {Minutes:F0} 分钟无回写,补发一次 | log | structured log template |
| `Infrastructure/Services/AnalysisJobDispatcher.cs:124` | 任务 {JobId} 已投递(第 {Attempts} 次) | log | structured log template |
| `Infrastructure/Services/AnalysisJobDispatcher.cs:130` | 任务 {JobId} 投递失败(第 {Attempts}/{Max} 次) | log | structured log template |
| `Infrastructure/Services/AudioIntegritySweepService.cs:42` | 录音完整性巡检已启动(首巡延迟 {Initial},间隔 {Interval}) | log | structured log template |
| `Infrastructure/Services/AudioIntegritySweepService.cs:55` | 完整性巡检一轮失败,下一轮重试 | log | structured log template |
| `Infrastructure/Services/AudioIntegritySweepService.cs:78` | 完整性巡检开始:共 {Count} 个文件 | log | structured log template |
| `Infrastructure/Services/AudioIntegritySweepService.cs:101` | 完整性巡检完成:{Total} 个文件 —— 正常 {Ok},丢失 {Missing},大小不符 {Size},摘要不符 {Hash} | log | structured log template |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:42` | 转写开始 EntryId={Id} AssetId={AssetId}(路径={Path})→ 任务已登记台账,等待派发器投递 | log | structured log template / log argument |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:43` | (无本地文件) | log | structured log template / log argument |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:54` | 转写完成 EntryId={Id} AssetId={AssetId}(Len={Len}) | log | structured log template / log argument |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:66` | 分析完成 EntryId={Id} 总分={Score} | log | structured log template / log argument |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:81` | 分析失败 EntryId={Id} 原因={Reason} | log | structured log template / log argument |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:96` | 面试结果登记 EntryId={Id} 第 {Round} 轮 = {Result} → 回写 Tracker(申请 {AppId}) | log | structured log template / log argument |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:112` | 轮次排期变更 EntryId={Id} 第 {Round} 轮 → {Date} → 回写 Tracker(申请 {AppId}) | log | structured log template / log argument |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:113` | (撤销) | log | structured log template / log argument |
| `Infrastructure/Services/InterviewsIntegrationEventPublisher.cs:132` | 未知轮次结果 | other: internal | ArgumentOutOfRangeException guard |
| `Infrastructure/Services/QuestionReviewJobDispatcher.cs:36` | 逐题自动复盘派发器已启动(轮询 {Interval}s) | log | structured log template |
| `Infrastructure/Services/QuestionReviewJobDispatcher.cs:50` | 逐题自动复盘循环异常,下一轮重试 | log | structured log template |
| `Infrastructure/Services/QuestionReviewJobDispatcher.cs:78` | 复盘任务 {JobId}(轮次 {RoundId})处理完成,状态 {Status} | log | structured log template |
| `Infrastructure/Services/QuestionReviewJobDispatcher.cs:84` | 复盘任务 {JobId} 租约已丢失,停止本副本的处理(不发布) | log | structured log template |
| `Infrastructure/Services/QuestionReviewJobDispatcher.cs:90` | 复盘任务 {JobId} 失败(第 {Attempts}/{Max} 次) | log | structured log template |
| `Domain/AnalysisJob.cs:126` | 投递重试 {MaxAttempts} 次耗尽:{error} | other: persisted data | background dispatcher error stored on the job row |
| `Domain/InterviewAggregates.cs:319` | 当前状态 {Status} 不允许变更材料,请等待流程结束 | user-facing → migrated | `interviews.asset.busy` |
| `Domain/InterviewAggregates.cs:322` | 关联的轮次不存在 | user-facing → migrated | `interviews.round.linkedNotFound` |
| `Domain/InterviewAggregates.cs:334` | 文本类材料必须提供内容 | user-facing → migrated | `interviews.asset.textRequired` |
| `Domain/InterviewAggregates.cs:343` | 文本类材料必须提供内容 | user-facing → migrated | `interviews.asset.textRequired` |
| `Domain/InterviewAggregates.cs:362` | 材料不存在 | user-facing → migrated | `interviews.asset.notFound` |
| `Domain/InterviewAggregates.cs:381` | 还没有上传任何材料,无法开始转写 | user-facing → migrated | `interviews.transcription.noAssets` |
| `Domain/InterviewAggregates.cs:389` | 材料不存在 | user-facing → migrated | `interviews.asset.notFound` |
| `Domain/InterviewAggregates.cs:391` | 指定材料不是可转写的录音文件 | user-facing → migrated | `interviews.transcription.notAudio` |
| `Domain/InterviewAggregates.cs:412` | 材料不存在 | user-facing → migrated | `interviews.asset.notFound` |
| `Domain/InterviewAggregates.cs:432` | 没有可分析的转写文本,请先完成转写 | user-facing → migrated | `interviews.analysis.noTranscript` |
| `Domain/InterviewAggregates.cs:517` | 关联的轮次不存在 | user-facing → migrated | `interviews.round.linkedNotFound` |
| `Domain/InterviewAggregates.cs:531` | 问题不存在 | user-facing → migrated | `interviews.question.notFound` |
| `Domain/InterviewAggregates.cs:540` | 问题不存在 | user-facing → migrated | `interviews.question.notFound` |
| `Domain/InterviewAggregates.cs:549` | 问题不存在 | user-facing → migrated | `interviews.question.notFound` |
| `Domain/InterviewAggregates.cs:560` | 材料不存在 | user-facing → migrated | `interviews.asset.notFound` |
| `Domain/InterviewAggregates.cs:562` | 目标轮次不存在 | user-facing → migrated | `interviews.round.targetNotFound` |
| `Domain/InterviewAggregates.cs:571` | 材料不存在 | user-facing → migrated | `interviews.asset.notFound` |
| `Domain/InterviewAggregates.cs:580` | 问题不存在 | user-facing → migrated | `interviews.question.notFound` |
| `Domain/InterviewAggregates.cs:589` | 轮次不存在 | user-facing → migrated | `interviews.round.notFound` |
| `Domain/InterviewAggregates.cs:598` | 轮次不存在 | user-facing → migrated | `interviews.round.notFound` |
| `Domain/InterviewAggregates.cs:610` | 改名参数不能为空 | user-facing → migrated | `interviews.speaker.renameEmpty` |
| `Domain/InterviewAggregates.cs:651` | 轮次不存在 | user-facing → migrated | `interviews.round.notFound` |
| `Domain/InterviewAggregates.cs:678` | 轮次不存在 | user-facing → migrated | `interviews.round.notFound` |
| `Domain/InterviewAggregates.cs:697` | 轮次不存在 | user-facing → migrated | `interviews.round.notFound` |
| `Domain/InterviewAggregates.cs:708` | 待办标题不能为空 | user-facing → migrated | `interviews.action.titleRequired` |
| `Domain/InterviewAggregates.cs:722` | 待办不存在 | user-facing → migrated | `interviews.action.notFound` |
| `Domain/InterviewAggregates.cs:731` | 待办不存在 | user-facing → migrated | `interviews.action.notFound` |
| `Domain/InterviewAggregates.cs:764` | 不允许从 {Status} 直接流转到 {target} | user-facing → migrated | `interviews.entry.badTransition` |
| `Domain/InterviewAggregates.cs:1006` | 掌握度只能是 0-3(0=待练,1=练习中,2=已掌握,3=还卡壳) | user-facing → migrated | `interviews.question.masteryRange` |
| `Domain/JsonFields/JsonFieldAdapter.cs:61` | Json 字段信封版本 v={v} 高于/未知于当前支持版本 v={CurrentVersion},拒绝静默读取。 | other: internal | corrupt-data guard exception, not surfaced |

## Message keys (drafts for owner review)

Status of every row: **draft, awaiting owner review**.

| Key | en | zh-CN | fr |
|---|---|---|---|
| `interviews.entry.notFound` | Interview entry not found. | 面试条目不存在 | Entrée d’entretien introuvable. |
| `interviews.entry.badTransition` | Cannot move directly from {0} to {1}. | 不允许从 {0} 直接流转到 {1} | Impossible de passer directement de {0} à {1}. |
| `interviews.asset.notFound` | Material not found. | 材料不存在 | Document introuvable. |
| `interviews.asset.busy` | Materials cannot be changed while the entry is {0}. Wait for processing to finish. | 当前状态 {0} 不允许变更材料,请等待流程结束 | Les documents ne peuvent pas être modifiés pendant l’état {0}. Attendez la fin du traitement. |
| `interviews.asset.textRequired` | Text materials must have content. | 文本类材料必须提供内容 | Un document texte doit avoir un contenu. |
| `interviews.asset.invalidKind` | Invalid material type. | 材料类型无效 | Type de document invalide. |
| `interviews.asset.invalidPhase` | Phase must be Pre or Post. | 阶段只能是 Pre / Post | La phase doit être Pre ou Post. |
| `interviews.asset.invalidPhaseHint` | Phase must be Pre (before the interview) or Post (after the interview). | 阶段只能是 Pre(面试前) / Post(面试后) | La phase doit être Pre (avant l’entretien) ou Post (après l’entretien). |
| `interviews.asset.noLocalFile` | This material has no local file (it may be an external link or plain text). | 该材料没有本地文件(可能是外部链接或纯文本) | Ce document n’a pas de fichier local (il s’agit peut-être d’un lien externe ou de texte brut). |
| `interviews.asset.unsupportedFormat` | Unsupported file format {0}. Allowed: {1} | 不支持的文件格式 {0}。允许:{1} | Format de fichier non pris en charge : {0}. Formats acceptés : {1} |
| `interviews.audio.empty` | No audio content was received. | 没有收到音频内容 | Aucun contenu audio reçu. |
| `interviews.audio.tooLarge` | The recording exceeds the {0} MB limit. | 录音超过上限 {0}MB | L’enregistrement dépasse la limite de {0} Mo. |
| `interviews.audio.fileMissing` | The recording file is missing. You can upload it again; the integrity check flags such files. | 录音文件已丢失,可重新上传;系统巡检会标记此类资产 | Le fichier d’enregistrement est introuvable. Vous pouvez le téléverser à nouveau ; le contrôle d’intégrité signale ce type de fichier. |
| `interviews.audio.noFileTitle` | No audio file received | 没有收到音频文件 | Aucun fichier audio reçu |
| `interviews.audio.noFileDetail` | Include a file field in the form. | 请在表单里带上 file 字段。 | Ajoutez un champ file au formulaire. |
| `interviews.audio.fileRequired` | Choose a recording to upload. | 请选择要上传的录音文件 | Choisissez un enregistrement à téléverser. |
| `interviews.audio.fileNameTooLong` | The file name must be {MaxLength} characters or fewer. | 文件名长度不能超过 {MaxLength} 个字符 | Le nom du fichier ne doit pas dépasser {MaxLength} caractères. |
| `interviews.audio.durationTooLong` | A recording cannot be longer than 24 hours. | 录音时长不能超过 24 小时 | Un enregistrement ne peut pas dépasser 24 heures. |
| `interviews.transcription.noAssets` | No materials have been uploaded yet, so transcription cannot start. | 还没有上传任何材料,无法开始转写 | Aucun document n’a encore été téléversé : la transcription ne peut pas démarrer. |
| `interviews.transcription.notAudio` | The selected material is not a recording that can be transcribed. | 指定材料不是可转写的录音文件 | Le document sélectionné n’est pas un enregistrement transcriptible. |
| `interviews.analysis.noTranscript` | There is no transcript to analyse. Finish the transcription first. | 没有可分析的转写文本,请先完成转写 | Aucune transcription à analyser. Terminez d’abord la transcription. |
| `interviews.question.notFound` | Question not found. | 问题不存在 | Question introuvable. |
| `interviews.question.invalidCategory` | Invalid question type. | 问题类型无效 | Type de question invalide. |
| `interviews.question.masteryRange` | Mastery must be 0–3 (0 = to practise, 1 = practising, 2 = mastered, 3 = still stuck). | 掌握度只能是 0-3(0=待练,1=练习中,2=已掌握,3=还卡壳) | La maîtrise doit être comprise entre 0 et 3 (0 = à travailler, 1 = en cours, 2 = maîtrisé, 3 = toujours bloqué). |
| `interviews.round.notFound` | Round not found. | 轮次不存在 | Tour introuvable. |
| `interviews.round.linkedNotFound` | The linked round does not exist. | 关联的轮次不存在 | Le tour associé n’existe pas. |
| `interviews.round.targetNotFound` | The target round does not exist. | 目标轮次不存在 | Le tour cible n’existe pas. |
| `interviews.round.invalidOutcome` | Invalid round outcome. | 轮次结果无效 | Résultat de tour invalide. |
| `interviews.round.invalidTimeZone` | Invalid round time zone. | 轮次时区无效 | Fuseau horaire du tour invalide. |
| `interviews.round.numberRange` | The round number must be between 1 and 20. | 轮次应在 1-20 之间 | Le numéro de tour doit être compris entre 1 et 20. |
| `interviews.rounds.rangeInvalid` | from and to must be dates in yyyy-MM-dd format. | from / to 须为 yyyy-MM-dd | from et to doivent être des dates au format yyyy-MM-dd. |
| `interviews.rounds.rangeReversed` | to cannot be earlier than from. | to 不能早于 from | to ne peut pas être antérieur à from. |
| `interviews.rounds.rangeTooLong` | The date range can be at most {0} days. | 日期范围最多 {0} 天 | La période ne peut pas dépasser {0} jours. |
| `interviews.speaker.renameEmpty` | Both rename values are required. | 改名参数不能为空 | Les deux noms sont obligatoires pour renommer. |
| `interviews.action.titleRequired` | The to-do title cannot be empty. | 待办标题不能为空 | Le titre de la tâche ne peut pas être vide. |
| `interviews.action.notFound` | To-do not found. | 待办不存在 | Tâche introuvable. |
| `interviews.entry.companyRequired` | Company name is required. | 公司名不能为空 | Le nom de l’entreprise est obligatoire. |
| `interviews.entry.companyTooLong` | Company name must be {MaxLength} characters or fewer. | 公司名长度不能超过 {MaxLength} 个字符 | Le nom de l’entreprise ne doit pas dépasser {MaxLength} caractères. |
| `interviews.entry.roleRequired` | Job title is required. | 岗位名不能为空 | L’intitulé du poste est obligatoire. |
| `interviews.entry.roleTooLong` | Job title must be {MaxLength} characters or fewer. | 岗位名长度不能超过 {MaxLength} 个字符 | L’intitulé du poste ne doit pas dépasser {MaxLength} caractères. |
| `interviews.emails.required` | emails cannot be empty. | emails 不能为空 | emails ne peut pas être vide. |
| `interviews.request.invalidIds` | ids contains an invalid GUID | ids 含非法 Guid | ids contient un GUID invalide |
| `interviews.request.emptyBody` | The request body is empty | 请求体为空 | Le corps de la requête est vide |
| `interviews.query.tooManyIds` | You can query at most {0} applications at once. | 一次最多查询 {0} 个投递 | Vous pouvez interroger au maximum {0} candidatures à la fois. |
| `interviews.prepReport.noHistory` | There is no previous version to restore. | 没有可恢复的上一版 | Aucune version précédente à restaurer. |
| `interviews.review.noQuestions` | This round has no questions yet. Extract Q&A from the transcript or add questions manually first. | 本轮还没有题目,请先从转写抽取问答或手工添加题目。 | Ce tour n’a pas encore de questions. Extrayez d’abord les questions-réponses de la transcription ou ajoutez-les manuellement. |
| `interviews.extract.noTranscript` | This round has no transcript to extract from yet. | 本轮还没有转写材料可抽取。 | Ce tour n’a pas encore de transcription à exploiter. |
| `interviews.ai.notConfigured` | AI is not configured. Set up model credentials in Settings first. | AI 未配置:请先在设置里配置模型凭据。 | L’IA n’est pas configurée. Configurez d’abord les identifiants du modèle dans les paramètres. |
| `interviews.ai.badJson` | The AI response could not be read as JSON. Please try again. | AI 返回内容无法解析为 JSON,请重试。 | La réponse de l’IA n’a pas pu être lue comme du JSON. Veuillez réessayer. |
| `interviews.ai.incompleteJson` | The AI response JSON is incomplete. Please try again. | AI 返回 JSON 结构不完整,请重试。 | Le JSON renvoyé par l’IA est incomplet. Veuillez réessayer. |
| `interviews.prepPlan.notFound` | Prep plan not found. | 备考方案不存在 | Plan de préparation introuvable. |
| `interviews.guidance.notFound` | Guidance material not found. | 指导材料不存在 | Document de conseils introuvable. |
| `interviews.reminder.notFound` | Reminder not found. | 提醒不存在 | Rappel introuvable. |
| `interviews.story.idRequired` | Story id is required. | 故事 id 必填 | L’identifiant de l’histoire est obligatoire. |
| `interviews.story.idTooLong` | Story id must be {MaxLength} characters or fewer. | 故事 id 长度不能超过 {MaxLength} 个字符 | L’identifiant de l’histoire ne doit pas dépasser {MaxLength} caractères. |
| `interviews.story.titleRequired` | Story title is required. | 故事标题必填 | Le titre de l’histoire est obligatoire. |
| `interviews.story.titleTooLong` | Story title must be {MaxLength} characters or fewer. | 故事标题长度不能超过 {MaxLength} 个字符 | Le titre de l’histoire ne doit pas dépasser {MaxLength} caractères. |
| `interviews.story.tooMany` | Too many stories in one import. | 一次导入的故事数过多 | Trop d’histoires dans une seule importation. |
| `interviews.debrief.tooMany` | Too many debriefs in one import. | 一次导入的复盘数过多 | Trop de bilans dans une seule importation. |
| `interviews.debrief.keyRequired` | A debrief must have an archive key. | 复盘必须带归档键 | Un bilan doit avoir une clé d’archivage. |
| `interviews.import.keyTooLong` | The archive key must be {MaxLength} characters or fewer. | 归档键长度不能超过 {MaxLength} 个字符 | La clé d’archivage ne doit pas dépasser {MaxLength} caractères. |
| `interviews.debrief.tooLong` | The debrief is too long. | 复盘内容过长 | Le bilan est trop long. |
| `interviews.pasted.tooMany` | Too many pasted materials in one import. | 一次导入的粘贴材料数过多 | Trop de documents collés dans une seule importation. |
| `interviews.pasted.keyRequired` | Pasted material must have an archive key. | 粘贴材料必须带归档键 | Un document collé doit avoir une clé d’archivage. |
| `interviews.pasted.tooLong` | The pasted material is too long. | 粘贴材料过长 | Le document collé est trop long. |
| `interviews.story.saveConflict` | Saving the story conflicted with a concurrent request. Refresh and try again. | 故事保存与并发请求冲突,请刷新后重试 | L’enregistrement de l’histoire est entré en conflit avec une requête simultanée. Actualisez puis réessayez. |
| `interviews.story.importConflict` | Importing stories conflicted with a concurrent request. Please try again. | 故事导入与并发请求冲突,请重试 | L’importation des histoires est entrée en conflit avec une requête simultanée. Veuillez réessayer. |
| `interviews.debrief.importConflict` | Importing debriefs conflicted with a concurrent request. Please try again. | 复盘导入与并发请求冲突,请重试 | L’importation des bilans est entrée en conflit avec une requête simultanée. Veuillez réessayer. |
| `interviews.pasted.importConflict` | Importing pasted materials conflicted with a concurrent request. Please try again. | 粘贴材料导入与并发请求冲突,请重试 | L’importation des documents collés est entrée en conflit avec une requête simultanée. Veuillez réessayer. |
| `interviews.mailbox.invalidProvider` | Invalid mailbox type. | 邮箱类型无效 | Type de boîte mail invalide. |
| `interviews.mailbox.imapNotAvailableConnect` | IMAP is not supported yet. Only Gmail and Outlook can be connected for now. | IMAP 兜底尚未落地（票 240 剩余项），本轮仅支持 Gmail / Outlook。 | IMAP n’est pas encore pris en charge. Seuls Gmail et Outlook peuvent être connectés pour l’instant. |
| `interviews.mailbox.imapNotAvailable` | IMAP is not supported yet. | IMAP 兜底尚未落地。 | IMAP n’est pas encore pris en charge. |
| `interviews.mailbox.oauthNotConfigured` | OAuth credentials for {0} are not configured. Fill them in on the OAuth credentials card of the Mailbox page first. | 未配置 {0} 的 OAuth 凭据，请先在 Mailbox 页的 OAuth 凭据卡中填写。 | Les identifiants OAuth pour {0} ne sont pas configurés. Renseignez-les d’abord dans la carte « Identifiants OAuth » de la page Boîte mail. |
| `interviews.mailbox.stateInvalid` | The authorisation session has expired or is invalid. Please reconnect. | 授权会话已过期或无效，请重新连接。 | La session d’autorisation a expiré ou n’est pas valide. Veuillez vous reconnecter. |
| `interviews.mailbox.noRefreshToken` | No refresh token was returned (offline access may not have been granted). Disconnect, reconnect, and allow offline access on the consent page. | 未拿到 refresh token（可能未勾选离线访问）。请断开后重新连接，并在授权页确认允许离线访问。 | Aucun jeton d’actualisation n’a été reçu (l’accès hors ligne n’a peut-être pas été accordé). Déconnectez-vous, reconnectez-vous et autorisez l’accès hors ligne sur la page de consentement. |
| `interviews.mailbox.noAccountEmail` | Could not read the authorised account’s email address. Please reconnect. | 无法读取授权账号邮箱，请重新连接。 | Impossible de lire l’adresse e-mail du compte autorisé. Veuillez vous reconnecter. |
| `interviews.mailbox.connectionNotFound` | Mailbox connection not found. | 邮箱连接不存在 | Connexion à la boîte mail introuvable. |
| `interviews.mailbox.pendingNotFound` | Pending email not found. | 待确认邮件不存在 | E-mail en attente introuvable. |
| `interviews.mailbox.chooseEntry` | Choose the interview entry to file it under first. | 请先选择要归档的面试条目。 | Choisissez d’abord l’entrée d’entretien dans laquelle le classer. |
| `interviews.mailbox.connectionExpired` | The mailbox connection is no longer valid. Please reconnect. | 邮箱连接已失效，请重新连接。 | La connexion à la boîte mail n’est plus valide. Veuillez vous reconnecter. |
| `interviews.mailbox.originalNotFound` | The original email was not found (it may have been deleted from the mailbox). | 邮件原文不存在（可能已在邮箱中删除） | L’e-mail d’origine est introuvable (il a peut-être été supprimé de la boîte mail). |
| `interviews.mailbox.duplicate` | This email has already been imported. | 该邮件已导入过（去重键命中）。 | Cet e-mail a déjà été importé. |
| `interviews.mailbox.oauthFieldsRequired` | Client ID and Redirect URI are both required. | Client ID 与 Redirect URI 均不能为空。 | Le Client ID et la Redirect URI sont tous deux obligatoires. |
| `interviews.mailbox.clientSecretRequired` | A Client Secret is required the first time you save. | 首次保存必须填写 Client Secret。 | Un Client Secret est obligatoire lors du premier enregistrement. |
| `interviews.mailbox.secretUnreadable` | The saved OAuth credentials cannot be decrypted. Clear them and save again. | 已保存的 OAuth 凭据无法解密，请清除后重新保存。 | Les identifiants OAuth enregistrés ne peuvent pas être déchiffrés. Effacez-les puis enregistrez-les à nouveau. |
| `interviews.mailbox.providerNotSupported` | IMAP is not supported yet; provider {0} is unavailable. | IMAP 兜底尚未落地（票 240 剩余项），暂不支持 provider={0}。 | IMAP n’est pas encore pris en charge ; le fournisseur {0} n’est pas disponible. |
| `interviews.mailbox.rateLimitedRetryIn` | The mailbox is rate limited. Try again in {0} seconds. | 邮箱限流，请 {0} 秒后重试。 | La boîte mail est limitée en débit. Réessayez dans {0} secondes. |
| `interviews.mailbox.rateLimited` | The mailbox is rate limited. Please try again later. | 邮箱限流，请稍后重试。 | La boîte mail est limitée en débit. Veuillez réessayer plus tard. |
| `interviews.mailbox.refreshCancelled` | Refresh cancelled. | 刷新已取消。 | Actualisation annulée. |
| `interviews.mailbox.fetchFailed` | “{0}” could not be fetched: {1} | 《{0}》取信失败：{1} | « {0} » n’a pas pu être récupéré : {1} |
| `interviews.mailbox.saveFailed` | “{0}” could not be saved: {1} | 《{0}》保存失败：{1} | « {0} » n’a pas pu être enregistré : {1} |
| `interviews.mailbox.importFailed` | “{0}” could not be imported: {1} | 《{0}》导入失败：{1} | « {0} » n’a pas pu être importé : {1} |
| `interviews.mailbox.noRawMessage` | The mailbox did not return the original message, so nothing was stored. | 邮箱未返回原文（$value/format=raw 失败），不存假原文。 | La boîte mail n’a pas renvoyé le message d’origine ; rien n’a été enregistré. |
| `interviews.mailbox.rawDecodeFailed` | The original message could not be decoded, so nothing was stored. | 原文解码失败，不存假原文。 | Le message d’origine n’a pas pu être décodé ; rien n’a été enregistré. |
| `interviews.mailbox.emptyBody` | The email has no body. | 邮件无正文内容。 | L’e-mail n’a pas de contenu. |
| `interviews.mailbox.gmailAuthExpired` | Gmail authorisation has expired (401). Please reconnect the mailbox. | Gmail 授权失效（401），请重新连接邮箱。 | L’autorisation Gmail a expiré (401). Veuillez reconnecter la boîte mail. |
| `interviews.mailbox.gmailQuotaExhausted` | Gmail quota exhausted. Please try again later. | Gmail 配额已耗尽，请稍后重试。 | Quota Gmail épuisé. Veuillez réessayer plus tard. |
| `interviews.mailbox.gmailRateLimited` | Gmail is rate limiting requests (429). Please try again later. | Gmail 限流（429），请稍后重试。 | Gmail limite les requêtes (429). Veuillez réessayer plus tard. |
| `interviews.mailbox.gmailApiError` | Gmail API error {0}: {1} | Gmail API 错误 {0}：{1} | Erreur de l’API Gmail {0} : {1} |
| `interviews.mailbox.gmailNoAccessToken` | The Gmail token response has no access_token. | Gmail token 响应缺 access_token。 | La réponse de jeton Gmail ne contient pas d’access_token. |
| `interviews.mailbox.outlookAuthExpired` | Outlook authorisation has expired (401). Please reconnect the mailbox. | Outlook 授权失效（401），请重新连接邮箱。 | L’autorisation Outlook a expiré (401). Veuillez reconnecter la boîte mail. |
| `interviews.mailbox.outlookRateLimited` | Outlook is rate limiting requests (429). Please try again later. | Outlook 限流（429），请稍后重试。 | Outlook limite les requêtes (429). Veuillez réessayer plus tard. |
| `interviews.mailbox.graphApiError` | Graph API error {0}: {1} | Graph API 错误 {0}：{1} | Erreur de l’API Graph {0} : {1} |
| `interviews.mailbox.graphNoAccessToken` | The Graph token response has no access_token. | Graph token 响应缺 access_token。 | La réponse de jeton Graph ne contient pas d’access_token. |
