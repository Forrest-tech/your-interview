import { expect, test } from '@playwright/test';
import type { APIRequestContext } from '@playwright/test';
import { addRound, API, apiLogin, createEntry, deleteEntry, localDateKey, seedAuth } from './helpers';

/** 活体证据截图目录(仓库内,随 evidence 文档引用)。 */
const EVIDENCE = process.env['S14_EVIDENCE_DIR'];

/**
 * S14(模块复审 2026-12):日历按月,含过去轮次与无日期轮次。
 *
 * 1. 上个月的一轮(已记结果「未通过」)→ 翻到上个月,格内显示该轮与结果标签。
 * 2. 无日期轮次 → 出现在「无日期的轮次」侧栏,不再被静默丢弃。
 * 3. 「今天」可回到当前月。
 *
 * 断言只用 data-testid 与 API 结果,不依赖界面语言。测试数据在结束时清理。
 */
const COMPANY = 'E2eS14Co';
const ROLE = 'E2eS14Role';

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

async function putRound(
  request: APIRequestContext,
  token: string,
  entryId: string,
  round: RoundRow,
  scheduledDate: string | null,
  outcome: string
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

test.describe('S14 · 日历按月(含过去与无日期轮次)', () => {
  test('翻到上个月可见过去轮次与结果;无日期轮次列入侧栏', async ({ page, request }) => {
    const auth = await apiLogin(request);
    await seedAuth(page, auth);
    const entryId = await createEntry(request, auth.token, { companyName: COMPANY, role: ROLE });

    try {
      // 建单自带第 1 轮:放到上个月 15 日并记为未通过(一定在上个月网格内)
      const now = new Date();
      const lastMonth15 = new Date(now.getFullYear(), now.getMonth() - 1, 15);
      const pastKey = localDateKey(lastMonth15);
      let rounds = await getRounds(request, auth.token, entryId);
      expect(rounds).toHaveLength(1);
      await putRound(request, auth.token, entryId, rounds[0]!, pastKey, 'Rejected');

      // 第 2 轮:无日期 → 应出现在无日期侧栏
      await addRound(request, auth.token, entryId, 'Final');
      rounds = await getRounds(request, auth.token, entryId);
      expect(rounds[1]!.scheduledDate ?? null).toBeNull();

      await page.goto('/playbook/calendar');

      // 侧栏:无日期轮次可见(不再被隐藏)
      const undatedItem = page.locator('[data-testid="cal-undated-item"]', { hasText: COMPANY });
      await expect(undatedItem, '无日期轮次应列入侧栏').toBeVisible({ timeout: 20_000 });

      // 翻到上个月:格内显示过去轮次与结果标签
      await page.locator('[data-testid="cal-prev"]').click();
      const chip = page.locator('[data-testid="cal-chip"]', { hasText: COMPANY });
      await expect(chip, '上个月应显示过去轮次').toHaveCount(1, { timeout: 20_000 });
      await expect(chip.locator('[data-testid="cal-chip-outcome"]'), '过去轮次应带结果标签').toBeVisible();
      if (EVIDENCE) await page.screenshot({ path: `${EVIDENCE}/S14-01-past-month.png`, fullPage: false });

      // 侧栏在翻月后仍可见
      await expect(undatedItem).toBeVisible();

      // 今天:回到当前月,上个月的轮次不再出现在格内
      await page.locator('[data-testid="cal-today"]').click();
      await expect(page.locator('[data-testid="cal-grid"]')).toBeVisible({ timeout: 20_000 });
      await expect(page.locator('[data-testid="cal-chip"]', { hasText: COMPANY })).toHaveCount(0);
    } finally {
      await deleteEntry(request, auth.token, entryId);
    }
  });
});
