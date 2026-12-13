import { expect, test, type APIRequestContext } from '@playwright/test';
import { API, apiLogin, deleteApplication, seedAuth, type Auth } from './helpers';

/**
 * module-review 2026-12 · S09 · 管理员只读查看用户内容(审计)。
 *
 * 管理员(种子账号)→ 用户列表点"查看用户内容" → 填理由 → 进入只读内容页,
 * 看到目标用户的求职跟踪条目 → 审计日志里出现本次 grant_issued 记录。
 *
 * 目标用户是本测试临时建的普通账号(后端拒绝管理员查看自己,见 AdminContentAccess.cs)。
 * 全部走真实后端,不 mock。
 */
const RUN = Date.now().toString(36);
const TARGET_EMAIL = `s09-target-${RUN}@example.test`;
const TARGET_PASSWORD = `S09-Target-${RUN}-pw!`;
const TARGET_NAME = `S09 Target ${RUN}`;
const CO = `S09Co-${RUN}`;
const ROLE = `S09Role-${RUN}`;
const REASON = `S09 e2e check ${RUN}: verifying read-only content view.`;

async function loginAs(request: APIRequestContext, email: string, password: string): Promise<Auth> {
  const r = await request.post(`${API}/api/auth/login`, {
    data: { email, password, turnstileToken: 'XXXX.DUMMY.TOKEN.XXXX' },
  });
  if (!r.ok()) throw new Error(`[e2e] 登录失败: HTTP ${r.status()} ${(await r.text()).slice(0, 200)}`);
  const j = (await r.json()) as { tokens: { accessToken: string; refreshToken: string }; profile: unknown };
  return { token: j.tokens.accessToken, refresh: j.tokens.refreshToken, user: j.profile };
}

test('S09 · 管理员查看用户内容:理由 → 只读查看 → 审计可见', async ({ page, request }) => {
  const admin = await apiLogin(request);

  // 1) 建目标用户(普通角色)与一条求职跟踪条目
  const created = await request.post(`${API}/api/admin/users`, {
    headers: { Authorization: `Bearer ${admin.token}` },
    data: { email: TARGET_EMAIL, displayName: TARGET_NAME, password: TARGET_PASSWORD, roles: ['User'] },
  });
  expect(created.ok(), `建目标用户失败 HTTP ${created.status()} ${(await created.text()).slice(0, 200)}`).toBeTruthy();
  const targetId = ((await created.json()) as { id: string }).id;
  const target = await loginAs(request, TARGET_EMAIL, TARGET_PASSWORD);
  const tHeaders = { Authorization: `Bearer ${target.token}` };

  let appId: string | null = null;
  try {
    const co = await request.post(`${API}/api/jobs/companies`, { headers: tHeaders, data: { name: CO } });
    expect(co.ok()).toBeTruthy();
    const companyId = ((await co.json()) as { id: string }).id;
    const app = await request.post(`${API}/api/jobs/applications`, {
      headers: tHeaders, data: { companyId, role: ROLE, status: 'Applied' },
    });
    expect(app.ok(), `建投递失败 HTTP ${app.status()}`).toBeTruthy();
    appId = ((await app.json()) as { id: string }).id;

    // 2) 管理员登录,用户列表里搜到目标用户,点"查看用户内容"
    await page.addInitScript(() => { try { localStorage.setItem('yi-tracker-view', 'list'); } catch { /* 忽略 */ } });
    await seedAuth(page, admin);
    await page.goto('/admin');

    await page.locator('mat-form-field.search input').fill(TARGET_EMAIL);
    await page.keyboard.press('Enter');

    const row = page.locator('tr.mat-mdc-row', { hasText: TARGET_EMAIL }).first();
    await expect(row).toBeVisible({ timeout: 30_000 });
    await row.locator('[data-testid="view-content"]').click();

    // 3) 理由弹窗:少于 10 字不可提交,够长后提交并拿到 grantId
    const reason = page.locator('[data-testid="content-reason"]');
    const submit = page.locator('[data-testid="content-reason-submit"]');
    await reason.fill('too short');
    await expect(submit).toBeDisabled();
    await reason.fill(REASON);
    await expect(submit).toBeEnabled();

    const [grantResp] = await Promise.all([
      page.waitForResponse((r) => r.url().includes('/content-access') && r.request().method() === 'POST'),
      submit.click(),
    ]);
    expect(grantResp.ok()).toBeTruthy();
    const grantId = ((await grantResp.json()) as { grantId: string }).grantId;
    expect(grantId).toBeTruthy();

    // 4) 只读内容页:横幅 + 目标用户的求职跟踪条目
    await expect(page).toHaveURL(new RegExp(`/admin/users/${targetId}/content`));
    await expect(page.locator('[data-testid="content-banner"]')).toBeVisible({ timeout: 30_000 });
    await expect(page.locator('[data-testid="content-tracker-list"]')).toContainText(CO, { timeout: 30_000 });

    // 5) 审计日志:按 action 过滤,能看到本次 grant_issued(带 grantId)
    await page.goto('/admin');
    await page.getByRole('tab', { name: /审计日志|Audit log|Journal/ }).click();
    const actionFilter = page.locator('input[placeholder="admin.user.updated"]');
    await actionFilter.fill('admin.content.grant_issued');
    await actionFilter.press('Enter');
    await expect(page.locator('.act-pill', { hasText: 'admin.content.grant_issued' }).first()).toBeVisible({ timeout: 30_000 });
    // 只数 grant_issued 那一行:查看内容页还会写一条 admin.content.viewed,同样带 grantId。
    // 列表过滤是否已生效取决于渲染时序,不能依赖它把其他行筛掉。
    await expect(
      page.locator('tr.mat-mdc-row', { hasText: grantId }).filter({ hasText: 'admin.content.grant_issued' })
    ).toHaveCount(1, { timeout: 30_000 });
  } finally {
    if (appId) await deleteApplication(request, target.token, appId);
    await request.delete(`${API}/api/admin/users/${targetId}`, {
      headers: { Authorization: `Bearer ${admin.token}` },
    }).catch(() => undefined);
  }
});
