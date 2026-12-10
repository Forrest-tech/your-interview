import { expect, test, type Page, type Request, type Route } from '@playwright/test';

/**
 * module-review 2026-12 · S23 · 模拟面试:诚实评分与口述作答。
 *
 * 后端全部经 page.route 桩住,不依赖活体网关;应用由 Angular 开发服务器提供。
 *   1) 打字作答 → 发音 / 流利度 / 语句完整性显示"—"(未测量,不编造 0)。
 *   2) 口述作答 → Chromium 假麦克风录音 → multipart 上传 → 口述三维显示规则评分结果。
 */

const SESSION = '5a23f000-0000-4000-8000-000000000023';
const QID = '5a23f000-0000-4000-8000-000000000101';

type Scores = Record<string, number | string | null>;

interface QuestionState {
  id: string;
  sequence: number;
  questionText: string;
  state: 'Asked' | 'Answered' | 'Scored';
  version: number;
  answerText: string | null;
  scores: Scores | null;
  issues: unknown[];
}

function sessionBody(q: QuestionState) {
  return {
    id: SESSION,
    title: 'S23 mock',
    mode: 'TopicDrill',
    topic: 'Redis',
    language: 'en',
    status: 'InProgress',
    version: 1,
    targetQuestionCount: 1,
    overallScore: q.scores ? q.scores['overall'] : null,
    averageScores: q.scores,
    questions: [q],
  };
}

/** 桩住 S23 相关的后端调用。返回题目状态与最近一次作答请求的记录。 */
async function stubMockApi(page: Page, opts: { hasKey: boolean; scores: Scores }) {
  const q: QuestionState = {
    id: QID, sequence: 1, questionText: 'Explain cache invalidation.',
    state: 'Asked', version: 1, answerText: null, scores: null, issues: [],
  };
  const answers: Request[] = [];

  await page.route('**/api/ai/speech/settings', (r: Route) =>
    r.fulfill({ json: { hasKey: opts.hasKey, region: 'canadacentral', maskedKey: opts.hasKey ? '****e2e1' : null, endpoint: null } }));
  await page.route(`**/api/assessment/sessions/${SESSION}`, (r: Route) =>
    r.fulfill({ json: sessionBody(q) }));
  await page.route(`**/api/assessment/sessions/${SESSION}/questions/${QID}/answer`, (r: Route) => {
    answers.push(r.request());
    q.state = 'Answered';
    q.version += 1;
    q.answerText = 'transcribed or typed answer';
    return r.fulfill({ status: 204, body: '' });
  });
  await page.route(`**/api/assessment/sessions/${SESSION}/questions/${QID}/score-ai`, (r: Route) => {
    q.state = 'Scored';
    q.scores = opts.scores;
    return r.fulfill({ json: { scored: true } });
  });
  return { q, answers };
}

/** 未签名的占位 JWT(仅供前端守卫读取 exp;后端全部由 page.route 桩住)。 */
function fakeJwt(): string {
  const b64 = (o: unknown) => Buffer.from(JSON.stringify(o)).toString('base64url');
  return `${b64({ alg: 'none', typ: 'JWT' })}.${b64({ sub: 's23-user', exp: 4102444800, email: 's23@example.test' })}.e2e`;
}

const PROFILE = {
  id: 's23-user', email: 's23@example.test', displayName: 'S23 Tester',
  roles: ['user'], permissions: [],
};

async function signIn(page: Page): Promise<void> {
  const token = fakeJwt();
  await page.addInitScript(({ t, profile }: { t: string; profile: unknown }) => {
    localStorage.setItem('yi.accessToken', t);
    localStorage.setItem('yi.refreshToken', 'e2e-s23-refresh');
    localStorage.setItem('yi.user', JSON.stringify(profile));
  }, { t: token, profile: PROFILE });
  // 应用启动时会校验会话:桩住 /me,避免走真实网关。
  await page.route('**/api/auth/me', (r: Route) => r.fulfill({ json: PROFILE }));
  await page.route('**/api/auth/logto/me', (r: Route) => r.fulfill({ json: PROFILE }));
}

// 假麦克风(Chromium):仅供口述用例使用;文件级设置,打字用例不受影响。
test.use({ launchOptions: { args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream'] } });

test.describe('S23 · 模拟面试诚实评分与口述作答', () => {
  test('打字作答:口述三维显示"—"', async ({ page }) => {
    await signIn(page);
    await stubMockApi(page, {
      hasKey: false,
      scores: {
        pronunciation: null, fluency: null, sentenceIntegrity: null,
        structure: 72, technicalDepth: 64, relevance: 80, overall: 72, weakestDimension: '技术深度',
      },
    });

    await page.goto(`/mock/${SESSION}`);
    await page.getByRole('button', { name: /打字|Type|Taper/ }).click();
    await page.locator('textarea').fill('Use a write-through cache and invalidate on write.');
    await page.getByRole('button', { name: /提交|Submit|Soumettre/ }).click();

    // 结果卡:三个口述维度未测量,显示破折号;内容维度显示真实分值。
    const dashes = page.locator('.md-val').filter({ hasText: '—' });
    await expect(dashes).toHaveCount(3);
    await expect(page.locator('.md-val').filter({ hasText: '72' })).toHaveCount(1);
  });

  test('口述作答:假麦克风录音 → multipart 上传 → 口述三维显示分值', async ({ page }) => {
    await signIn(page);
    const { answers } = await stubMockApi(page, {
      hasKey: true,
      scores: {
        pronunciation: 88, fluency: 72, sentenceIntegrity: 80,
        structure: 70, technicalDepth: 60, relevance: 80, overall: 75, weakestDimension: '技术深度',
      },
    });

    await page.goto(`/mock/${SESSION}`);
    // 有语音密钥时默认口述
    await page.getByRole('button', { name: /开始录音|Start recording|Démarrer/ }).click();
    await page.waitForTimeout(1500);
    await page.getByRole('button', { name: /停止并提交|Stop and submit|Arrêter/ }).click();

    await expect.poll(() => answers.length).toBe(1);
    const req = answers[0]!;
    expect(req.method()).toBe('POST');
    expect(req.headers()['content-type'] ?? '').toMatch(/^multipart\/form-data/);

    await expect(page.locator('.md-val').filter({ hasText: '88' })).toHaveCount(1);
    await expect(page.locator('.md-val').filter({ hasText: '—' })).toHaveCount(0);
  });
});
