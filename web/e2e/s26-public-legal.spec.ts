import { expect, test } from '@playwright/test';

/**
 * S26 黄金路径:法律页无需登录即可访问(不跳转登录页),
 * 登录页可以通过页脚进入隐私页。
 * 仅依赖前端公开路由,不需要登录态或测试数据。
 */
test('privacy page renders logged out without redirecting to login', async ({ page }) => {
  await page.goto('/privacy');

  await expect(page).toHaveURL(/\/privacy$/);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/隐私|Privacy|Confidentialité/);
  await expect(page.getByTestId('legal-draft-flag')).toHaveCount(0);
  await expect(page.locator('article.lg-body section.lg-sec')).not.toHaveCount(0);
});

test('terms and copyright are public too', async ({ page }) => {
  for (const path of ['/terms', '/copyright']) {
    await page.goto(path);
    await expect(page).toHaveURL(new RegExp(`${path}$`));
    await expect(page.locator('article.lg-body section.lg-sec').first()).toBeVisible();
  }
});

test('footer link on the login page opens the privacy page', async ({ page }) => {
  await page.goto('/login');

  await page.locator('app-legal-links a[href="/privacy"]').click();

  await expect(page).toHaveURL(/\/privacy$/);
  await expect(page.getByTestId('legal-draft-flag')).toHaveCount(0);
});

// 回归:'/' 曾落进公开布局的空路由,登录后回到根路径是一片空白。
test('root path sends a logged-out visitor to the login page, not a blank layout', async ({ page }) => {
  await page.goto('/');

  await expect(page).toHaveURL(/\/login/);
  await expect(page.getByRole('button', { name: /sign in|登录|connexion/i })).toBeVisible();
});
