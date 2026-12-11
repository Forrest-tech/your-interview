# S15 live check (2026-12-10)

Branch `feature/s15-email-reminders` (stacked on `feature/s05-email-verification`). Stack: isolated compose project `yi-s15`, services `rabbitmq`, `identity`, `interviews`, `gateway` only (`--no-deps`), gateway on `127.0.0.1:5230`, email provider `Log`. Database `yi_s15_live` on the test Postgres (5434), created for this check and dropped at teardown. Real DB (5432), gateway 5200, web 4200, and the `yi-test` project were not used. Containers are named `s15live-*` (the compose file's fixed names belong to the main dev stack and were left alone).

## 1. Start

- `docker compose -p yi-s15 -f docker-compose.yml -f <scratch override> up -d --build --no-deps rabbitmq identity interviews gateway`
- Override (scratch, not committed) points `ConnectionStrings__Identity` and `ConnectionStrings__InterviewsDb` at `Host=host.docker.internal;Port=5434;Database=yi_s15_live`, renames the containers, sets `Gateway__AllowDevRoutes=true`, and publishes only `127.0.0.1:5230`.
- identity and interviews became healthy; EF applied the full history on the empty database, including `S15_ReminderEmailPreference` and `S15_RoundTimeZoneAndReminderEmail`.

## 2. Walkthrough (`s15_live.py`, stdlib HTTP through the gateway)

```
1 gateway ready
2 register: 202 verificationRequired
3 verify-email: 200
4 login: 200
5 me: timeZone=America/Toronto reminderEmailEnabled=True
6 PUT me (timeZone America/Toronto, reminderEmailEnabled true): 200, persisted
7 create entry: 201
8 add round: 201
9 set round stage Technical, date 2026-12-11, time 05:52, timeZone Asia/Shanghai: 204
   (start = 2026-12-10T21:52Z, which is 10 minutes ahead of the run, so both reminders are already due)
10 GET /reminders?timeZone=America/Toronto: DayBefore 2026-12-09T21:52Z, HourBefore 2026-12-10T20:52Z,
   startAt 2026-12-11T05:52+08:00
11 dispatcher tick + identity consumer: 2 round-reminder rows, status Sent, attempts 1, culture zh
   StartsAt "2026-12-10 16:52 (America/Toronto)" on both (match with the expected Toronto local time)
   LeadTime "1 天后" / "1 小时后"; ReviewUrl http://localhost:5230/playbook/<entry>
13 after another dispatcher cycle: still 2 rows (once per reminder)
14 PUT me reminderEmailEnabled=false: 200; 15 GET me after: reminderEmailEnabled=False
16 second round (Final, Asia/Shanghai, starts in 30 min) with preference off: 204
17 after 2 min: still 2 round-reminder rows in total (no email enqueued while off)
```

## 3. Database and logs after the walkthrough

- `interviews.rounds."TimeZone"` = `Asia/Shanghai` for the Shanghai rounds, `America/Toronto` for the profile-only data.
- `interviews.round_reminders`: every reminder has `EmailDispatchedAt` set, including the two rounds with preference off. Those were published, and identity skipped them. Dispatch happens once per reminder.
- `identity.email_outbox` (template `round-reminder`): 4 rows, all Sent, attempts 1, idempotency keys `reminder:{ReminderId}`, unique per reminder. Two come from the first run (see section 4) and two from the rerun.
- Logs: interviews "轮次提醒已发布" 2 lines in the rerun container; identity "邮件已投递" 6 lines in total.

## 4. Defect found and fixed during this check

The first run showed `StartsAt` one day early (DayBefore email) and one hour early (HourBefore email). The dispatcher put the trigger time (`RemindAt`) into `RoundReminderDue.StartsAtUtc` instead of the round start. Fixed in `ReminderDueDispatcher.cs` (start is recomputed from the round's date, time, and zone), and `ReminderDueDispatcherTests` now asserts `StartsAtUtc == 2026-12-11T02:00Z` for a Shanghai 10:00 round. The Interviews image was rebuilt and recreated, and the walkthrough was run again. The rerun shows the correct local time. The two first-run emails remain in the outbox with the wrong time, because they were already sent on the buggy build. The fixed rerun is the evidence.

## 5. Not covered by this check

- Browser walkthrough of the Profile toggle and reminder banner. The toggle is verified by tsc, ng build, and Jest, and the API round trip (PUT and GET `/auth/me`) is verified above.
- Real SES delivery. `Email__Provider=Log`, nothing was sent.
- RabbitMQ was reached over the compose network; the Messaging:Enabled=false no-op path is not exercised.

## 6. Teardown

- `docker compose -p yi-s15 down` (no `-v`), then `DROP DATABASE yi_s15_live` on the test Postgres. Dev stack containers (`yourinterview-*`) untouched.
