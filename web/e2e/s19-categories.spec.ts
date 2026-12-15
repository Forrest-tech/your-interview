import { expect, test, type APIRequestContext } from '@playwright/test';
import { API, apiLogin, createKnowledgeItem, deleteKnowledgeItem, seedAuth } from './helpers';

/**
 * S19(module-review 2026-12)E2E:Tech Stack 分类实体 —— 新建、改大小写、合并两个分类,计数随之正确。
 *
 * 真实栈(不 mock):分类与卡片经 API 种子,界面操作走分类管理弹窗;
 * 结束后按标签清理本用例造的卡片与分类(不留残渣、不依赖他人数据)。
 */

async function categoriesOf(request: APIRequestContext, token: string) {
  const r = await request.get(`${API}/api/knowledge/categories`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  if (!r.ok()) throw new Error(`[e2e] 读分类失败: HTTP ${r.status()}`);
  return (await r.json()) as Array<{ id: string; name: string; count: number }>;
}

test.describe('S19 · Tech Stack 分类实体', () => {
  test('新建、改大小写、合并两个分类,计数正确', async ({ page, request }) => {
    const auth = await apiLogin(request);
    await seedAuth(page, auth);
    const tag = `s19${Date.now().toString(36)}`;
    const nameA = `${tag}alpha`;
    const nameB = `${tag}beta`;
    const nameC = `${tag}gamma`;
    const upperA = nameA.toUpperCase();

    const cardIds: string[] = [];
    try {
      // 种子:A 下一张卡,B 下一张卡;C 为空分类(经界面新建)
      cardIds.push(await createKnowledgeItem(request, auth.token, {
        title: `${tag} card a`, topic: nameA, question: 'q a', importance: 3, difficulty: 3,
      }));
      cardIds.push(await createKnowledgeItem(request, auth.token, {
        title: `${tag} card b`, topic: nameB, question: 'q b', importance: 3, difficulty: 3,
      }));

      await page.goto('/tech-stack');
      await page.getByTestId('open-category-manager').click();
      const dialog = page.locator('mat-dialog-container');
      const rowFor = (name: string) => dialog.locator(`[data-testid="cat-row"][data-name="${name}"]`);

      // 1. 新建空分类 C
      // 弹窗 ngModel 的初值异步写入,过早的 fill 可能被清空:重试直到输入值稳定
      // 以「添加按钮可点」为准:输入框有值不代表 ngModel 收到
      await expect(async () => {
        await dialog.getByTestId('cat-add-input').fill('');
        await dialog.getByTestId('cat-add-input').fill(nameC);
        await expect(dialog.getByTestId('cat-add-button')).toBeEnabled({ timeout: 1_000 });
      }).toPass({ timeout: 15_000 });
      await dialog.getByTestId('cat-add-button').click();
      await expect(rowFor(nameC)).toBeVisible();
      await expect(rowFor(nameC).getByTestId('cat-count')).toHaveText('0');

      // 同名(忽略大小写)再建 → 前端拦下,不出现第二行
      await dialog.getByTestId('cat-add-input').fill(nameC.toUpperCase());
      await expect(dialog.getByTestId('cat-add-button')).toBeDisabled();
      await expect(dialog.getByTestId('cat-add-exists')).toBeVisible();

      // 2. 仅改大小写:A → 全大写,计数仍为 1
      await rowFor(nameA).getByTestId('cat-name').click();
      await dialog.getByTestId('cat-rename-input').fill(upperA);
      await dialog.getByTestId('cat-rename-save').click();
      await page.locator('.cf-ok').click(); // 有卡片时的改名确认框(renameWarn)
      await expect(rowFor(upperA)).toBeVisible();
      await expect(rowFor(upperA).getByTestId('cat-count')).toHaveText('1');
      await expect(rowFor(nameA)).toHaveCount(0);

      // 3. 合并:C(空)并入 A,A 仍 1 条、C 消失
      await rowFor(nameC).getByTestId('cat-merge').click();
      await dialog.getByTestId('cat-merge-target').click();
      await page.getByRole('option', { name: upperA }).click();
      await dialog.getByTestId('cat-merge-confirm').click();
      await page.locator('.cf-ok').click(); // 合并确认框
      await expect(rowFor(nameC)).toHaveCount(0);
      await expect(rowFor(upperA).getByTestId('cat-count')).toHaveText('1');

      // 4. 合并:B(1 条)并入 A,A 变为 2 条、B 消失
      await rowFor(nameB).getByTestId('cat-merge').click();
      await dialog.getByTestId('cat-merge-target').click();
      await page.getByRole('option', { name: upperA }).click();
      await dialog.getByTestId('cat-merge-confirm').click();
      await page.locator('.cf-ok').click();
      await expect(rowFor(nameB)).toHaveCount(0);
      await expect(rowFor(upperA).getByTestId('cat-count')).toHaveText('2');

      // 后端真源计数与界面一致
      const cats = await categoriesOf(request, auth.token);
      const mine = cats.filter((c) => c.name.toLowerCase().includes(tag));
      expect(mine.map((c) => c.name)).toEqual([upperA]);
      expect(mine[0]?.count).toBe(2);
    } finally {
      for (const id of cardIds) await deleteKnowledgeItem(request, auth.token, id);
      // 清理:本标签下残留的分类(A 合并后仍在)
      for (const c of await categoriesOf(request, auth.token).catch(() => [])) {
        if (c.name.toLowerCase().includes(tag)) {
          await request.delete(`${API}/api/knowledge/categories/${c.id}`, {
            headers: { Authorization: `Bearer ${auth.token}` },
          }).catch(() => undefined);
        }
      }
    }
  });

  test('改名撞上已有分类 → 提示用合并,不静默合并', async ({ page, request }) => {
    const auth = await apiLogin(request);
    await seedAuth(page, auth);
    const tag = `s19x${Date.now().toString(36)}`;
    const nameA = `${tag}one`;
    const nameB = `${tag}two`;
    const cardIds: string[] = [];
    try {
      cardIds.push(await createKnowledgeItem(request, auth.token, {
        title: `${tag} card a`, topic: nameA, question: 'q', importance: 3, difficulty: 3,
      }));
      cardIds.push(await createKnowledgeItem(request, auth.token, {
        title: `${tag} card b`, topic: nameB, question: 'q', importance: 3, difficulty: 3,
      }));

      await page.goto('/tech-stack');
      await page.getByTestId('open-category-manager').click();
      const dialog = page.locator('mat-dialog-container');
      await dialog.locator(`[data-testid="cat-row"][data-name="${nameA}"]`)
        .getByTestId('cat-name').click();
      await dialog.getByTestId('cat-rename-input').fill(nameB);
      await dialog.getByTestId('cat-rename-save').click();
      await expect(dialog.getByTestId('cat-error')).toBeVisible();
      // 两行仍在,未被合并
      await expect(dialog.locator(`[data-testid="cat-row"][data-name="${nameA}"]`)).toHaveCount(1);
      await expect(dialog.locator(`[data-testid="cat-row"][data-name="${nameB}"]`)).toHaveCount(1);
    } finally {
      for (const id of cardIds) await deleteKnowledgeItem(request, auth.token, id);
      for (const c of await categoriesOf(request, auth.token).catch(() => [])) {
        if (c.name.toLowerCase().includes(tag)) {
          await request.delete(`${API}/api/knowledge/categories/${c.id}`, {
            headers: { Authorization: `Bearer ${auth.token}` },
          }).catch(() => undefined);
        }
      }
    }
  });
});
