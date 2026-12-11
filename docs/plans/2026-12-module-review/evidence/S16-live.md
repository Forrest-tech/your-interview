# S16 live check (2026-12-10)

Isolated stack, own compose project `yi-s16` (not 4200/5200/5432):

- Gateway `127.0.0.1:5240` (gateway probes restricted to `identity,jobs` via env override in a scratch file, not committed).
- Frontend dev server `127.0.0.1:4240`, proxy to 5240.
- Identity, Jobs and Gateway built from this branch (commit `9f112f8`) and started with `docker compose -p yi-s16 ... up -d --build --no-deps identity jobs gateway`.
- Database: TEST database on 5434 only (`docker-compose.test.yml`), migration `S16_TrackerPreferences` applied to the test DB. The real DB (5432) was checked read-only: latest migration still `20261026195430_AlignInterviewRoundsXminSnapshot`.
- RabbitMQ: the existing test container `yourinterview-rabbit-test` was connected to the `yi-s16_default` network with alias `rabbitmq` (the Jobs liveness probe needs a broker). Nothing was restarted.

Command:

    cd web && E2E_PASSWORD=<ADMIN_PASSWORD from .env> E2E_API=http://127.0.0.1:5240 E2E_WEB=http://127.0.0.1:4240 \
      E2E_TEST_DB_CONTAINER=yourinterview-postgres-test npx playwright test e2e/s16-tracker-prefs.spec.ts --reporter=list

Result (exit 0):

```
  ✓  1 e2e/s16-tracker-prefs.spec.ts:59:7 › 票73 / S16 · Tracker 收藏与停滞阈值 › 收藏一张卡片后,「只看收藏」只保留收藏的投递,且收藏跨刷新保留 (2.9s)
  ✓  2 e2e/s16-tracker-prefs.spec.ts:94:7 › 票73 / S16 · Tracker 收藏与停滞阈值 › 把停滞阈值调到 3 天后,4 天前的投递出现停滞徽标;阈值在新会话中保持 (2.2s)
  2 passed (7.1s)
```

What the two tests do on the live stack:

1. Favourite a card in the list, turn on "Favorites only" (only the favourite stays), turn it off, reload: the favourite is still lit (stored on the server).
2. Seed an Applied application, backdate it 4 days in the test DB, keep the threshold at 14 (no badge), set the threshold to 3 in the settings popover (badge appears), then open a fresh browser context with no local state: the badge is still there and the popover reads 3.

Teardown: `docker compose -p yi-s16 down` (no volume removal). See the commit message for the Jest, Jobs and build counts.
