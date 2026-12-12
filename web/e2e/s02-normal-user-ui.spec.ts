import { expect, test } from '@playwright/test';
import { API, apiLogin, deleteEntry, seedAuth, type Auth } from './helpers';

/**
 * S02(module-review 2026-12)UI 级 E2E:普通用户(User 角色)在界面上保存并删除自有条目。
 *
 * 与 s02-normal-user-crud.spec.ts 互补:那边只断言网关授权结论(非 403),这边驱动真实界面:
 *  1. 管理员经 API 新建仅 User 角色账号,以该账号的会话种进页面(跳过登录表单,同 helpers 约定);
 *  2. Playbook 页点新增 → 填公司/岗位 → 点"创建并进入" → 进入详情页,界面可见该条目;
 *  3. 回到列表:User 角色没有 interviews.delete(默认授权,见 SharedContracts Roles.DefaultPermissions),
 *     因此列表不出现"选择/批量删除"入口——这是授权边界,界面必须不可见(负向断言);
 *     条目由 API 兜底清理。
 *
 * 数据带时间戳,测试结束(含失败)时按 id 兜底清理,不污染他人数据。
 */

async function createUserAndLogin(
  request: Parameters<typeof apiLogin>[0],
  stamp: string,
): Promise<{ auth: Auth; email: string }> {
  const admin = await apiLogin(request);
  const email = `e2e-s02-ui-${stamp}@your-interview.local`;
  const password = `E2e-S02Ui-${stamp}-Pw1!`;

  const created = await request.post(`${API}/api/admin/users`, {
    headers: { Authorization: `Bearer ${admin.token}` },
    data: { email, displayName: `E2E S02 UI ${stamp}`, password, roles: ['User'] },
  });
  expect(created.status(), `管理员建 User 账号应 201: ${(await created.text()).slice(0, 200)}`).toBe(201);

  const login = await request.post(`${API}/api/auth/login`, {
    data: { email, password, turnstileToken: 'XXXX.DUMMY.TOKEN.XXXX' },
  });
  expect(login.status(), 'User 账号应能登录').toBe(200);
  const j = (await login.json()) as {
    tokens: { accessToken: string; refreshToken: string };
    profile: unknown;
  };
  return {
    email,
    auth: { token: j.tokens.accessToken, refresh: j.tokens.refreshToken, user: j.profile },
  };
}

test('S02 UI · 普通用户在 Playbook 界面保存条目,且无批量删除入口', async ({ page, request }) => {
  const stamp = Date.now().toString(36);
  const company = `E2eS02UiCo-${stamp}`;
  const role = `E2eS02UiRole-${stamp}`;
  const { auth } = await createUserAndLogin(request, stamp);
  await seedAuth(page, auth);

  let entryId: string | null = null;
  try {
    // 1. 界面保存:新增 → 填写 → 创建并进入
    await page.goto('/playbook');
    await page.locator('.head-actions button[mat-mini-fab]').first().click();
    await page.locator('input[placeholder="Geotab"]').fill(company);
    await page.locator('input[placeholder="Senior .NET Developer"]').fill(role);
    await page
      .locator('.dialog-actions button', { hasText: /创建并进入|Create & open|Créer et ouvrir/ })
      .click();

    await expect(page).toHaveURL(/\/playbook\/[0-9a-f-]{36}/);
    entryId = new URL(page.url()).pathname.split('/').pop() ?? null;
    await expect(page.getByText(company).first()).toBeVisible();
    await expect(page.getByText(/条目已创建|Record created|Dossier créé/)).toBeVisible();

    // 2. 授权边界:User 角色无 interviews.delete,列表不得出现选择/批量删除入口
    await page.goto('/playbook');
    const card = page.locator('mat-card.entry', { hasText: company });
    await expect(card).toBeVisible();
    await expect(page.getByRole('button', { name: /(选择|Select|Sélectionner)$/ })).toHaveCount(0);
    await expect(page.locator('.head-actions button[color="warn"]')).toHaveCount(0);
  } finally {
    if (entryId) await deleteEntry(request, auth.token, entryId);
  }
});
