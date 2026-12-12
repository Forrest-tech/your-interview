import { expect, test } from '@playwright/test';
import { API, apiLogin, deleteEntry, seedAuth, type Auth } from './helpers';

/**
 * S02(module-review 2026-12)UI 级 E2E:普通用户(User 角色)在界面上保存并删除自有条目。
 *
 * 与 s02-normal-user-crud.spec.ts 互补:那边只断言网关授权结论(非 403),这边驱动真实界面:
 *  1. 管理员经 API 新建仅 User 角色账号,以该账号的会话种进页面(跳过登录表单,同 helpers 约定);
 *  2. Playbook 页点新增 → 填公司/岗位 → 点"创建并进入" → 进入详情页,界面可见该条目;
 *  3. 回到列表 → 选择模式 → 勾选该条目 → 批量删除并确认 → 界面提示已删除,列表中不再可见。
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

test('S02 UI · 普通用户在 Playbook 界面保存并删除自有条目', async ({ page, request }) => {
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

    // 2. 界面删除:列表 → 选择 → 勾选自有条目 → 批量删除 → 确认
    await page.goto('/playbook');
    const card = page.locator('mat-card.entry', { hasText: company });
    await expect(card).toBeVisible();
    await page.getByRole('button', { name: /^(选择|Select|Sélectionner)$/ }).click();
    await card.click();
    await expect(page.locator('.sel-count').first()).toContainText('1');
    await page.locator('.head-actions button[color="warn"]').click();

    const confirm = page.locator('mat-dialog-container');
    await confirm.getByRole('button', { name: /^(删除|Delete|Supprimer)$/ }).click();

    await expect(page.getByText(/已删除|^Deleted$|Supprimé/).first()).toBeVisible();
    await expect(page.locator('mat-card.entry', { hasText: company })).toHaveCount(0);
    entryId = null; // 已由界面删除,无需兜底清理
  } finally {
    if (entryId) await deleteEntry(request, auth.token, entryId);
  }
});
