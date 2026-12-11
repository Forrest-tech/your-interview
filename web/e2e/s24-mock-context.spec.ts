import { expect, test, type APIRequestContext, type Route } from '@playwright/test';
import { API, apiLogin, deleteApplication, openDetailDialog, seedAuth, type Auth } from './helpers';

/**
 * module-review 2026-12 · S24 · 模拟面试按模式取上下文(投递归属)。
 *
 * 投递抽屉 "用此投递开始模拟" → 模拟对话框已预填投递 → 创建 → 会话页出现"基于 公司 · 角色"标签。
 *
 * 只桩一处:/generate(出题要调外部大模型,E2E 环境不接真实密钥)。
 * 其余全部走真实后端:会话创建、上下文接口、投递面试上下文接口。
 */
const RUN = Date.now().toString(36);
const CO = `S24Co-${RUN}`;
const ROLE = `S24Role-${RUN}`;
const JD =
  'We are hiring a backend engineer to build Redis-backed caching services. ' +
  'Experience with cache invalidation, consistency and .NET is required.';

function headers(auth: Auth) {
  return { Authorization: `Bearer ${auth.token}` };
}

async function createApplication(request: APIRequestContext, auth: Auth): Promise<string> {
  const co = await request.post(`${API}/api/jobs/companies`, { headers: headers(auth), data: { name: CO } });
  if (!co.ok()) throw new Error(`[e2e] 建公司失败 HTTP ${co.status()}`);
  const companyId = ((await co.json()) as { id: string }).id;
  const r = await request.post(`${API}/api/jobs/applications`, {
    headers: headers(auth),
    data: { companyId, role: ROLE, status: 'Applied', jdText: JD },
  });
  if (!r.ok()) throw new Error(`[e2e] 建投递失败 HTTP ${r.status()} ${(await r.text()).slice(0, 200)}`);
  return ((await r.json()) as { id: string }).id;
}

test('S24 · 投递抽屉开始模拟 → 对话框预填 → 创建 → 会话显示"基于"标签', async ({ page, request }) => {
  const auth = await apiLogin(request);
  const appId = await createApplication(request, auth);

  try {
    // 出题(外部大模型)桩住;会话本身仍是真实创建。
    await page.route(/\/api\/assessment\/sessions\/[^/]+\/generate$/, (r: Route) =>
      r.fulfill({ json: { questionCount: 0 } }));

    // 1) 投递抽屉里点"用此投递开始模拟"
    await page.addInitScript(() => { try { localStorage.setItem('yi-tracker-view', 'list'); } catch { /* 忽略 */ } });
    await seedAuth(page, auth);
    await page.goto('/tracker');
    const drawer = await openDetailDialog(page, ROLE);
    await drawer.locator('.start-mock').click();

    // 2) 跳到模拟页,对话框已带上投递(公司风格模式),选择器显示该投递
    await expect(page).toHaveURL(/\/mock\?.*applicationId=/);
    const dialog = page.locator('.dialog');
    await expect(dialog).toBeVisible({ timeout: 30_000 });
    // 对话框里有两个 mat-select(模式、关联投递),按无障碍名定位"关联投递"那一个
    await expect(dialog.getByRole('combobox', { name: /Tracked application/ })).toContainText(CO, { timeout: 30_000 });

    // 3) 补标题与目标公司(两者仍需手填),然后创建
    await dialog.locator('input[matInput]').nth(0).fill(`S24 mock ${RUN}`);
    await dialog.locator('input[matInput]').nth(1).fill(CO);
    await page.getByRole('button', { name: /创建并开始|Create and start|Créer et commencer/ }).click();

    // 4) 会话页:"基于 公司 · 角色"标签
    await expect(page).toHaveURL(/\/mock\/[0-9a-f-]{36}$/, { timeout: 30_000 });
    const basedOn = page.locator('.based-on');
    await expect(basedOn).toBeVisible({ timeout: 30_000 });
    await expect(basedOn).toContainText(CO);
    await expect(basedOn).toContainText(ROLE);
  } finally {
    await deleteApplication(request, auth.token, appId);
  }
});
