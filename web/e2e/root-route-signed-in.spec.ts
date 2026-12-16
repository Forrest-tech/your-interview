import { expect, test } from '@playwright/test';
import { apiLogin, seedAuth } from './helpers';

// 回归:登录后访问根路径 '/' 必须进入应用(/dashboard),而不是只有页眉页脚的空白页。
test('root path opens the dashboard for a signed-in user', async ({ page, request }) => {
  const auth = await apiLogin(request);
  await seedAuth(page, auth);

  await page.goto('/');

  await expect(page).toHaveURL(/\/dashboard/);
  await expect(page.locator('app-shell, mat-sidenav-container, nav').first()).toBeVisible();
});
