import { expect, test } from '@playwright/test';
import { API, apiLogin, seedAuth } from './helpers';

/**
 * S15(module-review 2026-12)E2E:Profile「邮件提醒」开关可切换并持久化。
 *
 * 1. 进入 /profile,读取开关当前状态;点击切换,等待 PUT /api/auth/me 返回 2xx。
 * 2. 刷新页面,开关状态应与刚才写入的一致;API GET /api/auth/me 的
 *    reminderEmailEnabled 也应一致。
 * 3. 收尾:把开关恢复为切换前的值(默认开启),不污染账号。
 *
 * 投递本身(每分钟派发器、按轮次时区计算、邮件口径)由后端测试覆盖,不在 E2E 范围。
 */
test('S15 · Profile 邮件提醒开关切换后刷新仍保持', async ({ page, request }) => {
  const auth = await apiLogin(request);
  await seedAuth(page, auth);
  const headers = { Authorization: `Bearer ${auth.token}` };

  const before = await request.get(`${API}/api/auth/me`, { headers });
  expect(before.ok()).toBeTruthy();
  const initial = ((await before.json()) as { reminderEmailEnabled?: boolean }).reminderEmailEnabled ?? true;

  await page.goto('/profile');
  const toggle = page.getByTestId('reminder-email-toggle').getByRole('switch');
  await expect(toggle).toBeVisible();
  await expect(toggle).toHaveAttribute('aria-checked', String(initial));

  try {
    const flipped = !initial;
    const put = page.waitForResponse(
      (r) => r.url().includes('/api/auth/me') && r.request().method() === 'PUT',
    );
    await toggle.click();
    expect((await put).status()).toBeLessThan(300);

    await page.reload();
    await expect(page.getByTestId('reminder-email-toggle').getByRole('switch')).toHaveAttribute(
      'aria-checked',
      String(flipped),
    );

    const after = await request.get(`${API}/api/auth/me`, { headers });
    expect(((await after.json()) as { reminderEmailEnabled?: boolean }).reminderEmailEnabled).toBe(flipped);
  } finally {
    // 收尾:恢复到切换前的值
    const current = await request.get(`${API}/api/auth/me`, { headers });
    const now = ((await current.json()) as { reminderEmailEnabled?: boolean }).reminderEmailEnabled ?? true;
    if (now !== initial) {
      await page.reload();
      const restore = page.waitForResponse(
        (r) => r.url().includes('/api/auth/me') && r.request().method() === 'PUT',
      );
      await page.getByTestId('reminder-email-toggle').getByRole('switch').click();
      await restore;
    }
  }
});
