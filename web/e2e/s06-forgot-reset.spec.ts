import { expect, test } from '@playwright/test';
import { API } from './helpers';

/**
 * S06 黄金路径:注册并验证 → 忘记密码(Turnstile)→ 从出站表取重置链接 → 设新密码
 * → 回登录页提示 → 用新密码登录进入仪表盘。
 *
 * 邮件由 Email:Provider=Log 写入出站表;本用例从开发态端点 GET /api/auth/dev/outbox 读取链接
 * (仅 Development + Log 且网关 Gateway:AllowDevRoutes=true 时可用,生产为 404)。
 * 账号为本用例新建的一次性邮箱(@test.local),不依赖也不污染他人数据。
 */
test('forgot password, reset through the mailed link, then sign in with the new password', async ({ page, request }) => {
  const email = `e2e-s06-${Date.now()}@test.local`;
  const oldPassword = 'S06-e2e-Passw0rd!';
  const newPassword = 'S06-e2e-N3wPassw0rd!';

  // 0) 先注册并完成邮箱验证(沿用 S05 的口径,使账号可登录)
  await page.goto('/register');
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="displayName"]').fill('S06 E2E');
  await page.locator('input[name="password"]').fill(oldPassword);
  const submitRegister = page.getByRole('button', { name: /注册|Sign up|S'inscrire/ });
  await expect(submitRegister).toBeEnabled();
  await submitRegister.click();
  await expect(page.getByText(/请查收验证邮件|Check your inbox|Vérifiez votre boîte/)).toBeVisible();

  const verifyUrl = await latestLink(request, email, 'verify-email', 'VerifyUrl');
  await page.goto(verifyUrl.pathname + verifyUrl.search);
  await expect(page).toHaveURL(/\/dashboard/);
  await page.evaluate(() => localStorage.clear());

  // 1) 忘记密码:输入邮箱 + Turnstile,回执文案统一
  await page.goto('/forgot-password');
  await page.locator('input[name="email"]').fill(email);
  const submitForgot = page.getByRole('button', { name: /发送重置链接|Send reset link|Envoyer le lien/ });
  await expect(submitForgot).toBeEnabled();
  await submitForgot.click();
  await expect(page.getByText(/如果该邮箱已注册|If an account exists|Si un compte existe/)).toBeVisible();

  // 2) 出站表里有一封 reset-password,链接指向 /reset-password?token=
  const resetUrl = await latestLink(request, email, 'reset-password', 'ResetUrl');
  expect(resetUrl.pathname).toBe('/reset-password');
  expect(resetUrl.searchParams.get('token')).toBeTruthy();

  // 3) 点击链接设新密码;确认框不一致时提交按钮保持禁用
  await page.goto(resetUrl.pathname + resetUrl.search);
  await page.locator('input[name="password"]').fill(newPassword);
  await page.locator('input[name="confirm"]').fill(newPassword + 'x');
  await expect(page.getByRole('button', { name: /重置密码|Reset password|Réinitialiser/ })).toBeDisabled();
  await page.locator('input[name="confirm"]').fill(newPassword);
  const submitReset = page.getByRole('button', { name: /重置密码|Reset password|Réinitialiser/ });
  await expect(submitReset).toBeEnabled();
  await submitReset.click();

  // 4) 回到登录页并提示已重置
  await expect(page).toHaveURL(/\/login/);
  await expect(page.getByText(/密码已重置|Password updated|Mot de passe mis à jour/)).toBeVisible();

  // 5) 新密码可登录;旧密码不行
  const submitLogin = page.getByRole('button', { name: /^(登录|Sign in|Connexion)$/ });
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(oldPassword);
  await expect(submitLogin).toBeEnabled();
  await submitLogin.click();
  await expect(page.locator('[role="alert"]').first()).toBeVisible();
  await expect(page).toHaveURL(/\/login/);

  await page.locator('input[name="password"]').fill(newPassword);
  await expect(submitLogin).toBeEnabled();
  await submitLogin.click();
  await expect(page).toHaveURL(/\/dashboard/);
});

/** 取该邮箱最新一封指定模板的邮件中某个链接字段,解析为 URL。 */
async function latestLink(
  request: import('@playwright/test').APIRequestContext,
  email: string,
  template: string,
  field: string
): Promise<URL> {
  const outbox = await request.get(`${API}/api/auth/dev/outbox?to=${encodeURIComponent(email)}`);
  expect(outbox.ok(), 'dev outbox must be reachable (AllowDevRoutes=true, Provider=Log)').toBeTruthy();
  const rows = (await outbox.json()) as Array<{ template: string; modelJson: string }>;
  const mine = rows.filter((r) => r.template === template);
  expect(mine.length).toBeGreaterThan(0);
  const link = (JSON.parse(mine[mine.length - 1].modelJson) as Record<string, string>)[field];
  return new URL(link);
}
