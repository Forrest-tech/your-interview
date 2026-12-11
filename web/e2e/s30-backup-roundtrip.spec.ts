import { readFileSync } from 'node:fs';
import { expect, test, type APIRequestContext } from '@playwright/test';
import { API, apiLogin, deleteApplication, seedAuth, type Auth } from './helpers';

/**
 * S30(part A)E2E:Tracker 备份走后端的往返。
 * 导出(下载一份 JSON,含 jobs + interviews 两段)→ 删一条投递与一条 STAR 故事 →
 * 在 Tracker 里导入这份文件 → 两条都回来了(同一 id)。
 */
const RUN = Date.now().toString(36);
const CO = `S30Co-${RUN}`;
const ROLE = `S30Backup-${RUN}`;
const STORY = `s30-${RUN}`;

function headers(auth: Auth) {
  return { Authorization: `Bearer ${auth.token}` };
}

async function createApplication(request: APIRequestContext, auth: Auth): Promise<string> {
  const co = await request.post(`${API}/api/jobs/companies`, { headers: headers(auth), data: { name: CO } });
  if (!co.ok()) throw new Error(`[e2e] 建公司失败 HTTP ${co.status()}`);
  const companyId = ((await co.json()) as { id: string }).id;
  const r = await request.post(`${API}/api/jobs/applications`, {
    headers: headers(auth), data: { companyId, role: ROLE, status: 'Applied' },
  });
  if (!r.ok()) throw new Error(`[e2e] 建投递失败 HTTP ${r.status()} ${(await r.text()).slice(0, 200)}`);
  return ((await r.json()) as { id: string }).id;
}

async function storyExists(request: APIRequestContext, auth: Auth): Promise<boolean> {
  const r = await request.get(`${API}/api/interviews/star-stories`, { headers: headers(auth) });
  expect(r.ok()).toBeTruthy();
  return ((await r.json()) as { clientId: string }[]).some((s) => s.clientId === STORY);
}

test('S30 · 导出备份、删一条、再导入,数据回来', async ({ page, request }) => {
  const auth = await apiLogin(request);
  const appId = await createApplication(request, auth);
  const put = await request.put(`${API}/api/interviews/star-stories/${STORY}`, {
    headers: headers(auth),
    data: { title: `S30 story ${RUN}`, situation: 'S', task: 'T', action: 'A', result: 'Cut 30%', tags: 'e2e' },
  });
  expect(put.ok(), `建故事失败 HTTP ${put.status()}`).toBeTruthy();

  try {
    await page.addInitScript(() => { try { localStorage.setItem('yi-tracker-view', 'list'); } catch { /* 忽略 */ } });
    await seedAuth(page, auth);
    await page.goto('/tracker');
    const row = page.locator('.list-row', { hasText: ROLE });
    await expect(row).toBeVisible({ timeout: 30_000 });

    // 1) 导出:一份 JSON,两段都在
    await page.getByTestId('tracker-more-menu').click();
    const [download] = await Promise.all([
      page.waitForEvent('download'),
      page.getByTestId('tracker-backup-export').click(),
    ]);
    expect(download.suggestedFilename()).toMatch(/^your-interview-backup-\d{4}-\d{2}-\d{2}\.json$/);
    const file = await download.path();
    const backup = JSON.parse(readFileSync(file, 'utf-8')) as {
      format: string; version: number;
      jobs: { applications: { id: string }[] };
      interviews: { starStories: { clientId: string }[] };
    };
    expect(backup.format).toBe('your-interview-backup');
    expect(backup.version).toBe(2);
    expect(backup.jobs.applications.some((a) => a.id === appId)).toBeTruthy();
    expect(backup.interviews.starStories.some((s) => s.clientId === STORY)).toBeTruthy();

    // 2) 删一条投递、一条故事
    const del = await request.delete(`${API}/api/jobs/applications/${appId}`, { headers: headers(auth) });
    expect(del.status()).toBe(204);
    const delStory = await request.delete(`${API}/api/interviews/star-stories/${STORY}`, { headers: headers(auth) });
    expect(delStory.status()).toBe(204);
    await Promise.all([
      page.waitForResponse((r) => r.url().includes('/api/jobs/applications') && r.request().method() === 'GET',
        { timeout: 30_000 }),
      page.reload(),
    ]);
    await expect(row).toHaveCount(0, { timeout: 10_000 });
    expect(await storyExists(request, auth)).toBeFalsy();

    // 3) 导入同一份文件:投递回到列表,故事回到故事库
    await page.getByTestId('tracker-more-menu').click();
    await page.getByTestId('tracker-backup-file').setInputFiles(file);
    await page.keyboard.press('Escape');
    await expect(row).toBeVisible({ timeout: 30_000 });
    await expect.poll(() => storyExists(request, auth), { timeout: 15_000 }).toBeTruthy();

    const back = await request.get(`${API}/api/jobs/applications/${appId}`, { headers: headers(auth) });
    expect(back.ok(), '恢复后投递按原 id 可读').toBeTruthy();
  } finally {
    await request.delete(`${API}/api/interviews/star-stories/${STORY}`, { headers: headers(auth) }).catch(() => undefined);
    await deleteApplication(request, auth.token, appId);
  }
});
