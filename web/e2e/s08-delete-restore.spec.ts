import { expect, test } from '@playwright/test';
import { API } from './helpers';

/**
 * S08 黄金路径:注册并验证 → 个人中心申请删除账号(密码确认)→ 登录看到"待删除"提示 →
 * 输入密码恢复 → 数据仍在(仪表盘可进、会话可用)。
 *
 * 验证邮件与删除通知由 Email:Provider=Log 写入出站表;本用例从开发态端点
 * GET /api/auth/dev/outbox 读取(仅 Development + Log + Gateway:AllowDevRoutes=true 可用)。
 * 账号为本用例新建的一次性邮箱(@test.local),不影响他人数据。
 */
test('delete own account, see pending notice on sign-in, restore and keep data', async ({ page, request }) => {
  const email = `e2e-s08-${Date.now()}@test.local`;
  const password = 'S08-e2e-Passw0rd!';

  // 1) 注册 → 点击验证邮件链接进入仪表盘
  await page.goto('/register');
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="displayName"]').fill('S08 E2E');
  await page.locator('input[name="password"]').fill(password);
  // 人机验证是 Turnstile 小部件(跨域 iframe,页面上没有 checkbox);令牌到位后提交按钮才启用。
  const submitRegister = page.getByRole('button', { name: /注册|Sign up|S'inscrire/ });
  await expect(submitRegister).toBeEnabled();
  await submitRegister.click();
  await expect(page.getByText(/请查收验证邮件|Check your inbox|Vérifiez votre boîte/)).toBeVisible();

  const outbox = await request.get(`${API}/api/auth/dev/outbox?to=${encodeURIComponent(email)}`);
  expect(outbox.ok(), 'dev outbox must be reachable (AllowDevRoutes=true, Provider=Log)').toBeTruthy();
  const rows = (await outbox.json()) as Array<{ template: string; modelJson: string }>;
  const verify = rows.find((r) => r.template === 'verify-email');
  expect(verify).toBeTruthy();
  const verifyUrl = new URL((JSON.parse(verify!.modelJson) as { VerifyUrl: string }).VerifyUrl);
  await page.goto(verifyUrl.pathname + verifyUrl.search);
  await expect(page).toHaveURL(/\/dashboard/);

  // 2) 个人中心:危险区申请删除(密码确认)→ 回到登录页并显示删除日期
  await page.goto('/profile');
  await page.getByTestId('delete-account-open').click();
  await page.getByTestId('delete-password').fill(password);
  await page.getByTestId('delete-confirm').check();
  await page.getByTestId('delete-account-submit').click();
  await expect(page).toHaveURL(/\/login/);
  await expect(page.getByText(/已排定删除|scheduled for deletion|programmé pour suppression/)).toBeVisible();

  // 3) 登录:密码正确但账号在宽限期 → 显示"待删除"与恢复按钮(不进入仪表盘)
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  // 同上:等待 Turnstile 令牌到位(提交按钮启用)再登录
  const submitLogin = page.getByRole('button', { name: /^(登录|Sign in|Connexion)$/ });
  await expect(submitLogin).toBeEnabled();
  await submitLogin.click();
  await expect(page.getByTestId('pending-deletion')).toBeVisible();
  await expect(page).not.toHaveURL(/\/dashboard/);

  // 4) 恢复账号 → 进入仪表盘,会话可用(数据仍在:同一账号的资料可读)
  await page.getByTestId('restore-account').click();
  await expect(page).toHaveURL(/\/dashboard/);
  const me = await page.request.get(`${API}/api/auth/me`, {
    headers: { Authorization: `Bearer ${await page.evaluate(() => localStorage.getItem('yi.accessToken') ?? '')}` }
  });
  expect(me.ok()).toBeTruthy();
  expect(((await me.json()) as { email: string }).email).toBe(email);
});
