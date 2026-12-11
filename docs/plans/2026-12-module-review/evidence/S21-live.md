# S21 活体证据:Analysis.Worker 语音识别模拟(2026-12-11)

## 已模拟(本地,无需任何外部账号)

- 配置开关:`Speech:Provider=Fake`(环境变量 `Speech__Provider=Fake`)。未配置或其它值一律走 Azure,生产行为不变。
- 语音识别:`FakeSpeechRecognizer` 替代 `AzureSpeechClient`。固定转写文本、固定逐词时间轴(词距 0.35s、词长 0.30s)、固定准确度 90;`FluencyScore` 为 null(与 Free F0 层一致,不编造)。
- 用户 Speech 密钥:假模式下 Worker 不调用 AiGateway 的凭据端点,使用占位凭据,不发往任何上游。
- 管线其余部分不变:音频规整(标准 WAV 直通,无需 ffmpeg)、分段、说话人标注、指标、诊断、回写 Interviews。

## 测试结果(本机 Docker SDK 容器,测试库 5434 串行锁)

- `src/Analysis.Worker.Tests` 全量:134 通过,0 失败。
- 其中 S21 新增 `FakeSpeechProviderTests`:9 通过,0 失败。覆盖假识别形状、开关默认值、端到端回写(不访问 Azure、不解析用户密钥)、默认模式仍要求用户密钥。

## 仍需真实 Azure 密钥才能验证

- 真实 Azure Speech 是否接受 Worker 发出的音频(webm/wav 上传、分片、Pronunciation-Assessment 头)。
- 真实 F0 层返回的 `DisplayText` / `Duration` 字段格式与逐词评估输出。
- 真实识别质量与指标数值(语速、停顿、填充词)。
- 真实密钥经 AiGateway 下发到用户凭据后的端到端分析(`speech.notConfigured` 路径在真实配置下的行为)。

注意:`InterviewAnalysisCompleted` 由 Interviews 服务在收到 Worker 回写后发布,本轮验证的是 Worker 回写的 payload。
