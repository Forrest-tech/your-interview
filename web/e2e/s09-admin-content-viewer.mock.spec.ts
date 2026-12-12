import { expect, test, type Page, type Route } from '@playwright/test';

/**
 * module-review 2026-12 · S09 · 管理员只读内容查看(路由桩版,不依赖后端)。
 *
 * 覆盖(真实后端版见 s09-admin-content.spec.ts):
 *  - 授权流程:用户列表"查看内容" → 理由 → 授权令牌(内存)→ 横幅
 *  - 六个分区都能打开,且每个内容请求都以授权令牌(而非管理员会话)发出
 *  - 所有内容请求都是 GET(视图无写入口)
 *  - 录音回放:实战机经音频、练习录音都以 Blob URL 播放
 *  - 结束查看:撤销授权(DELETE content-access)并返回管理后台
 *
 * 运行前提:前端开发服务可达(E2E_WEB);后端探活由 E2E_SKIP_BACKEND_HEALTH=1 跳过。
 */
const GRANT_TOKEN = 'grant-token-s09-mock';
const ADMIN_TOKEN = 'admin-token-s09-mock';
const GRANT_ID = 'grant-s09-mock';

const ADMIN = {
  id: 'u-admin', email: 'admin@example.test', displayName: 'Admin Mock', isActive: true,
  mustChangePassword: false, createdAt: '2026-12-01T00:00:00Z', roles: ['Admin'],
  // 用户列表的操作列(含"查看内容")只在 canWriteUsers 为真时渲染,故管理员需同时持有 admin.users.write。
  permissions: ['admin.users.read', 'admin.users.write', 'admin.content.moderate', 'admin.audit.read'],
};
const TARGET = {
  id: 'u-target', email: 'target@example.test', displayName: 'Target Mock', isActive: true,
  mustChangePassword: false, createdAt: '2026-12-01T00:00:00Z', roles: ['User'],
};

const paged = (items: unknown[]) => ({ items, total: items.length, page: 1, pageSize: 50, totalPages: 1, hasNext: false });

function json(route: Route, body: unknown, status = 200): Promise<void> {
  return route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });
}

function audio(route: Route): Promise<void> {
  return route.fulfill({ status: 200, contentType: 'audio/webm', body: Buffer.from('RIFFmock') });
}

interface Seen { method: string; path: string; auth: string | undefined }

/** 安装路由桩:返回记录下来的请求,便于断言授权头与方法。 */
async function mockBackend(page: Page): Promise<Seen[]> {
  const seen: Seen[] = [];
  await page.route('**/api/**', async (route) => {
    const req = route.request();
    const url = new URL(req.url());
    const path = url.pathname;
    const method = req.method();
    seen.push({ method, path, auth: req.headers()['authorization'] });

    if (path === '/api/auth/me') return json(route, ADMIN);
    if (path === '/api/admin/stats') return json(route, {
      totalUsers: 2, activeUsers: 2, newUsersLast7Days: 0, totalRoles: 2, totalAuditEvents: 0,
      failedLoginsLast24h: 0, lockedAccounts: 0, signupsTrend: [],
    });
    if (path === '/api/admin/users' && method === 'GET') return json(route, paged([TARGET, ADMIN]));
    if (path === '/api/admin/roles') return json(route, []);
    if (path === '/api/admin/permissions') return json(route, []);
    if (path.endsWith('/content-access') && method === 'POST') return json(route, {
      grantId: GRANT_ID, targetUserId: TARGET.id, token: GRANT_TOKEN,
      expiresAt: new Date(Date.now() + 30 * 60_000).toISOString(),
    });
    if (path === `/api/admin/content-access/${GRANT_ID}` && method === 'DELETE') return route.fulfill({ status: 204, body: '' });

    // ---- 内容分区(只读 GET)----
    if (path === '/api/jobs/applications') return json(route, paged([
      { id: 'app-1', companyId: 'co-1', companyName: 'MockCo', role: 'Engineer', status: 'Applied' },
    ]));
    if (path === '/api/interviews' && method === 'GET') return json(route, paged([
      { id: 'entry-1', companyName: 'MockCo', role: 'Engineer', roundNo: 1, status: 'Done' },
    ]));
    if (path === '/api/interviews/entry-1') return json(route, {
      id: 'entry-1', companyName: 'MockCo', role: 'Engineer',
      assets: [{ id: 'asset-1', fileName: 'round1.webm', kind: 'Audio', hasTranscript: false }],
    });
    if (path === '/api/interviews/entry-1/assets/asset-1/audio') return audio(route);
    if (path === '/api/knowledge') return json(route, paged([
      { id: 'k-1', title: 'Kafka basics', topic: 'Messaging' },
    ]));
    if (path === '/api/assessment/materials') return json(route, []);
    if (path === '/api/assessment/recordings') return json(route, [
      { id: 'rec-1', createdAt: '2026-12-02T10:00:00Z', durationSeconds: 3 },
    ]);
    if (path === '/api/assessment/recordings/rec-1/audio') return audio(route);
    if (path === '/api/assessment/sessions') return json(route, paged([
      { id: 'ms-1', title: 'Mock one', mode: 'Quick', status: 'Done', answeredCount: 1, questionCount: 2 },
    ]));
    if (path === '/api/analytics/dashboard') return json(route, {
      activity: { practiceDays: 3, sessionsThisWeek: 1 },
      mastery: [{ topic: 'Messaging', mastered: 1, total: 2 }],
    });

    return json(route, paged([]));
  });
  return seen;
}

async function seedAdmin(page: Page): Promise<void> {
  await page.addInitScript((a: { token: string; user: string }) => {
    localStorage.setItem('yi.accessToken', a.token);
    localStorage.setItem('yi.refreshToken', 'refresh-s09-mock');
    localStorage.setItem('yi.user', a.user);
  }, { token: ADMIN_TOKEN, user: JSON.stringify(ADMIN) });
}

/** 管理员在用户列表对目标用户发起"查看内容",填理由并提交,停在只读视图。 */
async function openViewerForTarget(page: Page): Promise<void> {
  await page.goto('/admin');
  const row = page.locator('tr.mat-mdc-row', { hasText: TARGET.email }).first();
  await expect(row).toBeVisible({ timeout: 30_000 });
  await row.locator('[data-testid="view-content"]').click();
  // 逐字输入而非 fill():fill 写入后理由框的值会被清空,导致提交按钮保持禁用(与真实键入行为不一致)。
  const reason = page.locator('[data-testid="content-reason"]');
  await reason.click();
  await reason.pressSequentially('S09 mock check: read-only viewer walkthrough.');
  await page.locator('[data-testid="content-reason-submit"]').click();
  await expect(page).toHaveURL(new RegExp(`/admin/users/${TARGET.id}/content`));
  await expect(page.locator('[data-testid="content-banner"]')).toBeVisible({ timeout: 30_000 });
}

test.describe('S09 · 管理员内容查看(路由桩)', () => {
  test('six read-only areas load with the grant token and no write requests', async ({ page }) => {
    await seedAdmin(page);
    const seen = await mockBackend(page);
    await openViewerForTarget(page);

    await expect(page.locator('[data-testid="content-tracker-list"]')).toContainText('MockCo');

    await page.locator('[data-testid="content-tab-playbook"]').click();
    await expect(page.locator('[data-testid="content-playbook-list"]')).toContainText('Engineer');

    await page.locator('[data-testid="content-tab-techstack"]').click();
    await expect(page.locator('[data-testid="content-techstack-list"]')).toContainText('Kafka basics');

    await page.locator('[data-testid="content-tab-practice"]').click();
    await expect(page.locator('[data-testid="content-practice-recordings"]')).toContainText('3s');

    await page.locator('[data-testid="content-tab-mock"]').click();
    await expect(page.locator('[data-testid="content-mock-list"]')).toContainText('Mock one');

    await page.locator('[data-testid="content-tab-analytics"]').click();
    await expect(page.locator('[data-testid="content-analytics-activity"]')).toContainText('3');

    // 内容请求只用授权令牌,且全部是 GET
    const contentCalls = seen.filter((s) => s.path.startsWith('/api/jobs/') || s.path.startsWith('/api/interviews')
      || s.path.startsWith('/api/knowledge') || s.path.startsWith('/api/assessment/') || s.path.startsWith('/api/analytics/'));
    expect(contentCalls.length).toBeGreaterThan(0);
    for (const c of contentCalls) {
      expect(c.method, `${c.method} ${c.path}`).toBe('GET');
      expect(c.auth, `${c.path} 应携带授权令牌`).toBe(`Bearer ${GRANT_TOKEN}`);
    }
    expect(seen.some((s) => s.method !== 'GET' && s.path.startsWith('/api/jobs/'))).toBe(false);
  });

  test('recording playback uses blob URLs, and ending the view revokes the grant', async ({ page }) => {
    await seedAdmin(page);
    const seen = await mockBackend(page);
    await openViewerForTarget(page);

    // 实战机经录音
    await page.locator('[data-testid="content-tab-playbook"]').click();
    await page.locator('[data-testid="content-entry-entry-1"]').click();
    await page.locator('[data-testid="content-play-asset-1"]').click();
    await expect(page.locator('audio').first()).toHaveAttribute('src', /^blob:/, { timeout: 30_000 });

    // 练习录音
    await page.locator('[data-testid="content-tab-practice"]').click();
    await page.locator('[data-testid="content-rec-play-rec-1"]').click();
    await expect(page.locator('audio').last()).toHaveAttribute('src', /^blob:/, { timeout: 30_000 });

    const audioCalls = seen.filter((s) => s.path.endsWith('/audio'));
    expect(audioCalls.length).toBe(2);
    for (const c of audioCalls) expect(c.auth).toBe(`Bearer ${GRANT_TOKEN}`);

    // 结束查看:撤销授权并返回管理后台
    await page.locator('[data-testid="content-end"]').click();
    await expect(page).toHaveURL(/\/admin$/);
    await expect.poll(() => seen.some((s) => s.method === 'DELETE' && s.path === `/api/admin/content-access/${GRANT_ID}`)).toBe(true);
  });
});
