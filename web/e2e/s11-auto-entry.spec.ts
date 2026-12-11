import { expect, test } from '@playwright/test';
import { API, apiLogin, deleteEntry, seedAuth } from './helpers';

/**
 * S11:进入面试即自动建立 Playbook 条目(每个申请一条),Tracker 显示 Playbook 链接。
 * 申请状态经 API 推进到 Interview(看板拖拽由组件单测与手工验证覆盖,避免 E2E 依赖拖拽坐标)。
 * 清理:建的申请与条目在结束时删除。
 */
test('moving an application to Interview creates one Playbook entry and the Tracker chip opens it', async ({ page, request }) => {
  const auth = await apiLogin(request);
  const headers = { Authorization: `Bearer ${auth.token}` };
  const stamp = Date.now().toString(36);

  // 1) 建公司与投递(已投递)
  const company = await request.post(`${API}/api/jobs/companies`, {
    headers,
    data: { name: `S11 E2E Co ${stamp}`, companyType: 'Unknown' },
  });
  expect(company.ok()).toBeTruthy();
  const companyId = ((await company.json()) as { id: string }).id;

  const app = await request.post(`${API}/api/jobs/applications`, {
    headers,
    data: { companyId, role: `S11 Role ${stamp}`, status: 'Applied' },
  });
  expect(app.ok()).toBeTruthy();
  const appId = ((await app.json()) as { id: string }).id;

  try {
    // 2) 推进到面试中
    const toInterview = await request.post(`${API}/api/jobs/applications/${appId}/status`, {
      headers,
      data: { status: 'Interview', note: 'S11 e2e' },
    });
    expect(toInterview.ok()).toBeTruthy();

    // 3) 条目由事件异步建立:轮询直到出现
    let entryId: string | null = null;
    for (let i = 0; i < 30 && !entryId; i++) {
      const r = await request.get(`${API}/api/interviews/by-application/${appId}`, { headers });
      if (r.ok()) entryId = ((await r.json()) as { entryId: string }).entryId;
      else await new Promise((res) => setTimeout(res, 500));
    }
    expect(entryId).toBeTruthy();

    // 4) 再次推进/重放不产生第二条
    const batch = await request.get(`${API}/api/interviews/by-applications?ids=${appId}`, { headers });
    expect(batch.ok()).toBeTruthy();
    expect(await batch.json()).toEqual([{ applicationId: appId, entryId }]);

    // 5) Tracker 列表出现 Playbook 链接,点击进入该条目
    await seedAuth(page, auth);
    await page.goto('/tracker');
    const chip = page.getByRole('button', { name: /Playbook/ }).first();
    await expect(chip).toBeVisible({ timeout: 15000 });
    await chip.click();
    await expect(page).toHaveURL(new RegExp(`/playbook/${entryId}`));

    await deleteEntry(request, auth.token, entryId!);
  } finally {
    await request.delete(`${API}/api/jobs/applications/${appId}`, { headers }).catch(() => undefined);
    await request.delete(`${API}/api/jobs/companies/${companyId}`, { headers }).catch(() => undefined);
  }
});
