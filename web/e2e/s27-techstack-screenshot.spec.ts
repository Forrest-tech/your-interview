import { expect, test } from '@playwright/test';
import * as path from 'node:path';
import { API, apiLogin, deleteKnowledgeItem, seedAuth } from './helpers';

/**
 * S27:Tech Stack 从截图建卡。
 *
 * 夹具 e2e/fixtures/screenshot-jd.png 是**合成**截图(第一行 "Backend Engineer",其余为虚构信息)。
 * 第一行应落入"面试题干",其余应落入"概念讲解"。保存的测试卡在用例末尾清理。
 */
const FIXTURE = path.join(__dirname, 'fixtures', 'screenshot-jd.png');

test('tech stack: "From screenshot" fills the question and notes, then saves a card', async ({ page, request }) => {
  // 冷启动 OCR(RapidOCR 首次加载模型约十秒)预算;断言超时不变。
  test.setTimeout(180_000);
  const auth = await apiLogin(request);
  const title = `S27-SHOT-${Date.now()}`;
  await seedAuth(page, auth);
  await page.goto('/tech-stack');

  // 页头右上角的蓝色 "+"(新增条目):按图标名定位
  await page.locator('button:has(mat-icon:text-is("add"))').first().click();
  const dialog = page.locator('mat-dialog-container');

  // 点击"从截图识别"会打开系统文件选择框:用 filechooser 事件注入夹具
  const shotButton = dialog.getByRole('button', { name: /从截图识别|From screenshot/ });
  const [chooser] = await Promise.all([page.waitForEvent('filechooser'), shotButton.click()]);
  await chooser.setFiles(FIXTURE);

  await expect(dialog.locator('textarea[name="question"]')).toHaveValue(/Backend Engineer/, { timeout: 120_000 });
  await expect(dialog.locator('textarea[name="conceptExplanation"]')).toHaveValue(/Example Labs/i);

  // 补必填的标题与分类后保存
  await dialog.locator('input[name="title"]').fill(title);
  await dialog.locator('input[name="topic"]').fill('S27');
  await dialog.getByRole('button', { name: /保存|Save/ }).last().click();
  await expect(dialog).toBeHidden({ timeout: 30_000 });

  // 清理:找到本用例建的卡并删除
  const r = await request.get(`${API}/api/knowledge?search=${encodeURIComponent(title)}`, {
    headers: { Authorization: `Bearer ${auth.token}` },
  });
  const body = (await r.json()) as { items?: { id: string; title: string }[] };
  for (const item of body.items ?? []) {
    if (item.title === title) await deleteKnowledgeItem(request, auth.token, item.id);
  }
});
