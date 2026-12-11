/**
 * 票64 ARC-08c 首批 spec —— v2.helpers:entryResultOutcome 展示映射。
 *
 * 口径源:v2.helpers.ts 源码注释与 switch 本体(票05 ARC-14 起结果判读收归
 * 后端单一事实源,前端只做「枚举 → 分组」展示映射)——后端 outcome 值域为
 * SharedContracts InterviewOutcome 枚举名:Pending / Passed / Rejected /
 * Ghosted / Cancelled / NoShow。枚举全值逐个断言,加 null/undefined/未知值。
 * 分组口径:终局枚举 -> Completed 三态;Pending / 无 outcome -> null(In Progress)。
 * 特征测试锁现状,不改被测函数行为。
 */
import { describe, expect, it } from '@jest/globals';
import { entryResultOutcome, extractMeetingLink, formatEnteredDate, formatInterviewHeadTime, formatSourceTag, isPrepInputPurpose, latestPrepInputAsset, PREP_INPUT_EXPERIENCES, PREP_INPUT_RESUME, prepInputPurposeOf, resolveActionDoneState, resolveRoundNodeStatus, resolveScoreJd, roundDisplayNo, roundDisplayState, scoreTierKey, shortEmailTitle, todayInTimeZone } from './v2.helpers';

describe('entryResultOutcome(枚举全值,源码 switch 逐值)', () => {
  // [枚举-终局] Rejected -> rejected
  it('Rejected -> rejected', () => {
    expect(entryResultOutcome('Rejected')).toBe('rejected');
  });
  // [枚举-终局] Passed -> positive
  it('Passed -> positive', () => {
    expect(entryResultOutcome('Passed')).toBe('positive');
  });
  // [枚举-终局] Ghosted -> closed
  it('Ghosted -> closed', () => {
    expect(entryResultOutcome('Ghosted')).toBe('closed');
  });
  // [枚举-终局] Cancelled -> closed
  it('Cancelled -> closed', () => {
    expect(entryResultOutcome('Cancelled')).toBe('closed');
  });
  // [枚举-终局] NoShow -> closed
  it('NoShow -> closed', () => {
    expect(entryResultOutcome('NoShow')).toBe('closed');
  });
  // [枚举-进行中] Pending -> null(In Progress,default 分支)
  it('Pending -> null (in progress)', () => {
    expect(entryResultOutcome('Pending')).toBeNull();
  });
});

describe('entryResultOutcome(null/未知值,boundary)', () => {
  // [boundary-null] 入参签名即含 null -> null
  it('null -> null', () => {
    expect(entryResultOutcome(null)).toBeNull();
  });
  // [boundary-null] undefined -> null
  it('undefined -> null', () => {
    expect(entryResultOutcome(undefined)).toBeNull();
  });
  // [boundary-空] 空串是未知值 -> null
  it('empty string -> null', () => {
    expect(entryResultOutcome('')).toBeNull();
  });
  // [boundary-未知值] 任意未知枚举名 -> null
  it('unknown enum name -> null', () => {
    expect(entryResultOutcome('Offer')).toBeNull();
  });
  // [boundary-大小写敏感] switch 精确匹配:小写变体不命中 -> null(特征锁定;
  // 后端只发枚举原名,前端不做宽容匹配——票05 单一事实源口径)
  it('lowercase variant -> null (case-sensitive, locked)', () => {
    expect(entryResultOutcome('passed')).toBeNull();
    expect(entryResultOutcome('REJECTED')).toBeNull();
  });
  // [boundary-空白] 带首尾空格不 trim -> null(特征锁定,精确匹配口径同上)
  it('padded value -> null (no trim, locked)', () => {
    expect(entryResultOutcome(' Passed ')).toBeNull();
  });
  // [boundary-自由文本] 旧 result 自由文本(如「未通过」)不是入参域 -> null;
  // 前端不许再对 result 原文做关键词判读(源码头注,票05 口径)
  it('free-text result is not interpreted -> null', () => {
    expect(entryResultOutcome('未通过')).toBeNull();
    expect(entryResultOutcome('Rejected by email')).toBeNull();
  });
  // [boundary-Unicode/超长] 超长未知串 -> null,不抛
  it('very long unknown string -> null', () => {
    expect(entryResultOutcome('X'.repeat(10000))).toBeNull();
  });
  // [boundary-0与负数/日期/文件类] 不适用:入参为枚举名字符串,无数值/日期/文件语义
});

describe('resolveActionDoneState(票116 F-H1:toggle 失败后 checkbox 呈现值)', () => {
  const rows = [
    { id: 'a1', isDone: true },
    { id: 'a2', isDone: false },
  ];
  // [回归-F-H1 主形态] 点前 isDone=true、PATCH 失败、回读仍 true -> 呈现 true
  // (改前缺陷:DOM 残留点击翻转后的 false,与标签 done 类/服务端打架)
  it('failed toggle re-read true -> true (regression F-H1)', () => {
    expect(resolveActionDoneState(rows, 'a1', true)).toBe(true);
  });
  // [回归-反向] 点前 false、失败、回读仍 false -> 呈现 false
  it('failed toggle re-read false -> false', () => {
    expect(resolveActionDoneState(rows, 'a2', false)).toBe(false);
  });
  // [服务端真值优先] 回读值与点前回落值不同(如并发已变更) -> 以回读为准
  it('re-read wins over fallback when they differ', () => {
    expect(resolveActionDoneState(rows, 'a1', false)).toBe(true);
    expect(resolveActionDoneState(rows, 'a2', true)).toBe(false);
  });
  // [boundary-缺行] 回读列表无此行 -> 回落点前真值(两向)
  it('missing row -> fallback', () => {
    expect(resolveActionDoneState(rows, 'nope', true)).toBe(true);
    expect(resolveActionDoneState(rows, 'nope', false)).toBe(false);
  });
  // [boundary-空/null] 回读为空数组/null/undefined -> 回落,不抛
  it('empty or null actions -> fallback', () => {
    expect(resolveActionDoneState([], 'a1', true)).toBe(true);
    expect(resolveActionDoneState(null, 'a1', false)).toBe(false);
    expect(resolveActionDoneState(undefined, 'a1', true)).toBe(true);
  });
});

/**
 * 票159 备考输入 purpose 规则。
 * 口径源:v2.helpers.ts 的 PREP_INPUT_* 常量与 latestPrepInputAsset —— 同轮同 purpose
 * 取 uploadedAt 最新一份；不同轮、不同 purpose、非备考输入资产一律不入选；删除最新
 * 一份后次新一份即晋升（本函数只取现存最新，晋升是同一规则的自然结果）。
 */
const asset = (id: string, roundId: string | null, uploadedAt: string, purpose?: string) => ({
  id, roundId, uploadedAt, metaJson: purpose ? JSON.stringify({ purpose }) : null,
});

describe('票159 purpose 标签', () => {
  it('类型 -> purpose 映射', () => {
    expect(prepInputPurposeOf('experiences')).toBe(PREP_INPUT_EXPERIENCES);
    expect(prepInputPurposeOf('resume')).toBe(PREP_INPUT_RESUME);
  });
  it('isPrepInputPurpose 只认两个值', () => {
    expect(isPrepInputPurpose(PREP_INPUT_EXPERIENCES)).toBe(true);
    expect(isPrepInputPurpose(PREP_INPUT_RESUME)).toBe(true);
    expect(isPrepInputPurpose('note')).toBe(false);
    expect(isPrepInputPurpose(null)).toBe(false);
    expect(isPrepInputPurpose(undefined)).toBe(false);
  });
});

describe('票159 latestPrepInputAsset(最新一份为准)', () => {
  const a1 = asset('a1', 'r1', '2026-10-20T10:00:00', PREP_INPUT_EXPERIENCES);
  const a2 = asset('a2', 'r1', '2026-10-24T09:00:00', PREP_INPUT_EXPERIENCES);
  const a3 = asset('a3', 'r2', '2026-10-25T09:00:00', PREP_INPUT_EXPERIENCES);
  const a4 = asset('a4', 'r1', '2026-10-25T09:00:00', PREP_INPUT_RESUME);
  const a5 = asset('a5', 'r1', '2026-10-25T09:00:00');
  it('同轮同 purpose 取最新一份', () => {
    expect(latestPrepInputAsset([a1, a2], 'r1', PREP_INPUT_EXPERIENCES)?.id).toBe('a2');
  });
  it('不同轮不入选（即使更新）', () => {
    expect(latestPrepInputAsset([a1, a2, a3], 'r1', PREP_INPUT_EXPERIENCES)?.id).toBe('a2');
  });
  it('不同 purpose 不入选', () => {
    expect(latestPrepInputAsset([a1, a2, a4], 'r1', PREP_INPUT_RESUME)?.id).toBe('a4');
    expect(latestPrepInputAsset([a4], 'r1', PREP_INPUT_EXPERIENCES)).toBeNull();
  });
  it('无 purpose 的 Notes 不入选', () => {
    expect(latestPrepInputAsset([a5], 'r1', PREP_INPUT_EXPERIENCES)).toBeNull();
  });
  it('删除最新一份后次新一份晋升', () => {
    expect(latestPrepInputAsset([a1], 'r1', PREP_INPUT_EXPERIENCES)?.id).toBe('a1');
  });
  it('空/缺失输入 -> null', () => {
    expect(latestPrepInputAsset([], 'r1', PREP_INPUT_EXPERIENCES)).toBeNull();
    expect(latestPrepInputAsset(null, 'r1', PREP_INPUT_EXPERIENCES)).toBeNull();
  });
});

/**
 * 票 173 —— resolveScoreJd 回落链 + scoreTierKey 阈值。
 * 回落链:投递 jdText → 投递 jdSummary → 条目 jdText → 条目 jdSummary;
 * 前两项与 Tracker recomputeMatch 逐字一致,后两项是本票新增的回落。
 * 档位阈值与 Tracker matchTierLabel 逐字一致:>=70 强,>=50 一般,否则弱。
 */
describe('resolveScoreJd(票 173 回落链)', () => {
  it('投递 jdText 优先(即使条目 JD 也存在)', () => {
    expect(resolveScoreJd({ jdText: 'app full', jdSummary: 'app sum' }, { jdText: 'entry full', jdSummary: 'entry sum' })).toBe('app full');
  });
  it('投递 jdText 为空时回落投递 jdSummary', () => {
    expect(resolveScoreJd({ jdText: '  ', jdSummary: 'app sum' }, { jdText: 'entry full' })).toBe('app sum');
  });
  it('投递 JD 全空时回落条目 jdText', () => {
    expect(resolveScoreJd({ jdText: null, jdSummary: '' }, { jdText: 'entry full', jdSummary: 'entry sum' })).toBe('entry full');
  });
  it('条目 jdText 为空时回落条目 jdSummary', () => {
    expect(resolveScoreJd(null, { jdText: '', jdSummary: 'entry sum' })).toBe('entry sum');
  });
  it('投递未关联(application null)时条目 JD 仍可用', () => {
    expect(resolveScoreJd(null, { jdText: 'entry full' })).toBe('entry full');
  });
  it('条目 JD 含 HTML 时按展示口径剥离', () => {
    expect(resolveScoreJd(null, { jdText: '<p>entry full</p>' })).toBe('entry full');
  });
  it('两侧全空 -> 空串(调用方按无分处理,不编造)', () => {
    expect(resolveScoreJd(null, null)).toBe('');
    expect(resolveScoreJd({ jdText: '', jdSummary: '' }, { jdText: '', jdSummary: '' })).toBe('');
  });
});

describe('formatEnteredDate(票 186 进入 Active 日期,时区感知)', () => {
  // 2026-10-26T03:30Z = 10 月 25 日 23:30 EDT:账号时区必须出本地日期 10 月 25 日,
  // 绝不能是 UTC 的次日 10 月 26 日(Simplify 式 UTC 日期 bug 的同类)。
  it('EDT 晚上 23:30 的 ISO 串格式化为本地日期(不是 UTC 次日)', () => {
    expect(formatEnteredDate('2026-10-26T03:30:00.000Z', 'America/Toronto', 'en')).toBe('Oct 25, 2026');
  });
  it('只含日期,不含时间', () => {
    expect(formatEnteredDate('2026-10-26T03:30:00.000Z', 'America/Toronto', 'en')).not.toContain(':');
  });
  it('非法 ISO 不抛错', () => {
    expect(() => formatEnteredDate('not-a-date', 'America/Toronto', 'en')).not.toThrow();
  });
  it('非法时区不抛错(回落浏览器本地日期)', () => {
    expect(() => formatEnteredDate('2026-10-26T03:30:00.000Z', 'Mars/Olympus', 'en')).not.toThrow();
  });
});

describe('scoreTierKey(票 173 档位阈值)', () => {
  it('>=70 强匹配', () => {
    expect(scoreTierKey(100)).toBe('tracker.dStrongMatch');
    expect(scoreTierKey(70)).toBe('tracker.dStrongMatch');
  });
  it('50-69 一般匹配', () => {
    expect(scoreTierKey(69)).toBe('tracker.dMedMatch');
    expect(scoreTierKey(50)).toBe('tracker.dMedMatch');
  });
  it('<50 弱匹配', () => {
    expect(scoreTierKey(49)).toBe('tracker.dWeakMatch');
    expect(scoreTierKey(0)).toBe('tracker.dWeakMatch');
  });
});

/**
 * 票 183:resolveRoundNodeStatus 六档 + 四个边界(定稿 §4.2 映射表逐条)。
 * today 固定 2026-10-26(本地日初);日期字串用本地午夜写法,避免
 * 日期-only 字串按 UTC 解析在非 UTC 时区 偏移 一天的干扰,测的是日粒度规则本身。
 */
describe('resolveRoundNodeStatus(票 183 六档状态映射)', () => {
  const TODAY = new Date(2026, 9, 26);
  const PAST = '2020-01-01';
  const FUTURE = '2099-01-01';
  const TODAY_LOCAL = '2026-10-26T00:00:00';

  // [终态优先] Passed / Failed / Cancelled 不受日期影响
  it('Passed + 过去日期 -> passed(终态优先,不翻回 Completed)', () => {
    expect(resolveRoundNodeStatus('Passed', PAST, TODAY)).toBe('passed');
  });
  it('Passed + 未来日期/无日期 -> passed', () => {
    expect(resolveRoundNodeStatus('Passed', FUTURE, TODAY)).toBe('passed');
    expect(resolveRoundNodeStatus('Passed', undefined, TODAY)).toBe('passed');
  });
  it('Failed + 未来日期 -> failed(终态优先)', () => {
    expect(resolveRoundNodeStatus('Failed', FUTURE, TODAY)).toBe('failed');
    expect(resolveRoundNodeStatus('Failed', undefined, TODAY)).toBe('failed');
  });
  it('Rejected + 未来日期/无日期 -> failed(票216:入库值 Rejected 即 Failed 别名)', () => {
    expect(resolveRoundNodeStatus('Rejected', FUTURE, TODAY)).toBe('failed');
    expect(resolveRoundNodeStatus('Rejected', undefined, TODAY)).toBe('failed');
  });
  it('Cancelled + 未来/过去日期 -> cancelled(终态优先)', () => {
    expect(resolveRoundNodeStatus('Cancelled', FUTURE, TODAY)).toBe('cancelled');
    expect(resolveRoundNodeStatus('Cancelled', PAST, TODAY)).toBe('cancelled');
  });

  // [非终态看日期] Pending + 未来/今天 -> scheduled,过去 -> completed
  it('Pending + 未来日期 -> scheduled', () => {
    expect(resolveRoundNodeStatus('Pending', FUTURE, TODAY)).toBe('scheduled');
  });
  it('Pending + 今天 -> scheduled(今天算未进行)', () => {
    expect(resolveRoundNodeStatus('Pending', TODAY_LOCAL, TODAY)).toBe('scheduled');
  });
  it('Pending + 过去日期 -> completed', () => {
    expect(resolveRoundNodeStatus('Pending', PAST, TODAY)).toBe('completed');
  });

  // [边界] 空 outcome / 未知 outcome 统一走日期分支,不单开分支
  it('空 outcome -> 按日期走(未来 scheduled,过去 completed)', () => {
    expect(resolveRoundNodeStatus('', FUTURE, TODAY)).toBe('scheduled');
    expect(resolveRoundNodeStatus('', PAST, TODAY)).toBe('completed');
  });
  it('未知 outcome -> 按日期走(未来 scheduled,过去 completed)', () => {
    expect(resolveRoundNodeStatus('WeirdValue', FUTURE, TODAY)).toBe('scheduled');
    expect(resolveRoundNodeStatus('WeirdValue', PAST, TODAY)).toBe('completed');
  });

  // [边界] 无日期 / 不可解析日期 -> unscheduled(不抛错)
  it('Pending + 无日期 -> unscheduled', () => {
    expect(resolveRoundNodeStatus('Pending', undefined, TODAY)).toBe('unscheduled');
  });
  it('Pending + 不可解析日期 -> unscheduled', () => {
    expect(resolveRoundNodeStatus('Pending', 'not-a-date', TODAY)).toBe('unscheduled');
    expect(resolveRoundNodeStatus('Pending', '', TODAY)).toBe('unscheduled');
  });
  it('空 outcome + 无日期 -> unscheduled', () => {
    expect(resolveRoundNodeStatus('', undefined, TODAY)).toBe('unscheduled');
  });
});

describe('票210 shortEmailTitle(提炼短标题)', () => {
  it('原主题全文 -> 提炼短标题', () => {
    expect(shortEmailTitle('1st round of technical interview for Full Stack Developer position at Corpany. (2)'))
      .toBe('Technical interview — Full Stack Developer at Corpany');
  });
  it('2nd round 前缀 + 计数后缀一并去掉', () => {
    expect(shortEmailTitle('2nd round of interview for Designer at X (3)'))
      .toBe('Interview — Designer at X');
  });
  it('无 for 结构 -> 只去后缀与首字母大写', () => {
    expect(shortEmailTitle('Interview invitation')).toBe('Interview invitation');
  });
  it('空值 -> 空串', () => {
    expect(shortEmailTitle('')).toBe('');
    expect(shortEmailTitle(null)).toBe('');
    expect(shortEmailTitle(undefined)).toBe('');
  });
});

describe('票210 formatInterviewHeadTime(收起态右上时间)', () => {
  it('yyyy-MM-dd HH:mm -> Oct 1 · 13:00', () => {
    expect(formatInterviewHeadTime('2026-10-01 13:00')).toBe('Oct 1 · 13:00');
  });
  it('ISO 串同样解析', () => {
    expect(formatInterviewHeadTime('2026-10-01T09:05:00')).toBe('Oct 1 · 09:05');
  });
  it('空值 -> 空串，非法值 -> 回落原文', () => {
    expect(formatInterviewHeadTime('')).toBe('');
    expect(formatInterviewHeadTime(null)).toBe('');
    expect(formatInterviewHeadTime('garbage')).toBe('garbage');
    expect(formatInterviewHeadTime('2026-13-01 13:00')).toBe('2026-13-01 13:00');
  });
});

describe('票215 extractMeetingLink(取第一个会议链接，夹具全合成)', () => {
  it('Teams 链接 + 句末句点 -> 去句点返回链接', () => {
    expect(extractMeetingLink('Join here: https://teams.microsoft.com/l/meetup-join/test-meeting.'))
      .toBe('https://teams.microsoft.com/l/meetup-join/test-meeting');
  });
  it('Zoom 与 Meet 链接各取其一', () => {
    expect(extractMeetingLink('Link: https://zoom.us/j/123456789'))
      .toBe('https://zoom.us/j/123456789');
    expect(extractMeetingLink('Link: https://meet.google.com/abc-defg-hij'))
      .toBe('https://meet.google.com/abc-defg-hij');
  });
  it('先出现非会议链接、后出现会议链接 -> 取第一个会议链接', () => {
    expect(extractMeetingLink('See https://example.com/jobs/1 and join https://teams.live.com/meet/test'))
      .toBe('https://teams.live.com/meet/test');
  });
  it('子域名 Zoom 链接照认、括号包裹的链接去右括号', () => {
    expect(extractMeetingLink('Join (https://company.zoom.us/j/987654321)'))
      .toBe('https://company.zoom.us/j/987654321');
  });
  it('只有非会议链接或空值 -> null', () => {
    expect(extractMeetingLink('See https://example.com/jobs/1')).toBeNull();
    expect(extractMeetingLink('no links here')).toBeNull();
    expect(extractMeetingLink('')).toBeNull();
    expect(extractMeetingLink(null)).toBeNull();
    expect(extractMeetingLink(undefined)).toBeNull();
  });
});

// ── S12(模块复审 2026-12):轮次展示状态 / 来源标签 / 账号时区今天 ─────────
describe('roundDisplayState(S12 轮次展示状态)', () => {
  const TODAY = '2026-12-10';

  it('无日期 → dateTbd(无论结果)', () => {
    expect(roundDisplayState({ scheduledDate: null, outcome: 'Pending' }, TODAY)).toBe('dateTbd');
    expect(roundDisplayState({ scheduledDate: undefined, outcome: 'Pending' }, TODAY)).toBe('dateTbd');
    expect(roundDisplayState({ scheduledDate: '', outcome: 'Passed' }, TODAY)).toBe('dateTbd');
    expect(roundDisplayState({ scheduledDate: 'not-a-date', outcome: 'Pending' }, TODAY)).toBe('dateTbd');
  });

  it('过去日期 + Pending → awaitingResult', () => {
    expect(roundDisplayState({ scheduledDate: '2026-12-09', outcome: 'Pending' }, TODAY)).toBe('awaitingResult');
    expect(roundDisplayState({ scheduledDate: '2025-01-01', outcome: 'Pending' }, TODAY)).toBe('awaitingResult');
  });

  it('过去日期 + 空结果值视为 Pending → awaitingResult', () => {
    expect(roundDisplayState({ scheduledDate: '2026-12-09', outcome: null }, TODAY)).toBe('awaitingResult');
    expect(roundDisplayState({ scheduledDate: '2026-12-09', outcome: '' }, TODAY)).toBe('awaitingResult');
  });

  it('今天 + Pending → today', () => {
    expect(roundDisplayState({ scheduledDate: '2026-12-10', outcome: 'Pending' }, TODAY)).toBe('today');
  });

  it('未来日期 + Pending → upcoming', () => {
    expect(roundDisplayState({ scheduledDate: '2026-12-11', outcome: 'Pending' }, TODAY)).toBe('upcoming');
  });

  it('任何日期 + 已有结果 → done(过去、今天、未来各一例)', () => {
    for (const d of ['2026-12-09', '2026-12-10', '2026-12-11']) {
      for (const o of ['Passed', 'Rejected', 'Cancelled', 'NoShow', 'Ghosted']) {
        expect(roundDisplayState({ scheduledDate: d, outcome: o }, TODAY)).toBe('done');
      }
    }
  });

  it('日期带时间部分时只看日期段', () => {
    expect(roundDisplayState({ scheduledDate: '2026-12-10T23:30:00', outcome: 'Pending' }, TODAY)).toBe('today');
    expect(roundDisplayState({ scheduledDate: '2026-12-09T08:00:00', outcome: 'Pending' }, TODAY)).toBe('awaitingResult');
  });
});

describe('todayInTimeZone(S12 账号时区今天)', () => {
  // 2026-12-10 03:00 UTC = 2026-12-09 22:00 America/Toronto(EST)
  const NOW = new Date('2026-12-10T03:00:00Z');

  it('按账号时区取日期(跨 UTC 午夜的一侧)', () => {
    expect(todayInTimeZone('America/Toronto', NOW)).toBe('2026-12-09');
    expect(todayInTimeZone('UTC', NOW)).toBe('2026-12-10');
    expect(todayInTimeZone('Asia/Shanghai', NOW)).toBe('2026-12-10');
  });

  it('时区缺失或非法回落本地日期,不抛错', () => {
    const local = `${NOW.getFullYear()}-${String(NOW.getMonth() + 1).padStart(2, '0')}-${String(NOW.getDate()).padStart(2, '0')}`;
    expect(todayInTimeZone(null, NOW)).toBe(local);
    expect(todayInTimeZone(undefined, NOW)).toBe(local);
    expect(todayInTimeZone('Not/AZone', NOW)).toBe(local);
  });
});

describe('formatSourceTag(S12 来源标签,只拼非空片段)', () => {
  it('全部齐全 → 公司 · Round N · 阶段 · 日期', () => {
    expect(formatSourceTag({ company: 'Acme', roundNo: 2, stage: 'Technical', date: '2026-12-01' }))
      .toBe('Acme · Round 2 · Technical · 2026-12-01');
  });

  it('缺日期 → 不产生尾随 " · "', () => {
    const tag = formatSourceTag({ company: 'Acme', roundNo: 1, stage: 'Screen', date: null });
    expect(tag).toBe('Acme · Round 1 · Screen');
    expect(tag.endsWith(' · ')).toBe(false);
  });

  it('缺阶段与日期 → 只剩公司与轮次', () => {
    expect(formatSourceTag({ company: 'Acme', roundNo: 3 })).toBe('Acme · Round 3');
  });

  it('缺公司 → 不产生前导 " · "', () => {
    expect(formatSourceTag({ company: '', roundNo: 1, stage: 'Final' })).toBe('Round 1 · Final');
    expect(formatSourceTag({ company: null, roundNo: 1 })).toBe('Round 1');
  });

  it('轮次号非正或缺失 → 省略 Round 片段', () => {
    expect(formatSourceTag({ company: 'Acme', roundNo: 0, stage: 'Screen' })).toBe('Acme · Screen');
    expect(formatSourceTag({ company: 'Acme', roundNo: null, stage: 'Screen' })).toBe('Acme · Screen');
    expect(formatSourceTag({ company: 'Acme', roundNo: undefined })).toBe('Acme');
    expect(formatSourceTag({ company: 'Acme', roundNo: Number.NaN })).toBe('Acme');
  });

  it('空白片段视为缺失', () => {
    expect(formatSourceTag({ company: '  ', roundNo: 1, stage: ' ', date: '\t' })).toBe('Round 1');
  });

  it('全部为空 → 空串', () => {
    expect(formatSourceTag({})).toBe('');
    expect(formatSourceTag({ company: null, roundNo: null, stage: null, date: null })).toBe('');
  });

  it('任何组合都不以 " · " 结尾或开头', () => {
    const cos = [undefined, null, '', 'Acme'];
    const nos = [undefined, null, 0, 1];
    const sts = [undefined, null, '', 'Screen'];
    const dts = [undefined, null, '', '2026-12-01'];
    for (const company of cos) for (const roundNo of nos) for (const stage of sts) for (const date of dts) {
      const tag = formatSourceTag({ company, roundNo, stage, date });
      expect(tag.startsWith(' · ')).toBe(false);
      expect(tag.endsWith(' · ')).toBe(false);
      expect(tag.endsWith('·')).toBe(false);
    }
  });
});

describe('roundDisplayNo(S12 展示编号,混合有日期与无日期轮次)', () => {
  const rounds = [
    { id: 'a', order: 1, scheduledDate: '2026-12-05' },
    { id: 'b', order: 2, scheduledDate: null },
    { id: 'c', order: 3, scheduledDate: '2026-12-01' },
    { id: 'd', order: 4, scheduledDate: null },
  ];

  it('有日期按日期升序排前,无日期排后按 order', () => {
    expect(roundDisplayNo(rounds, rounds[2])).toBe(1); // 2026-12-01
    expect(roundDisplayNo(rounds, rounds[0])).toBe(2); // 2026-12-05
    expect(roundDisplayNo(rounds, rounds[1])).toBe(3); // 无日期,order 2
    expect(roundDisplayNo(rounds, rounds[3])).toBe(4); // 无日期,order 4
  });

  it('不在列表中的轮次回落存储 order', () => {
    expect(roundDisplayNo(rounds, { id: 'zz', order: 9 })).toBe(9);
  });
});
