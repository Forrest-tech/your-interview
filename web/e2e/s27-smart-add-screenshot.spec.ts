import { expect, test } from '@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { apiLogin, seedAuth } from './helpers';

/**
 * S27:Tracker 智能粘贴接收截图。
 *
 * 夹具 e2e/fixtures/screenshot-jd.png 是**合成**截图(虚构职位:Backend Engineer / Example Labs),
 * 不含个人数据。粘贴后应:OCR 文字填入文本框 → 自动解析 → 解析面板出现。
 */
const FIXTURE = path.join(__dirname, 'fixtures', 'screenshot-jd.png');

test('tracker smart-add: pasting a screenshot fills the textarea with OCR text and runs parsing', async ({ page, request }) => {
  // 冷启动 OCR(RapidOCR 首次加载模型约十秒)预算;断言超时不变。
  test.setTimeout(180_000);
  const auth = await apiLogin(request);
  await seedAuth(page, auth);
  await page.goto('/tracker');
  // 先确认确实停在 /tracker 且工具栏已渲染:若会话恢复失败被踢到 /login,应在数秒内带着 URL 失败,
  // 而不是把 180s 的 OCR 预算耗在等待一个永远不出现的按钮上(CI 失败样本:/tracker 上 .smart-btn 从未出现)。
  await expect(page).toHaveURL(/\/tracker/, { timeout: 20_000 });
  await page.locator('.smart-btn').first().click({ timeout: 30_000 });

  const dialog = page.locator('mat-dialog-container');
  const textarea = dialog.locator('textarea[matInput]').first();
  const bytes = Array.from(fs.readFileSync(FIXTURE));

  // 与 t81 同口径:向文本框派发带图片的 paste 事件
  await textarea.evaluate((el, b) => {
    const dt = new DataTransfer();
    dt.items.add(new File([new Uint8Array(b as number[])], 'screenshot-jd.png', { type: 'image/png' }));
    el.dispatchEvent(new ClipboardEvent('paste', { clipboardData: dt }));
  }, bytes);

  // OCR 文字回填到文本框(识别 + 视觉兜底的最坏耗时由共享 OCR 决定,给足超时)
  await expect(textarea).toHaveValue(/Example Labs/i, { timeout: 120_000 });
  await expect(textarea).toHaveValue(/Backend Engineer/i);

  // 随后解析运行:基本信息表单出现
  await expect(dialog.locator('input[name="jdCompany"]')).toBeVisible({ timeout: 60_000 });
});
