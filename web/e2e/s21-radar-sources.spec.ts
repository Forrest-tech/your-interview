import { expect, test } from '@playwright/test';
import { apiLogin, seedAuth } from './helpers';

/**
 * S21(module-review 2026-12)E2E:雷达按来源叠加 + "no data" 标注。
 *
 * 数据通过 page.route 固定为仪表盘/趋势响应(与后端 S21 形状一致),
 * 不依赖真实库里的快照,也不写入任何数据;登录仍走 apiLogin(测试账号)。
 * 断言:四个来源芯片;切换 mock 芯片的勾选态;无数据维度出现 "no data" 清单;
 * 趋势来源下拉存在。
 */

const dims = ['pronunciation', 'fluency', 'sentenceIntegrity', 'structure', 'technicalDepth', 'relevance'];

function point(dimension: string, current: number | null, hasData: boolean) {
  return { dimension, current, best: current, previous: null, changeFromPrevious: 0, hasData };
}

const dashboard = {
  radar: {
    sources: [
      {
        source: 'interview',
        points: dims.map((d) => point(d, d === 'structure' ? 48 : 70, true)),
      },
      {
        source: 'mock',
        points: dims.map((d) => (d === 'pronunciation' || d === 'fluency'
          ? point(d, null, false)
          : point(d, 62, true))),
      },
      { source: 'practice', points: dims.map((d) => point(d, null, false)) },
      { source: 'knowledge', points: dims.map((d) => point(d, null, false)) },
    ],
  },
  trendSource: 'interview',
  trends: [],
  pipeline: [],
  mastery: [],
  activity: { practiceDays: 0, totalSnapshots: 0, lastActivityDate: null, sessionsThisWeek: 0 },
  insight: { code: 'NoData', params: {}, severity: 'info' },
};

test.describe('S21 · 雷达按来源叠加', () => {
  test('来源芯片可切换,无数据维度标注 no data,趋势可选来源', async ({ page, request }) => {
    const auth = await apiLogin(request);
    await seedAuth(page, auth);

    await page.route('**/api/analytics/dashboard**', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(dashboard) }));
    await page.route('**/api/analytics/ability/trend**', (route) =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ days: 30, source: 'interview', series: [] }),
      }));

    await page.goto('/analytics');

    const chips = page.locator('.source-chip');
    await expect(chips).toHaveCount(4);

    // 默认勾选有数据的来源:interview 与 mock
    await expect(page.locator('.source-chip', { hasText: /真实面试|Interview/ })).toHaveAttribute('aria-pressed', 'true');
    await expect(page.locator('.source-chip', { hasText: /模拟面试|Mock/ })).toHaveAttribute('aria-pressed', 'true');

    // 无数据的练习/知识库芯片禁用
    await expect(page.locator('.source-chip', { hasText: /练习|Practice/ })).toBeDisabled();

    // 无数据维度清单出现 no data(mock 缺发音/流利度)
    await expect(page.locator('.nodata-list')).toContainText('no data');

    // 取消 mock 勾选 → 芯片状态变化,缺口清单消失
    await page.locator('.source-chip', { hasText: /模拟面试|Mock/ }).click();
    await expect(page.locator('.source-chip', { hasText: /模拟面试|Mock/ })).toHaveAttribute('aria-pressed', 'false');
    await expect(page.locator('.nodata-list')).toHaveCount(0);

    // 趋势来源下拉存在
    await expect(page.locator('.trend-source select')).toBeVisible();
  });
});
