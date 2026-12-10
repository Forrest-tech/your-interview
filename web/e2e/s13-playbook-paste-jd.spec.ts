import { expect, test, type APIRequestContext } from '@playwright/test';
import * as path from 'node:path';
import { API, apiLogin, createEntry, deleteEntry, seedAuth, type Auth } from './helpers';

/**
 * S13：Playbook 信息条原地补全 JD / 简历（写 Tracker 投递，两边同源）。
 * 覆盖：粘贴 JD → 信息条与 Tracker 投递同时可见；上传定制 PDF → 简历格显示；
 * 未关联条目经「关联投递」选择器关联；未关联条目「从此条目新建投递」。
 * 测试数据全部带 ts 后缀，结束时清理（失败也不掩盖主断言）。
 */

const PDF_FIXTURE = path.join(__dirname, 'fixtures', 't147-one-page.pdf');

async function createApplication(
  request: APIRequestContext,
  token: string,
  company: string,
  role: string
): Promise<{ companyId: string; appId: string }> {
  const h = { Authorization: `Bearer ${token}` };
  const c = await request.post(`${API}/api/jobs/companies`, { headers: h, data: { name: company } });
  expect(c.ok(), `建公司失败 ${c.status()}`).toBeTruthy();
  const companyId = ((await c.json()) as { id: string }).id;
  const a = await request.post(`${API}/api/jobs/applications`, { headers: h, data: { companyId, role } });
  expect(a.ok(), `建投递失败 ${a.status()}`).toBeTruthy();
  const appId = ((await a.json()) as { id: string }).id;
  return { companyId, appId };
}

async function cleanupApplication(request: APIRequestContext, token: string, appId: string | null, companyId: string | null): Promise<void> {
  const h = { Authorization: `Bearer ${token}` };
  try {
    if (appId) await request.delete(`${API}/api/jobs/applications/${appId}`, { headers: h });
    if (companyId) await request.delete(`${API}/api/jobs/companies/${companyId}`, { headers: h });
  } catch {
    /* 清理失败不阻断 */
  }
}

async function getApplicationJd(request: APIRequestContext, token: string, appId: string): Promise<string | null> {
  const r = await request.get(`${API}/api/jobs/applications/${appId}`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  expect(r.ok()).toBeTruthy();
  return ((await r.json()) as { jdText?: string | null }).jdText ?? null;
}

async function getEntryApplicationId(request: APIRequestContext, token: string, entryId: string): Promise<string | null> {
  const r = await request.get(`${API}/api/interviews/${entryId}`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  expect(r.ok()).toBeTruthy();
  return ((await r.json()) as { jobApplicationId?: string | null }).jobApplicationId ?? null;
}

async function linkEntry(request: APIRequestContext, token: string, entryId: string, appId: string): Promise<void> {
  const r = await request.post(`${API}/api/interviews/${entryId}/link-application`, {
    headers: { Authorization: `Bearer ${token}` },
    data: { jobApplicationId: appId },
  });
  expect(r.ok(), `关联失败 ${r.status()}`).toBeTruthy();
}

/** 信息条四格：0=JD 1=公司 2=简历 3=分数。 */
function stripCell(page: import('@playwright/test').Page, index: number) {
  return page.getByTestId('info-strip').locator('button.cell').nth(index);
}

test.describe('S13 Playbook fills JD and resume in place', () => {
  test('paste JD into an empty JD cell: strip and the Tracker application record hold the same text', async ({ page, request }) => {
    const ts = Date.now();
    const auth: Auth = await apiLogin(request);
    const company = `S13 Paste Co ${ts}`;
    const role = `S13 Paste Role ${ts}`;
    const marker = `S13-JD-${ts}`;
    const { companyId, appId } = await createApplication(request, auth.token, company, role);
    const entryId = await createEntry(request, auth.token, { companyName: company, role });
    try {
      await linkEntry(request, auth.token, entryId, appId);
      expect(await getApplicationJd(request, auth.token, appId)).toBeFalsy();

      await seedAuth(page, auth);
      await page.goto(`/playbook/${entryId}`);
      await expect(page.getByTestId('info-strip')).toBeVisible();

      await stripCell(page, 0).click();
      await page.getByTestId('paste-jd').click();
      await page.getByTestId('paste-jd-text').fill(`${marker} We build Angular and .NET services.`);
      await page.getByTestId('paste-jd-save').click();

      // 信息条：JD 格即时显示刚保存的正文
      await expect(stripCell(page, 0)).toContainText(marker);

      // Tracker 投递：同一份数据源（投递记录的 jdText，即 Playbook 与 Tracker 共用的字段）。
      expect(await getApplicationJd(request, auth.token, appId)).toContain(marker);

      // Tracker 抽屉：「Job Description」卡片显示 jdSummary（粘贴后由 Tracker 同款重解析回写）。
      await page.goto('/tracker');
      await page.getByText(role).first().click();
      await expect(page.getByText(marker).first()).toBeVisible();
    } finally {
      await deleteEntry(request, auth.token, entryId);
      await cleanupApplication(request, auth.token, appId, companyId);
    }
  });

  test('attach a tailored PDF: the resume cell shows the file', async ({ page, request }) => {
    const ts = Date.now();
    const auth: Auth = await apiLogin(request);
    const company = `S13 Resume Co ${ts}`;
    const role = `S13 Resume Role ${ts}`;
    const { companyId, appId } = await createApplication(request, auth.token, company, role);
    const entryId = await createEntry(request, auth.token, { companyName: company, role });
    try {
      await linkEntry(request, auth.token, entryId, appId);

      await seedAuth(page, auth);
      await page.goto(`/playbook/${entryId}`);
      await expect(page.getByTestId('info-strip')).toBeVisible();

      await stripCell(page, 2).click();
      await page.getByTestId('attach-resume').click();
      const [chooser] = await Promise.all([
        page.waitForEvent('filechooser'),
        page.getByTestId('attach-upload').click(),
      ]);
      await chooser.setFiles(PDF_FIXTURE);

      await expect(stripCell(page, 2)).toContainText('t147-one-page.pdf');
      // 上传后 Tracker 投递的有效简历即为该 PDF（同源）
      const r = await request.get(`${API}/api/jobs/applications/${appId}/resume`, {
        headers: { Authorization: `Bearer ${auth.token}` },
      });
      expect(r.ok()).toBeTruthy();
      expect(((await r.json()) as { fileName?: string | null }).fileName).toBe('t147-one-page.pdf');
    } finally {
      await deleteEntry(request, auth.token, entryId);
      await cleanupApplication(request, auth.token, appId, companyId);
    }
  });

  test('unlinked entry: link it to an existing application through the picker', async ({ page, request }) => {
    const ts = Date.now();
    const auth: Auth = await apiLogin(request);
    const pickCompany = `S13 Pick Co ${ts}`;
    const pickRole = `S13 Pick Role ${ts}`;
    const marker = `S13-LINKED-JD-${ts}`;
    const { companyId, appId } = await createApplication(request, auth.token, pickCompany, pickRole);
    // 条目公司/岗位与任何投递都不同，避免自动匹配先行关联
    const entryId = await createEntry(request, auth.token, {
      companyName: `S13 Free Co ${ts}`,
      role: `S13 Free Role ${ts}`,
    });
    try {
      expect(await getEntryApplicationId(request, auth.token, entryId)).toBeNull();

      await seedAuth(page, auth);
      await page.goto(`/playbook/${entryId}`);
      await expect(page.getByTestId('info-strip')).toBeVisible();

      await stripCell(page, 0).click();
      await page.getByTestId('paste-jd').click();

      // 未关联：先弹出关联选择器
      await expect(page.getByTestId('link-search')).toBeVisible();
      await page.getByTestId('link-search').fill(`S13 Pick Co ${ts}`);
      await page.getByTestId('link-candidate').first().click();

      await expect.poll(() => getEntryApplicationId(request, auth.token, entryId)).toBe(appId);

      // 关联后再粘贴，写入的是被关联的投递
      await expect(page.getByTestId('link-search')).toHaveCount(0);
      await page.getByTestId('paste-jd').click();
      await page.getByTestId('paste-jd-text').fill(marker);
      await page.getByTestId('paste-jd-save').click();
      await expect(stripCell(page, 0)).toContainText(marker);
      expect(await getApplicationJd(request, auth.token, appId)).toContain(marker);
    } finally {
      await deleteEntry(request, auth.token, entryId);
      await cleanupApplication(request, auth.token, appId, companyId);
    }
  });

  test('unlinked entry: create an application from the entry and link it', async ({ page, request }) => {
    const ts = Date.now();
    const auth: Auth = await apiLogin(request);
    const company = `S13 New Co ${ts}`;
    const role = `S13 New Role ${ts}`;
    const entryId = await createEntry(request, auth.token, { companyName: company, role });
    let appId: string | null = null;
    let companyId: string | null = null;
    try {
      await seedAuth(page, auth);
      await page.goto(`/playbook/${entryId}`);
      await expect(page.getByTestId('info-strip')).toBeVisible();

      await stripCell(page, 2).click();
      await page.getByTestId('attach-resume-link').click();
      await expect(page.getByTestId('link-create')).toBeVisible();
      await page.getByTestId('link-create').click();

      await expect.poll(() => getEntryApplicationId(request, auth.token, entryId)).not.toBeNull();
      appId = await getEntryApplicationId(request, auth.token, entryId);
      expect(appId).toBeTruthy();

      // 新投递的公司与岗位来自条目
      const r = await request.get(`${API}/api/jobs/applications/${appId}`, {
        headers: { Authorization: `Bearer ${auth.token}` },
      });
      const app = (await r.json()) as { role?: string; companyId?: string };
      expect(app.role).toBe(role);
      companyId = app.companyId ?? null;
    } finally {
      await deleteEntry(request, auth.token, entryId);
      await cleanupApplication(request, auth.token, appId, companyId);
    }
  });
  test('paste tailored resume text (no PDF): the resume cell shows the pasted text as the effective resume', async ({ page, request }) => {
    const ts = Date.now();
    const auth: Auth = await apiLogin(request);
    const company = `S13 Text Resume Co ${ts}`;
    const role = `S13 Text Resume Role ${ts}`;
    const marker = `S13-RESUME-TEXT-${ts}`;
    const { companyId, appId } = await createApplication(request, auth.token, company, role);
    const entryId = await createEntry(request, auth.token, { companyName: company, role });
    try {
      await linkEntry(request, auth.token, entryId, appId);

      await seedAuth(page, auth);
      await page.goto(`/playbook/${entryId}`);
      await expect(page.getByTestId('info-strip')).toBeVisible();

      await stripCell(page, 2).click();
      await page.getByTestId('attach-resume').click();
      await page.getByTestId('attach-paste-text').click();
      await page.getByTestId('paste-resume-text').fill(`${marker} Senior engineer, C# and Angular.`);
      await page.getByTestId('paste-resume-save').click();

      await expect(stripCell(page, 2)).toContainText('tailored-resume.txt');
      const r = await request.get(`${API}/api/jobs/applications/${appId}/resume`, {
        headers: { Authorization: `Bearer ${auth.token}` },
      });
      const body = (await r.json()) as { kind?: string; textContent?: string | null };
      expect(body.kind).toBe('tailored');
      expect(body.textContent ?? '').toContain(marker);
    } finally {
      await deleteEntry(request, auth.token, entryId);
      await cleanupApplication(request, auth.token, appId, companyId);
    }
  });
});
