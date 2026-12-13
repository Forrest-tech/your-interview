import { expect, test, type Page, type Route } from '@playwright/test';
import { seedAuth, type Auth } from './helpers';

/**
 * module-review 2026-12 · S24 · 模拟面试按模式取上下文 —— 前端路由桩套件。
 *
 * 全部后端调用经 page.route 桩住:不依赖活体网关、不抓真实招聘站、不调外部大模型。
 *   1) 带 applicationId 进入对话框 → 出题参考资料可展开,显示 JD / 简历 / 外链抓取计数。
 *   2) 点"重新抓取链接" → 请求携带 refresh=true(绕过 24 小时缓存)。
 *   3) 公司风格模式未选投递 → 前端直接拦截,提示必须先选投递,且不发创建请求。
 *
 * 与 s24-mock-context.spec.ts(真实后端 + 只桩 /generate)互补:本文件只验前端行为。
 */

const APP_ID = '5a24f000-0000-4000-8000-000000000024';
const RUN = Date.now().toString(36);
const CO = `S24Modes-${RUN}`;
const ROLE = `S24ModesRole-${RUN}`;

const fakeAuth: Auth = {
  token: 'e2e-stub-token',
  refresh: 'e2e-stub-refresh',
  user: { id: '5a24f000-0000-4000-8000-0000000000aa', email: 'e2e-stub@example.invalid', displayName: 'E2E' },
};

const contextBody = {
  company: { name: CO, profile: null },
  role: ROLE,
  jdText: 'Backend engineer role. Redis caching and .NET required.',
  jdSourceUrl: null,
  resumeText: 'Five years of .NET services.',
  resumeKind: 'Uploaded',
  links: [
    { url: 'https://example.invalid/a', title: 'A', text: 'page a', status: 'ok', fetchedAt: '2026-12-11T00:00:00Z' },
    { url: 'https://example.invalid/b', title: 'B', text: null, status: 'blocked', fetchedAt: '2026-12-11T00:00:00Z' },
    { url: 'https://example.invalid/c', title: 'C', text: 'page c', status: 'ok', fetchedAt: '2026-12-11T00:00:00Z' },
  ],
  linksFetchedAt: '2026-12-11T00:00:00Z',
};

/** 桩住对话框打开时会调用的列表接口,保证页面不触达真实后端。 */
async function stubMockPageApis(page: Page) {
  await page.route(/\/api\/assessment\/sessions(\?.*)?$/, (r: Route) =>
    r.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 20 } }));
  await page.route(/\/api\/assessment\/suggest(\?.*)?$/, (r: Route) =>
    r.fulfill({ status: 404, json: { title: 'stubbed' } }));
  await page.route(/\/api\/jobs\/applications(\?.*)?$/, (r: Route) =>
    r.fulfill({
      json: {
        items: [{ id: APP_ID, companyName: CO, role: ROLE, status: 'Applied', version: 1 }],
        total: 1, page: 1, pageSize: 100,
      },
    }));
}

test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => { try { localStorage.setItem('yi-tracker-view', 'list'); } catch { /* 忽略 */ } });
  await seedAuth(page, fakeAuth);
  // 应用启动会调用 /api/auth/me 校验令牌;假令牌若打到真实后端会 401,前端清会话并跳登录页。
  // 桩住 /me 返回假用户,让路由桩用例不依赖真实会话(注意 Playwright 后注册的路由优先,具体用例的桩仍会覆盖)。
  await page.route(/\/api\/auth\/me(\?.*)?$/, (r: Route) => r.fulfill({ json: fakeAuth.user }));
});

test('S24 · 带投递进入模拟对话框 → 出题资料展开显示 JD / 简历 / 外链计数', async ({ page }) => {
  await stubMockPageApis(page);
  await page.route(new RegExp(`/api/jobs/applications/${APP_ID}/interview-context`), (r: Route) =>
    r.fulfill({ json: contextBody }));

  await page.goto(`/mock?applicationId=${APP_ID}&mode=CompanyStyle`);
  const dialog = page.locator('.dialog');
  await expect(dialog).toBeVisible({ timeout: 30_000 });

  const toggle = dialog.locator('.ctx-toggle');
  await expect(toggle).toBeVisible();
  await toggle.click();

  const list = dialog.locator('.ctx-list');
  await expect(list).toBeVisible();
  // JD ✓、简历 ✓(中英文口径都接受)
  await expect(list).toContainText(/Yes|有/);
  // 3 个外链:2 个抓取成功、1 个失败
  await expect(list).toContainText(/2 fetched, 1 failed|已抓取 2 个,失败 1 个/);
});

test('S24 · 重新抓取链接 → 请求带 refresh=true', async ({ page }) => {
  await stubMockPageApis(page);
  const contextRequests: string[] = [];
  await page.route(new RegExp(`/api/jobs/applications/${APP_ID}/interview-context`), (r: Route) => {
    contextRequests.push(r.request().url());
    return r.fulfill({ json: contextBody });
  });

  await page.goto(`/mock?applicationId=${APP_ID}&mode=CompanyStyle`);
  const dialog = page.locator('.dialog');
  await expect(dialog).toBeVisible({ timeout: 30_000 });
  await dialog.locator('.ctx-toggle').click();
  await expect(dialog.locator('.ctx-list')).toBeVisible();

  const refreshed = page.waitForRequest((req) =>
    /interview-context/.test(req.url()) && /[?&]refresh=true\b/.test(req.url()));
  await dialog.getByRole('button', { name: /Refresh links|重新抓取链接/ }).click();
  await refreshed;

  expect(contextRequests.some((u) => /[?&]refresh=true\b/.test(u))).toBe(true);
});

test('S24 · 公司风格未选投递 → 前端拦截并提示,不发创建请求', async ({ page }) => {
  await stubMockPageApis(page);
  let createCalls = 0;
  await page.route(/\/api\/assessment\/sessions$/, (r: Route) => {
    if (r.request().method() === 'POST') createCalls += 1;
    return r.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 20 } });
  });

  // 公司 / 角色参数进入 CompanyStyle 模式,但没有投递 id。
  await page.goto(`/mock?company=${encodeURIComponent(CO)}&role=${encodeURIComponent(ROLE)}`);
  const dialog = page.locator('.dialog');
  await expect(dialog).toBeVisible({ timeout: 30_000 });

  await dialog.getByRole('button', { name: /创建并开始|Create and start|Créer et commencer/ }).click();
  await expect(dialog.locator('.form-err')).toContainText(
    /需要先选择一条投递|tracked application|candidature suivie/,
  );
  expect(createCalls).toBe(0);
});
