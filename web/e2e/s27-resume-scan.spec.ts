import { expect, test } from '@playwright/test';
import * as path from 'node:path';
import { apiLogin, seedAuth } from './helpers';

/**
 * S27:扫描件简历经 OCR 进入可编辑文本框。
 *
 * 夹具 e2e/fixtures/scanned-resume.pdf 是**合成**扫描件:一页 JPEG 图像、无文字层,
 * 内容为虚构简历("Sample Applicant" / "Acme Widgets"),不含任何个人数据。
 *
 * 本用例只做识别与编辑,不保存(不改动测试账号的简历数据)。
 * OCR 走真实共享服务(经网关 /api/ocr,需登录)。
 */
const FIXTURE = path.join(__dirname, 'fixtures', 'scanned-resume.pdf');

test('scanned PDF resume: OCR text fills the editable box with a review notice', async ({ page, request }) => {
  // 冷启动 OCR(RapidOCR 首次加载模型约十秒)+ 逐页渲染,单用例预算须大于默认 30s;断言超时不变。
  test.setTimeout(180_000);
  const auth = await apiLogin(request);
  await seedAuth(page, auth);
  // 编辑态初始为"编辑中",服务端状态返回后才会按是否已有简历切换。
  // 必须等服务端状态应用完(文本框或"编辑"按钮出现),再决定是否点编辑,否则会被随后的状态切换覆盖。
  const stateLoaded = page.waitForResponse(
    (r) => r.url().includes('/api/jobs/resume-text') && r.request().method() === 'GET',
  );
  await page.goto('/resume');
  await stateLoaded;

  const upload = page.locator('input[type="file"][accept*=".pdf"]');
  const edit = page.getByRole('button', { name: /编辑|Edit/ }).first();
  const textarea = page.locator('.resume-field textarea');
  await expect(edit.or(textarea).first()).toBeVisible({ timeout: 30_000 });
  // 已有简历时默认只读展示,先进入编辑态(上传区只在编辑态出现)
  if (await edit.isVisible()) await edit.click();
  await expect(upload).toBeAttached();

  // 失败诊断:收集控制台错误,便于在 CI 日志里看到页面实际状态(断言本身不变)
  const consoleErrors: string[] = [];
  page.on('console', (m) => { if (m.type() === 'error' || m.type() === 'warning') consoleErrors.push(m.text()); });
  page.on('pageerror', (e) => consoleErrors.push(`pageerror: ${e.message}`));

  await upload.setInputFiles(FIXTURE);

  // 来源标注:文字由 OCR 识别,请核对
  try {
    await expect(page.getByTestId('resume-ocr-notice')).toBeVisible({ timeout: 120_000 });
  } catch (err) {
    // 失败时把页面实际状态(提示条、文本框、控制台错误)并入错误信息,断言本身不变
    const snack = await page.locator('mat-snack-bar-container').allInnerTexts().catch(() => [] as string[]);
    const box = await page.locator('.resume-field textarea').inputValue().catch(() => '<no textarea>');
    throw new Error(
      `${(err as Error).message}\nsnack=${JSON.stringify(snack)}\n` +
        `textarea=${JSON.stringify(box.slice(0, 160))}\nconsole=${JSON.stringify(consoleErrors.slice(-12))}`,
    );
  }

  // 识别出的正文(夹具里的虚构简历词句,OCR 允许个别字符误差,取高辨识度词)
  const box = page.locator('.resume-field textarea');
  await expect(box).toHaveValue(/Acme|Angular|Sample/i, { timeout: 10_000 });

  // 可编辑:追加一行后仍保留
  await box.click();
  await page.keyboard.press('Control+End');
  await page.keyboard.type('\nS27-EDIT-CHECK');
  await expect(box).toHaveValue(/S27-EDIT-CHECK/);
});
