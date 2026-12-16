import { expect, test } from '@playwright/test';
import { apiLogin, createEntry, deleteEntry, seedAuth } from './helpers';

// 回归:Playbook 条目多于一屏时,必须能滚动到最后一张卡片(页面曾 overflow:hidden,首屏以下被裁掉)。
test('playbook page scrolls to the last card when there are many interviews', async ({ page, request }) => {
  const auth = await apiLogin(request);
  const ids: string[] = [];
  try {
    for (let i = 0; i < 14; i++) {
      ids.push(await createEntry(request, auth.token, { companyName: `ScrollCo ${i}`, role: 'Scroll Test' }));
    }
    await seedAuth(page, auth);
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.goto('/playbook');
    await expect(page.locator('#active-section .entry').first()).toBeVisible();

    // 用真实滚轮(而不是 scrollIntoView:脚本可以滚动 overflow:hidden 的容器,会掩盖这个 bug)。
    await page.locator('#active-section .entry').first().hover();
    for (let i = 0; i < 12; i++) await page.mouse.wheel(0, 600);
    await expect(page.locator('#active-section .entry').last()).toBeInViewport();
  } finally {
    for (const id of ids) await deleteEntry(request, auth.token, id);
  }
});
