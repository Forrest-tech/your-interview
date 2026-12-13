import { expect, test } from '@playwright/test';
import type { APIRequestContext } from '@playwright/test';
import {
  addRound,
  API,
  apiLogin,
  createEntry,
  deleteEntry,
  seedAuth,
} from './helpers';

/**
 * S20 · 轮次卡「已为 Tech Stack 建议 N 道题」提示(round-card.component.ts announceNewSuggestions)。
 *
 * 实现口径(以源码为准):
 *  - 轮次卡 ngOnInit 调 knowledgeApi.getSuggestions('pending'),按 source.roundId === 本轮 id 过滤出未读 id;
 *  - 有新 id 时 MatSnackBar 弹出文案:1 条用 pb.v2.sugg.toastOne,多条用 pb.v2.sugg.toastMany({n}),
 *    动作按钮为 pb.v2.sugg.toastLink(「去查看」/View/Voir),点击后 router.navigateByUrl('/tech-stack');
 *  - 已弹过的 id 记在 localStorage(yi.s20.suggestToastSeen),同一浏览器上下文不重复弹。
 *
 * 选择器来源(非猜测):
 *  - 轮次卡根:round-card.component.ts 模板 <section data-testid="round-card">;
 *  - 提示容器:Material MatSnackBar 渲染的 <mat-snack-bar-container>(与 s27-resume-scan.spec.ts 同口径);
 *  - 动作按钮:snack 内 role=button,名字取 i18n 键 pb.v2.sugg.toastLink 的三语文案(i18n.service.ts)。
 *
 * 数据边界:建议列表由 page.route 固定(建议由复盘事件异步产生,无直接种子接口,同 s20-suggestions 的做法);
 * 条目与轮次走真实 API 建立,round id 取自真实响应,保证卡片的 roundId 过滤命中。
 * 登录走真实 apiLogin;测试结束删除自建条目。
 */

const json = (body: unknown) => ({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });

const toastText = {
  one: /建议 1 道题|1 question suggested|1 question suggérée/,
  many: (n: number) => new RegExp(`建议 ${n} 道题|${n} questions suggested|${n} questions suggérées`),
};

async function firstRoundId(request: APIRequestContext, token: string, entryId: string): Promise<string> {
  const r = await request.get(`${API}/api/interviews/${entryId}`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  if (!r.ok()) {
    throw new Error(`[e2e] 取条目详情失败: HTTP ${r.status()} ${(await r.text()).slice(0, 200)}`);
  }
  const j = (await r.json()) as { rounds?: { id: string }[] };
  const id = j.rounds?.[0]?.id;
  if (!id) throw new Error('[e2e] 条目无轮次');
  return id;
}

const suggestionFor = (id: string, entryId: string, roundId: string, question: string) => ({
  id,
  questionText: question,
  suggestedAnswer: '参考答案要点',
  categoryName: 'Uncategorized',
  sourceTag: 'E2E S20 · Round 1 · Technical · 2026-12-01',
  source: {
    company: 'E2ES20Toast',
    roundNo: 1,
    roundStage: 'Technical',
    date: '2026-12-01',
    entryId,
    roundId,
    applicationId: null,
  },
  scores: { relevance: 30, depth: 50, expression: 70 },
  status: 'pending',
  matchedItemId: null,
  createdAt: '2026-12-01T10:00:00Z',
  decidedAt: null,
});

async function stubSuggestions(page: import('@playwright/test').Page, items: unknown[]): Promise<void> {
  await page.route(/\/api\/knowledge\/suggestions(\?.*)?$/, (route) => {
    if (route.request().method() !== 'GET') return route.fallback();
    return route.fulfill(json({ count: items.length, items }));
  });
}

test.describe('S20 · 轮次卡建议提示', () => {
  test('本轮 1 条新建议:弹单数文案,点「去查看」跳到 Tech Stack', async ({ page, request }) => {
    const auth = await apiLogin(request);
    const entryId = await createEntry(request, auth.token, { companyName: 'E2ES20Toast', role: 'E2E S20 Toast One' });
    try {
      await addRound(request, auth.token, entryId, 'Technical');
      const roundId = await firstRoundId(request, auth.token, entryId);
      await stubSuggestions(page, [suggestionFor('s20-one', entryId, roundId, '请解释 TCP 三次握手')]);

      await seedAuth(page, auth);
      await page.goto(`/playbook/${entryId}`);
      await expect(page.locator('[data-testid="round-card"]').first()).toBeVisible({ timeout: 20_000 });

      const snack = page.locator('mat-snack-bar-container');
      await expect(snack).toContainText(toastText.one, { timeout: 20_000 });
      await snack.getByRole('button', { name: /去查看|View|Voir/ }).click();

      await expect(page).toHaveURL(/\/tech-stack(\?|#|$)/, { timeout: 20_000 });
    } finally {
      await deleteEntry(request, auth.token, entryId);
    }
  });

  test('本轮多条新建议:弹复数文案并带正确数量', async ({ page, request }) => {
    const auth = await apiLogin(request);
    const entryId = await createEntry(request, auth.token, { companyName: 'E2ES20Toast', role: 'E2E S20 Toast Many' });
    try {
      await addRound(request, auth.token, entryId, 'Technical');
      const roundId = await firstRoundId(request, auth.token, entryId);
      await stubSuggestions(page, [
        suggestionFor('s20-many-1', entryId, roundId, '请解释 TCP 三次握手'),
        suggestionFor('s20-many-2', entryId, roundId, '请解释 GC 代际'),
      ]);

      await seedAuth(page, auth);
      await page.goto(`/playbook/${entryId}`);
      await expect(page.locator('[data-testid="round-card"]').first()).toBeVisible({ timeout: 20_000 });

      const snack = page.locator('mat-snack-bar-container');
      await expect(snack).toContainText(toastText.many(2), { timeout: 20_000 });
    } finally {
      await deleteEntry(request, auth.token, entryId);
    }
  });
});
