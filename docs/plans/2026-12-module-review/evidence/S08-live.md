# S08 活体验证(隔离栈)

**范围说明(诚实口径)**:本次活体只起了隔离栈 `yi-s08live`(`docker-compose.s08-live.yml`):
专属 Postgres(宿主 5440)+ Identity(宿主 5210,直连,无网关),消息总线关闭(`Messaging__Enabled=false`)。
主栈(端口 4200/5200/5432/5672、容器 `yourinterview-*`)未触碰;未使用 `yi-test` 项目;拆除为 `docker compose -p yi-s08live down`(未加 `-v`)。

**未覆盖**:跨服务清理的确认链路(Jobs/Interviews/Knowledge/Assessment/Analytics/AiGateway/Worker 收到 `UserDataPurgeRequested` 后回报 `UserDataPurged`)
需要 RabbitMQ 与各服务,本隔离栈未起。该链路由各服务的消费者测试在真测试库 5434 上验证(见 commit 测试数字)。
因此下表第 9 步显示 7 个服务均未确认,账号停留在 `Purging`,硬删未发生 —— 这是预期的栈内限制,不是通过。

Time travel:第 8 步把 `DeletionScheduledFor` 手动改到过去,以代替等待 30 天;扫描间隔在本栈设为 1 分钟(`AccountDeletion__SweepIntervalMinutes=1`)。

## 活体步骤与输出(节选)

```
## 0. health
GET /health/live -> 200
## 1. register
{"status":"verificationRequired","email":"s08live-…@test.local"}   HTTP 202
## 2. dev outbox -> verify-email token -> POST /api/auth/verify-email   HTTP 200 (session issued)
## 3. login -> access token (943 chars)
## 4. DELETE /api/auth/me {password}
{"status":"pendingDeletion","scheduledFor":"2027-01-09T21:11:59Z"}   HTTP 202   (30 天)
## 5. refresh with the pre-deletion refresh token -> 401 (tokens revoked immediately)
## 6. login during grace period
{"status":409,"code":"auth.pendingDeletion","scheduledFor":"2027-01-09T21:11:59Z"}   HTTP 409
## 7. POST /api/auth/restore {email,password} -> HTTP 200 (session), profile email matches
   DB status after restore: Active
## 8. DELETE /api/auth/me again -> 202; UPDATE identity.users SET DeletionScheduledFor = now()-1min
## 9. sweeper -> Status = Purging; user_purge_status: 7 rows (aigateway, analytics, assessment,
   interviews, jobs, knowledge, worker), Attempts=1, ConfirmedAt null (no bus in this stack)
## 10. login while Purging -> HTTP 401
## 11. identity log:
   [21:11:44 INF] 账号清理扫描已启动(间隔 1 分钟)
   [21:12:44 INF] 账号清理一轮完成:到期 1,广播 1,硬删 0
```

Result: self-service deletion, 409 notice with scheduled date, token revocation, restore within grace,
expiry → Purging with seven seeded services, hourly sweep and broadcast attempt, Purging login blocked — **pass**.
Cross-service confirmation and final hard delete — **not exercised live** (covered by consumer tests only).
