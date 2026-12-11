import { expect, test } from '@playwright/test';
import { apiLogin, seedAuth } from './helpers';

/**
 * S20(module-review 2026-12)E2E:Tech Stack「建议」抽屉 —— 接受一条、忽略一条,角标与列表同步。
 *
 * 数据边界(如实说明):建议由「逐题复盘完成」的消息事件产生,仓库里没有可直接写入建议的种子接口,
 * 所以建议列表与接受/忽略的响应由 page.route 固定(同 s21 的做法);登录仍走真实 apiLogin。
 * 因此本用例验证的是前端抽屉的交互与状态同步,不验证"接受后卡片真的入库"——后者需要在
 * 真实栈上跑完整事件链路(分析 → 复盘 → 消息 → Knowledge 消费者),见交付报告的未覆盖项。
 */

const suggestion = (id: string, question: string) => ({
  id,
  questionText: question,
  suggestedAnswer: '参考答案要点',
  categoryName: 'Uncategorized',
  sourceTag: 'Acme · Round 2 · Technical · 2026-12-01',
  source: {
    company: 'Acme',
    roundNo: 2,
    roundStage: 'Technical',
    date: '2026-12-01',
    entryId: '00000000-0000-0000-0000-00000000000a',
    roundId: '00000000-0000-0000-0000-00000000000b',
    applicationId: null,
  },
  scores: { relevance: 30, depth: 50, expression: 70 },
  status: 'pending',
  matchedItemId: null,
  createdAt: '2026-12-01T10:00:00Z',
  decidedAt: null,
});

test.describe('S20 · Tech Stack 建议抽屉', () => {
  test('接受一条、忽略一条;角标与列表同步', async ({ page, request }) => {
    const auth = await apiLogin(request);
    await seedAuth(page, auth);

    let pending = [suggestion('s-1', '请解释 TCP 三次握手'), suggestion('s-2', '请解释 GC 代际')];
    const json = (body: unknown) => ({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });

    // 列表(GET)
    await page.route(/\/api\/knowledge\/suggestions(\?.*)?$/, (route) => {
      if (route.request().method() !== 'GET') return route.fallback();
      return route.fulfill(json({ count: pending.length, items: pending }));
    });
    // 接受 / 忽略
    await page.route(/\/api\/knowledge\/suggestions\/[^/]+\/accept$/, (route) => {
      const id = route.request().url().split('/').at(-2) ?? '';
      pending = pending.filter((s) => s.id !== id);
      return route.fulfill(json({ itemId: '00000000-0000-0000-0000-0000000000cc', merged: false }));
    });
    await page.route(/\/api\/knowledge\/suggestions\/[^/]+\/dismiss$/, (route) => {
      const id = route.request().url().split('/').at(-2) ?? '';
      pending = pending.filter((s) => s.id !== id);
      return route.fulfill({ status: 204, body: '' });
    });
    await page.route(/\/api\/knowledge\/categories$/, (route) => route.fulfill(json([])));
    await page.route(/\/api\/ai\/settings$/, (route) => route.fulfill(json({ configured: true })));

    await page.goto('/tech-stack');

    const badge = page.getByTestId('suggestions-badge');
    await expect(badge).toHaveText('2');

    await page.getByTestId('suggestions-button').click();
    const items = page.getByTestId('suggestion-item');
    await expect(items).toHaveCount(2);

    // 接受第一条
    await items.first().getByTestId('suggestion-accept').click();
    await expect(items).toHaveCount(1);

    // 忽略剩下的一条 → 空态
    await items.first().getByTestId('suggestion-dismiss').click();
    await expect(items).toHaveCount(0);
    await expect(page.getByTestId('suggestions-empty')).toBeVisible();

    // 关闭抽屉后角标刷新为空
    await page.keyboard.press('Escape');
    await expect(badge).toHaveCount(0);
  });

  test('未配置 AI 密钥时显示提示', async ({ page, request }) => {
    const auth = await apiLogin(request);
    await seedAuth(page, auth);

    const json = (body: unknown) => ({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
    await page.route(/\/api\/knowledge\/suggestions(\?.*)?$/, (route) => route.fulfill(json({ count: 0, items: [] })));
    await page.route(/\/api\/knowledge\/categories$/, (route) => route.fulfill(json([])));
    await page.route(/\/api\/ai\/settings$/, (route) => route.fulfill(json({ configured: false })));

    await page.goto('/tech-stack');
    await page.getByTestId('suggestions-button').click();

    await expect(page.getByTestId('suggestions-nokey')).toBeVisible();
    await expect(page.getByTestId('suggestions-empty')).toBeVisible();
  });
});
