import { execFileSync } from 'node:child_process';
import { expect, test, type APIRequestContext } from '@playwright/test';
import { API, apiLogin, deleteApplication, seedAuth, type Auth } from './helpers';

/**
 * 票73 / S16 E2E:收藏(只看收藏在列表生效)、停滞阈值(徽标随阈值变化)、
 * 偏好跨会话持久化(新上下文读回同一阈值)。
 *
 * 停滞用例需要把种子投递的时间回拨 N 天:这只能写库,因此要求显式给出**测试库**
 * 容器名 E2E_TEST_DB_CONTAINER(即 yourinterview-postgres-test,端口 5434)。
 * 未提供则跳过该用例 —— 绝不对真实库(5432)执行回拨。
 */
const RUN = Date.now().toString(36);
const CO = `S16Co-${RUN}`;
const ROLE_FAV = `S16Fav-${RUN}`;
const ROLE_PLAIN = `S16Plain-${RUN}`;
const ROLE_OLD = `S16Old-${RUN}`;
const DB_CONTAINER = process.env['E2E_TEST_DB_CONTAINER'];
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

async function authHeaders(auth: Auth) {
  return { Authorization: `Bearer ${auth.token}` };
}

async function createApplication(request: APIRequestContext, auth: Auth, role: string, status: string): Promise<string> {
  const co = await request.post(`${API}/api/jobs/companies`, {
    headers: await authHeaders(auth), data: { name: CO },
  });
  if (!co.ok()) throw new Error(`[e2e] 建公司失败 HTTP ${co.status()}`);
  const companyId = ((await co.json()) as { id: string }).id;
  const r = await request.post(`${API}/api/jobs/applications`, {
    headers: await authHeaders(auth), data: { companyId, role, status },
  });
  if (!r.ok()) throw new Error(`[e2e] 建投递失败 HTTP ${r.status()} ${(await r.text()).slice(0, 200)}`);
  return ((await r.json()) as { id: string }).id;
}

/** 把投递的更新时间与全部状态变更回拨 N 天(仅测试库)。 */
function backdateInTestDb(id: string, days: number): void {
  if (!DB_CONTAINER) throw new Error('E2E_TEST_DB_CONTAINER 未设置');
  if (!UUID.test(id)) throw new Error(`非法投递 id: ${id}`);
  const n = Math.trunc(days);
  const sql =
    `UPDATE jobs.applications SET "UpdatedAt" = now() - interval '${n} days' WHERE "Id" = '${id}';` +
    `UPDATE jobs.application_status_changes SET "ChangedAt" = now() - interval '${n} days' WHERE "ApplicationId" = '${id}';`;
  execFileSync('docker', ['exec', DB_CONTAINER, 'psql', '-U', 'postgres', '-d', 'yourinterview', '-v', 'ON_ERROR_STOP=1', '-c', sql],
    { stdio: 'pipe' });
}

async function setStaleDaysViaApi(request: APIRequestContext, auth: Auth, staleDays: number): Promise<void> {
  const cur = await request.get(`${API}/api/jobs/preferences`, { headers: await authHeaders(auth) });
  const p = (await cur.json()) as { weeklyGoal: number; version: number };
  await request.put(`${API}/api/jobs/preferences`, {
    headers: await authHeaders(auth), data: { staleDays, weeklyGoal: p.weeklyGoal, version: p.version },
  });
}

test.describe('票73 / S16 · Tracker 收藏与停滞阈值', () => {
  test('收藏一张卡片后,「只看收藏」只保留收藏的投递,且收藏跨刷新保留', async ({ page, request }) => {
    const auth = await apiLogin(request);
    const favId = await createApplication(request, auth, ROLE_FAV, 'Applied');
    const plainId = await createApplication(request, auth, ROLE_PLAIN, 'Applied');
    try {
      await page.addInitScript(() => { try { localStorage.setItem('yi-tracker-view', 'list'); } catch { /* 忽略 */ } });
      await seedAuth(page, auth);
      await page.goto('/tracker');

      const favRow = page.locator('.list-row', { hasText: ROLE_FAV });
      const plainRow = page.locator('.list-row', { hasText: ROLE_PLAIN });
      await expect(favRow).toBeVisible({ timeout: 30_000 });
      await expect(plainRow).toBeVisible();

      await favRow.locator('.fav-btn').click();
      await expect(favRow.locator('.fav-btn mat-icon')).toHaveText('favorite', { timeout: 10_000 });

      await page.getByTestId('tracker-fav-only').click();
      await expect(favRow, '收藏的投递应保留').toBeVisible();
      await expect(plainRow, '未收藏的投递应被过滤').toHaveCount(0);

      await page.getByTestId('tracker-fav-only').click();
      await expect(plainRow, '关闭开关后恢复全部').toBeVisible();

      // 跨刷新:收藏来自后端,刷新后仍点亮
      await page.reload();
      await expect(page.locator('.list-row', { hasText: ROLE_FAV }).locator('.fav-btn mat-icon'))
        .toHaveText('favorite', { timeout: 30_000 });
    } finally {
      await request.delete(`${API}/api/jobs/favorites/${favId}`, { headers: await authHeaders(auth) });
      await deleteApplication(request, auth.token, favId);
      await deleteApplication(request, auth.token, plainId);
    }
  });

  test('把停滞阈值调到 3 天后,4 天前的投递出现停滞徽标;阈值在新会话中保持', async ({ page, browser, request }) => {
    test.skip(!DB_CONTAINER, '需要 E2E_TEST_DB_CONTAINER(测试库容器)才能回拨投递时间;未提供则跳过');
    const auth = await apiLogin(request);
    await setStaleDaysViaApi(request, auth, 14);
    const oldId = await createApplication(request, auth, ROLE_OLD, 'Applied');
    try {
      backdateInTestDb(oldId, 4);

      await page.addInitScript(() => { try { localStorage.setItem('yi-tracker-view', 'list'); } catch { /* 忽略 */ } });
      await seedAuth(page, auth);
      await page.goto('/tracker');
      const row = page.locator('.list-row', { hasText: ROLE_OLD });
      await expect(row).toBeVisible({ timeout: 30_000 });
      await expect(row.locator('.stale-badge'), '默认 14 天阈值下不算停滞').toHaveCount(0);

      await page.getByTestId('tracker-settings-gear').click();
      const input = page.getByTestId('pref-stale-days');
      // 保存是防抖的:等写入落库后再开新上下文,否则新页面可能先于 PUT 读到旧值
      const saved = page.waitForResponse(
        (r) => r.url().includes('/api/jobs/preferences') && r.request().method() === 'PUT' && r.ok());
      await input.fill('3');
      await page.getByTestId('tracker-settings-gear').click(); // 关闭浮层
      await expect(row.locator('.stale-badge'), '阈值 3 天后应出现停滞徽标').toBeVisible({ timeout: 10_000 });
      await saved;

      // 新上下文(无本地状态):阈值应从账号读回
      const ctx = await browser.newContext();
      try {
        const p2 = await ctx.newPage();
        await seedAuth(p2, auth);
        await p2.goto('/tracker');
        await expect(p2.locator('.list-row', { hasText: ROLE_OLD }).locator('.stale-badge'))
          .toBeVisible({ timeout: 30_000 });
        await p2.getByTestId('tracker-settings-gear').click();
        await expect(p2.getByTestId('pref-stale-days')).toHaveValue('3');
      } finally {
        await ctx.close();
      }
    } finally {
      await setStaleDaysViaApi(request, auth, 14);
      await deleteApplication(request, auth.token, oldId);
    }
  });
});
