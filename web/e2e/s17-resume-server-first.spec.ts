import { expect, test } from '@playwright/test';
import { API, apiLogin, seedAuth } from './helpers';

/**
 * S17：简历服务端优先。
 * 本地草稿是陈旧的（基于旧 rowVersion），服务端已被别处更新：
 * 页面必须显示服务端文本，并出现"有未保存草稿"横幅，而不是静默用草稿覆盖。
 */
test('stale local draft: server text wins and the restore banner is shown', async ({ page, request }) => {
  const auth = await apiLogin(request);
  const headers = { Authorization: `Bearer ${auth.token}` };

  // 1) 服务端先存 V1，记下它的 rowVersion（草稿将基于它）
  const v1Get = await request.get(`${API}/api/jobs/resume-text`, { headers });
  expect(v1Get.ok()).toBeTruthy();
  const v1 = (await v1Get.json()) as { rowVersion?: number | null };
  const put1 = await request.put(`${API}/api/jobs/resume-text`, {
    headers,
    data: { resumeText: 'S17-SERVER-V1', rowVersion: v1.rowVersion ?? null },
  });
  expect(put1.ok()).toBeTruthy();
  const basedOn = ((await put1.json()) as { rowVersion?: number | null }).rowVersion ?? null;

  // 2) 服务端再改成 V2，让草稿过时
  const put2 = await request.put(`${API}/api/jobs/resume-text`, {
    headers,
    data: { resumeText: 'S17-SERVER-V2', rowVersion: basedOn },
  });
  expect(put2.ok()).toBeTruthy();

  // 3) 本地留一份基于 V1 的未保存草稿
  await seedAuth(page, auth);
  await page.addInitScript((draft: string) => {
    localStorage.setItem('yi-my-resume-draft', draft);
  }, JSON.stringify({ text: 'S17-LOCAL-DRAFT', basedOnVersion: basedOn, savedAt: new Date().toISOString() }));

  await page.goto('/resume');

  // 4) 编辑框显示服务端 V2，横幅提示有草稿
  await expect(page.locator('[data-resume-draft-banner]')).toBeVisible();
  await expect(page.locator('[data-resume-draft-banner]')).toContainText(/草稿|draft/i);
  // 正文默认只读展示，点编辑才进入编辑框
  await page.getByRole('button', { name: /编辑|Edit/ }).first().click();
  await expect(page.locator('textarea')).toHaveValue('S17-SERVER-V2');
});
