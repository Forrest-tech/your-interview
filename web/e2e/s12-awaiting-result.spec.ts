import { expect, test } from '@playwright/test';
import type { APIRequestContext } from '@playwright/test';
import { addRound, API, apiLogin, createEntry, deleteEntry, localDateKey, openDetailDialog, seedAuth } from './helpers';

/** 活体证据截图目录(仓库内,随 evidence 文档引用)。 */
const EVIDENCE = process.env['S12_EVIDENCE_DIR'];

/**
 * S12(模块复审 2026-12):轮次状态与来源标签。
 *
 * 1. 过去日期且无结果 → 轮次卡显示「待填结果」条;点「未通过」后结果写回
 *    Playbook 轮次,Interviews 发 InterviewOutcomeRecorded,Tracker 投递状态变为 Rejected。
 * 2. 无日期轮次 → 显示「日期待定」并可就地设置日期;设置后日期待定标记消失。
 *
 * 断言只用 data-testid 与 API 结果,不依赖界面语言(管理账号语言不固定)。
 * 测试数据全部在结束时清理(投递记录与条目)。
 */
const COMPANY = 'E2eS12Co';
const ROLE = 'E2eS12Role';

interface RoundRow {
  id: string;
  order: number;
  stage: string;
  scheduledDate?: string | null;
  scheduledTime?: string | null;
  interviewers?: string | null;
  format?: string | null;
  location?: string | null;
  meetingLink?: string | null;
  outcome: string;
  feedback?: string | null;
  version?: number | null;
}

async function getRounds(request: APIRequestContext, token: string, entryId: string): Promise<RoundRow[]> {
  const r = await request.get(`${API}/api/interviews/${entryId}`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  if (!r.ok()) throw new Error(`[e2e] 取条目详情失败: HTTP ${r.status()}`);
  const j = (await r.json()) as { rounds?: RoundRow[] };
  return [...(j.rounds ?? [])].sort((a, b) => a.order - b.order);
}

async function putRoundDate(
  request: APIRequestContext,
  token: string,
  entryId: string,
  round: RoundRow,
  scheduledDate: string | null,
  outcome = round.outcome
): Promise<void> {
  const r = await request.put(`${API}/api/interviews/${entryId}/rounds/${round.id}`, {
    headers: { Authorization: `Bearer ${token}` },
    data: {
      stage: round.stage,
      scheduledDate,
      scheduledTime: round.scheduledTime ?? null,
      interviewers: round.interviewers ?? null,
      format: round.format ?? null,
      location: round.location ?? null,
      meetingLink: round.meetingLink ?? null,
      outcome,
      feedback: round.feedback ?? null,
      version: round.version ?? null,
    },
  });
  if (!r.ok()) throw new Error(`[e2e] 改轮次失败: HTTP ${r.status()} ${(await r.text()).slice(0, 200)}`);
}

async function createCompanyAndApplication(
  request: APIRequestContext,
  token: string
): Promise<string> {
  const c = await request.post(`${API}/api/jobs/companies`, {
    headers: { Authorization: `Bearer ${token}` },
    data: { name: COMPANY, companyType: 'Unknown' },
  });
  if (!c.ok()) throw new Error(`[e2e] 建公司失败: HTTP ${c.status()} ${(await c.text()).slice(0, 200)}`);
  const companyId = ((await c.json()) as { id: string }).id;
  const a = await request.post(`${API}/api/jobs/applications`, {
    headers: { Authorization: `Bearer ${token}` },
    data: { companyId, role: ROLE, status: 'Applied' },
  });
  if (!a.ok()) throw new Error(`[e2e] 建投递失败: HTTP ${a.status()} ${(await a.text()).slice(0, 200)}`);
  return ((await a.json()) as { id: string }).id;
}

async function applicationStatus(request: APIRequestContext, token: string, appId: string): Promise<string> {
  const r = await request.get(`${API}/api/jobs/applications/${appId}`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  if (!r.ok()) throw new Error(`[e2e] 取投递失败: HTTP ${r.status()}`);
  return ((await r.json()) as { status: string }).status;
}

test.describe('S12 · 待填结果与日期待定', () => {
  test('过去无结果轮次可直接记录未通过,并回写 Tracker;无日期轮次可就地设置日期', async ({ page, request }) => {
    const auth = await apiLogin(request);
    await seedAuth(page, auth);
    const appId = await createCompanyAndApplication(request, auth.token);
    const entryId = await createEntry(request, auth.token, { companyName: COMPANY, role: ROLE });

    try {
      const link = await request.post(`${API}/api/interviews/${entryId}/link-application`, {
        headers: { Authorization: `Bearer ${auth.token}` },
        data: { jobApplicationId: appId },
      });
      expect(link.ok(), 'link-application 应返回 2xx').toBeTruthy();

      // 建单自带首轮(见 t183):用它作第 1 轮,三天前(任何时区都已过去)、无结果 → 待填结果
      const threeDaysAgo = localDateKey(new Date(Date.now() - 3 * 24 * 3600 * 1000));
      let rounds = await getRounds(request, auth.token, entryId);
      expect(rounds).toHaveLength(1);
      await putRoundDate(request, auth.token, entryId, rounds[0]!, threeDaysAgo);

      // 第 2 轮:无日期 → 日期待定
      await addRound(request, auth.token, entryId, 'Final');
      rounds = await getRounds(request, auth.token, entryId);
      expect(rounds[1]!.scheduledDate ?? null).toBeNull();

      await page.goto(`/playbook/${entryId}`);

      // 默认选中当前轮(第 2 轮,未定日期):先切到第 1 轮看待填结果条
      const nodes = page.locator('[data-testid="round-track"] .rnode');
      await expect(nodes, '两轮节点应可见').toHaveCount(2, { timeout: 20_000 });
      await nodes.nth(0).click();

      const awaitingBar = page.locator('[data-testid="round-awaiting-bar"]');
      await expect(awaitingBar, '过去日期无结果应显示待填结果条').toBeVisible({ timeout: 20_000 });
      await expect(awaitingBar).toContainText(threeDaysAgo);
      if (EVIDENCE) await page.screenshot({ path: `${EVIDENCE}/S12-01-awaiting-result.png`, fullPage: false });

      // 点「未通过」→ 写回轮次结果,条消失
      await awaitingBar.locator('[data-testid="round-record-rejected"]').click();
      await expect(page.locator('[data-testid="round-awaiting-bar"]'), '记录结果后待填条应消失').toHaveCount(0, { timeout: 20_000 });

      rounds = await getRounds(request, auth.token, entryId);
      expect(rounds[0]!.outcome, 'Playbook 轮次结果应为 Rejected').toBe('Rejected');

      // 结果经事件回写 Tracker(异步):投递状态变为 Rejected
      await expect.poll(
        () => applicationStatus(request, auth.token, appId),
        { timeout: 30_000, message: 'Tracker 投递状态应变为 Rejected' }
      ).toBe('Rejected');

      // Tracker 界面:列表视图打开该投递的抽屉,截图留证
      await page.evaluate(() => localStorage.setItem('yi-tracker-view', 'list'));
      await page.goto('/tracker');
      const drawer = await openDetailDialog(page, ROLE);
      if (EVIDENCE) await drawer.screenshot({ path: `${EVIDENCE}/S12-04-tracker-outcome.png` });

      // 第 2 轮:选中后显示日期待定条,设置日期后条消失且节点不再显示日期待定
      await page.goto(`/playbook/${entryId}`);
      await expect(nodes, '返回详情页后两轮节点应可见').toHaveCount(2, { timeout: 20_000 });
      await nodes.nth(1).click();
      await expect(page.locator('[data-testid="round-tbd-bar"]')).toBeVisible({ timeout: 20_000 });
      if (EVIDENCE) await page.screenshot({ path: `${EVIDENCE}/S12-02-undated-round.png` });
      await page.locator('[data-testid="round-set-date"]').click();
      const future = localDateKey(new Date(Date.now() + 10 * 24 * 3600 * 1000));
      await page.locator('[data-testid="round-set-date-input"]').fill(future);
      await page.locator('[data-testid="round-set-date-save"]').click();

      await expect(page.locator('[data-testid="round-tbd-bar"]'), '设置日期后日期待定条应消失').toHaveCount(0, { timeout: 20_000 });
      await expect(nodes.nth(1).locator('.rwhen')).toHaveText(future, { timeout: 20_000 });
      await expect(nodes.nth(1).locator('.rwhen')).not.toHaveClass(/tbd/);
      if (EVIDENCE) await page.screenshot({ path: `${EVIDENCE}/S12-03-date-set.png` });

      rounds = await getRounds(request, auth.token, entryId);
      expect(rounds[1]!.scheduledDate?.slice(0, 10), '第 2 轮日期应已保存').toBe(future);
      expect(rounds[1]!.outcome, '设置日期不得改动结果').toBe('Pending');
    } finally {
      await deleteEntry(request, auth.token, entryId);
      await request.delete(`${API}/api/jobs/applications/${appId}`, {
        headers: { Authorization: `Bearer ${auth.token}` },
      }).catch(() => undefined);
    }
  });
});
