import { expect, test } from '@playwright/test';
import { API } from './helpers';

/**
 * S05 黄金路径:注册 → 未验证登录被拦 → 点击验证邮件链接 → 进入仪表盘 → 之后可正常登录。
 *
 * 验证邮件由 Email:Provider=Log 写入出站表(不真发);本用例从开发态端点
 * GET /api/auth/dev/outbox 读取链接。该端点仅在 Development + Log 且网关
 * Gateway:AllowDevRoutes=true 时可用(CI/E2E 设置,生产为 404)。
 * 账号为本用例新建的一次性邮箱(@test.local),不依赖也不污染他人数据。
 */
test('register, verify through the mailed link, then sign in', async ({ page, request }) => {
  const email = `e2e-s05-${Date.now()}@test.local`;
  const password = 'S05-e2e-Passw0rd!';

  // 1) 注册:回执页,不进入仪表盘
  await page.goto('/register');
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="displayName"]').fill('S05 E2E');
  await page.locator('input[name="password"]').fill(password);
  // 人机验证是 Turnstile 小部件(跨域 iframe,页面上没有 checkbox);令牌到位后提交按钮才启用。
  const submitRegister = page.getByRole('button', { name: /注册|Sign up|S'inscrire/ });
  await expect(submitRegister).toBeEnabled();
  await submitRegister.click();

  await expect(page.getByText(/请查收验证邮件|Check your inbox|Vérifiez votre boîte/)).toBeVisible();
  await expect(page).not.toHaveURL(/\/dashboard/);

  // 2) 出站表里有一封 verify-email,链接指向 /verify-email?token=
  const outbox = await request.get(`${API}/api/auth/dev/outbox?to=${encodeURIComponent(email)}`);
  expect(outbox.ok(), 'dev outbox must be reachable (AllowDevRoutes=true, Provider=Log)').toBeTruthy();
  const rows = (await outbox.json()) as Array<{ template: string; modelJson: string }>;
  expect(rows.length).toBeGreaterThan(0);
  expect(rows[0].template).toBe('verify-email');
  const verifyUrl = new URL((JSON.parse(rows[0].modelJson) as { VerifyUrl: string }).VerifyUrl);
  expect(verifyUrl.pathname).toBe('/verify-email');
  expect(verifyUrl.searchParams.get('token')).toBeTruthy();

  // 3) 验证前登录被拦,并提示先验证
  await page.goto('/login');
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  const submitLogin = page.getByRole('button', { name: /^(登录|Sign in|Connexion)$/ });
  await expect(submitLogin).toBeEnabled();
  await submitLogin.click();
  await expect(page.getByText(/邮箱尚未验证|not verified yet|pas encore vérifié/)).toBeVisible();

  // 4) 点击验证链接 → 建立会话 → 仪表盘
  await page.goto(verifyUrl.pathname + verifyUrl.search);
  await expect(page).toHaveURL(/\/dashboard/);

  // 5) 已验证后,同一账号可以正常登录
  await page.evaluate(() => localStorage.clear());
  await page.goto('/login');
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  await expect(submitLogin).toBeEnabled();
  await submitLogin.click();
  await expect(page).toHaveURL(/\/dashboard/);
});
