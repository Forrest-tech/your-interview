import { expect, test, type APIRequestContext } from '@playwright/test';
import { API, apiLogin, deleteApplication, seedAuth, type Auth } from './helpers';

/**
 * S22(module-review 2026-12)E2E:求职漏斗的"曾到达 / 当前 / 转化率"口径。
 *
 * 数据走真实后端:经 API 建一家公司与两条投递,逐级推进到 Interview;再把其中一条
 * 退回(Interview → Paused → Applied)。随后:
 *  - 漏斗接口 reached ≥ current(每个阶段),reached 不因退回而减少;
 *  - 分析页三列标签"曾到达 / 转化率 / 当前"与口径说明可见,转化率为百分比或破折号;
 *  - 仪表盘 Pipeline Band 标注"当前在各阶段的投递数"。
 * 断言只针对关系(reached ≥ current),不依赖测试账号里已有的数据量。
 */

const WEB = process.env['E2E_WEB'] ?? 'http://127.0.0.1:4200';

async function authed(request: APIRequestContext, auth: Auth, path: string, body?: unknown) {
  const init = { headers: { Authorization: `Bearer ${auth.token}` }, data: body };
  return body === undefined ? request.get(`${API}${path}`, init) : request.post(`${API}${path}`, init);
}

async function changeStatus(request: APIRequestContext, auth: Auth, id: string, status: string) {
  const r = await authed(request, auth, `/api/jobs/applications/${id}/status`, { status, note: null, rejectionReason: null });
  expect(r.ok(), `状态流转 ${status} 应成功`).toBeTruthy();
}

test.describe('S22 · 漏斗曾到达 / 当前 / 转化率', () => {
  test('退回的投递不减少"曾到达",且 reached ≥ current', async ({ page, request }) => {
    const auth = await apiLogin(request);
    const stamp = Date.now().toString(36);

    const co = await authed(request, auth, '/api/jobs/companies', { name: `E2E S22 ${stamp}`, companyType: 'Unknown' });
    expect(co.ok()).toBeTruthy();
    const companyId = ((await co.json()) as { id: string }).id;

    const created: string[] = [];
    try {
      const a1 = await authed(request, auth, '/api/jobs/applications', { companyId, role: `S22-A ${stamp}`, status: 'Applied' });
      expect(a1.ok()).toBeTruthy();
      const id1 = ((await a1.json()) as { id: string }).id;
      created.push(id1);

      const a2 = await authed(request, auth, '/api/jobs/applications', { companyId, role: `S22-B ${stamp}`, status: 'Applied' });
      expect(a2.ok()).toBeTruthy();
      created.push(((await a2.json()) as { id: string }).id);

      // 两条都推进到 Interview,再把第一条退回:Interview → Paused → Applied
      for (const id of created) await changeStatus(request, auth, id, 'Interview');
      await changeStatus(request, auth, id1, 'Paused');
      await changeStatus(request, auth, id1, 'Applied');

      // 接口口径:每个阶段 reached ≥ current;首阶段无转化率;Interview 的曾到达 ≥ 2(退回不减)
      const f = await authed(request, auth, '/api/analytics/funnel');
      expect(f.ok()).toBeTruthy();
      const funnel = (await f.json()) as {
        stages: { stage: string; reached: number; current: number | null; conversionFromPrevious: number | null }[];
      };
      expect(funnel.stages.map((s) => s.stage)).toEqual(['Applied', 'Screen', 'Interview', 'Offer', 'Accepted']);
      for (const s of funnel.stages) {
        if (s.current != null) expect(s.reached, `${s.stage}: reached ≥ current`).toBeGreaterThanOrEqual(s.current);
      }
      const interview = funnel.stages.find((s) => s.stage === 'Interview')!;
      expect(interview.reached).toBeGreaterThanOrEqual(2);
      expect(funnel.stages[0].conversionFromPrevious ?? null).toBeNull(); // 首阶段无前序(序列化时可能省略该键)

      // 分析页:三列标签与口径说明可见(中英文任一)
      await seedAuth(page, auth);
      await page.goto(`${WEB}/analytics`);
      const card = page.locator('mat-card', { hasText: /曾到达|Ever reached/ }).first();
      await expect(card).toBeVisible();
      await expect(card.locator('.funnel-head')).toContainText(/曾到达|Ever reached/);
      await expect(card.locator('.funnel-head')).toContainText(/转化率|Conversion/);
      await expect(card.locator('.funnel-head')).toContainText(/当前|Current/);
      await expect(card.locator('.funnel-note').first()).toBeVisible();

      // 仪表盘:Pipeline Band 标注为"当前"
      await page.goto(`${WEB}/dashboard`);
      await expect(page.locator('.band-current')).toContainText(/当前在各阶段|Currently in each stage/);
    } finally {
      for (const id of created) await deleteApplication(request, auth.token, id);
    }
  });
});
