import { expect, test } from '@playwright/test';
import { API, apiLogin } from './helpers';

/**
 * S02(module-review 2026-12)E2E:普通用户(User 角色)可以管理自己的数据与设置。
 *
 * 管理员新建一个仅 User 角色的账号,再以该账号直接走网关:
 *  1. 建一条 Playbook 条目并删除它 → 不是 403(删除为 InterviewsWrite);
 *  2. 建一个 Tech Stack 知识点并删除它 → 不是 403(删除为 KnowledgeWrite);
 *  3. AI 设置写入 PUT /api/ai/settings → 不是 403(settings.write)。
 *     注意:保存前后端会真测凭据,这里用假 key,因此只断言"授权通过"(非 403),
 *     不断言保存成功。
 *  4. 保存自己的练习素材树、建一个练习分类 → 成功(mock.manage;数据按用户隔离)。
 *
 * 断言的是授权结论,不依赖界面;测试账号在隔离库里保留(整栈 down -v 时一并清除)。
 */
test('S02 · User 角色可删除自有条目/知识点并写入 AI 设置(不 403)', async ({ request }) => {
  const admin = await apiLogin(request);
  const adminHeaders = { Authorization: `Bearer ${admin.token}` };

  const stamp = Date.now().toString(36);
  const email = `e2e-s02-${stamp}@your-interview.local`;
  const password = `E2e-S02-${stamp}-Pw1!`;

  const created = await request.post(`${API}/api/admin/users`, {
    headers: adminHeaders,
    data: { email, displayName: `E2E S02 ${stamp}`, password, roles: ['User'] },
  });
  expect(created.status(), `管理员建 User 账号应 201: ${(await created.text()).slice(0, 200)}`).toBe(201);

  const login = await request.post(`${API}/api/auth/login`, {
    data: { email, password, turnstileToken: 'XXXX.DUMMY.TOKEN.XXXX' },
  });
  expect(login.status(), 'User 账号应能登录').toBe(200);
  const token = ((await login.json()) as { tokens: { accessToken: string } }).tokens.accessToken;
  const headers = { Authorization: `Bearer ${token}` };

  // 1. Playbook 条目删除(自有数据)
  const entry = await request.post(`${API}/api/interviews`, {
    headers,
    data: { companyName: `E2eS02Co-${stamp}`, role: 'E2eS02Role' },
  });
  expect(entry.ok(), `建条目应成功: HTTP ${entry.status()}`).toBeTruthy();
  const entryId = ((await entry.json()) as { id: string }).id;
  const delEntry = await request.delete(`${API}/api/interviews/${entryId}`, { headers });
  expect(delEntry.status(), '删除自有条目不应 403').not.toBe(403);
  expect([200, 204]).toContain(delEntry.status());

  // 2. Tech Stack 知识点删除(自有数据)
  const item = await request.post(`${API}/api/knowledge`, {
    headers,
    data: { title: `E2E S02 ${stamp}`, topic: 'E2eS02', question: 'S02 question?', importance: 1, difficulty: 1 },
  });
  expect(item.ok(), `建知识点应成功: HTTP ${item.status()}`).toBeTruthy();
  const itemId = ((await item.json()) as { id: string }).id;
  const delItem = await request.delete(`${API}/api/knowledge/${itemId}`, { headers });
  expect(delItem.status(), '删除自有知识点不应 403').not.toBe(403);
  expect([200, 204]).toContain(delItem.status());

  // 3. AI 设置写入(settings.write);假 key 会在服务端真测后失败,但授权必须先通过
  const ai = await request.put(`${API}/api/ai/settings`, {
    headers,
    data: { protocol: 'openai', apiKey: 'sk-e2e-s02-fake', baseUrl: null, model: 'gpt-e2e', endpoint: null, apiVersion: null, displayName: 'E2E S02' },
  });
  expect(ai.status(), 'AI 设置写入不应 403(settings.write)').not.toBe(403);

  // 4. 自有练习素材与分类
  const materialName = `E2E S02 material ${stamp}`;
  const tree = await request.put(`${API}/api/assessment/materials`, {
    headers,
    data: { nodes: [{ id: crypto.randomUUID(), name: materialName, folder: false, content: 'Own practice text.', sortOrder: 0 }] },
  });
  expect(tree.ok(), `保存自有素材应成功: HTTP ${tree.status()}`).toBeTruthy();
  const saved = await request.get(`${API}/api/assessment/materials`, { headers });
  expect(await saved.text()).toContain(materialName);
  const category = await request.post(`${API}/api/assessment/categories`, {
    headers,
    data: { name: `E2eS02Cat-${stamp}` },
  });
  expect(category.ok(), `建分类应成功: HTTP ${category.status()}`).toBeTruthy();
  const adminTree = await request.get(`${API}/api/assessment/materials`, { headers: adminHeaders });
  expect(await adminTree.text(), '他人看不到这份素材').not.toContain(materialName);
});
