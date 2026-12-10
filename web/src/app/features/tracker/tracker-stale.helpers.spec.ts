import { describe, expect, it } from '@jest/globals';
import {
  StaleAppLike,
  isGhostingCandidate,
  isStale,
  lastActivityMs,
  parseStaleDaysInput,
} from './tracker-stale.helpers';

/** 票73 / S16:唯一停滞规则的边界与口径(徽标 / 筛选 / 幽灵横幅共用)。 */
const DAY = 86_400_000;
const NOW = Date.UTC(2026, 11, 10, 12, 0, 0);
const daysAgo = (d: number): string => new Date(NOW - d * DAY).toISOString();

function app(over: Partial<StaleAppLike> & { status?: string } = {}): StaleAppLike {
  return { id: 'a1', status: 'Applied', updatedAt: daysAgo(0), lastActivityAt: null, ...over };
}

describe('isStale: 阈值边界', () => {
  it('恰好等于阈值天数不算停滞(严格大于)', () => {
    expect(isStale(app({ updatedAt: daysAgo(14) }), 14, NOW)).toBe(false);
  });

  it('超过阈值 1 毫秒即停滞', () => {
    const justOver = new Date(NOW - 14 * DAY - 1).toISOString();
    expect(isStale(app({ updatedAt: justOver }), 14, NOW)).toBe(true);
  });

  it('阈值 3 天时,4 天前的投递停滞(S16 E2E 的种子口径)', () => {
    expect(isStale(app({ updatedAt: daysAgo(4) }), 3, NOW)).toBe(true);
    expect(isStale(app({ updatedAt: daysAgo(4) }), 5, NOW)).toBe(false);
  });
});

describe('isStale: 状态范围', () => {
  it.each(['Applied', 'Screen', 'Interview'])('活跃阶段 %s 参与判定', (status) => {
    expect(isStale(app({ status, updatedAt: daysAgo(30) }), 14, NOW)).toBe(true);
  });

  it.each(['Saved', 'Offer', 'Accepted', 'Rejected', 'Withdrawn', 'Ghosted', 'Paused'])(
    '非活跃阶段 %s 永不停滞', (status) => {
      expect(isStale(app({ status, updatedAt: daysAgo(90) }), 14, NOW)).toBe(false);
    });
});

describe('isStale: 最近活动时间', () => {
  it('沟通比更新时间新 → 不停滞(以 lastActivityAt 为准)', () => {
    const a = app({ updatedAt: daysAgo(30), lastActivityAt: daysAgo(1) });
    expect(isStale(a, 14, NOW)).toBe(false);
  });

  it('lastActivityAt 缺失时退回 updatedAt', () => {
    expect(lastActivityMs(app({ updatedAt: daysAgo(2), lastActivityAt: null }))).toBe(NOW - 2 * DAY);
    expect(isStale(app({ updatedAt: daysAgo(20), lastActivityAt: undefined }), 14, NOW)).toBe(true);
  });

  it('两个时间都没有 → 不停滞(无法判断不冒充停滞)', () => {
    expect(isStale(app({ updatedAt: null, lastActivityAt: null }), 14, NOW)).toBe(false);
  });

  it('无法解析的时间 → 不停滞', () => {
    expect(isStale(app({ updatedAt: 'not-a-date' }), 14, NOW)).toBe(false);
  });
});

describe('isGhostingCandidate: Applied 子集 + 不再提示', () => {
  it('Applied 且停滞、未忽略 → 命中', () => {
    expect(isGhostingCandidate(app({ updatedAt: daysAgo(15) }), 14, NOW, new Set())).toBe(true);
  });

  it('Screen 停滞也不进幽灵横幅(横幅只看 Applied)', () => {
    expect(isGhostingCandidate(app({ status: 'Screen', updatedAt: daysAgo(15) }), 14, NOW, new Set())).toBe(false);
  });

  it('「不再提示」过的投递不再命中', () => {
    expect(isGhostingCandidate(app({ updatedAt: daysAgo(15) }), 14, NOW, new Set(['a1']))).toBe(false);
  });

  it('阈值变化即时影响命中(同一个 isStale 数)', () => {
    const a = app({ updatedAt: daysAgo(10) });
    expect(isGhostingCandidate(a, 14, NOW, new Set())).toBe(false);
    expect(isGhostingCandidate(a, 7, NOW, new Set())).toBe(true);
  });
});

describe('parseStaleDaysInput: 区间 3–90 的整数', () => {
  it.each<[number, number | null]>([
    [2, null], [3, 3], [14, 14], [90, 90], [91, null], [3.5, null], [NaN, null],
  ])('输入 %p → %p', (raw, expected) => {
    expect(parseStaleDaysInput(raw)).toBe(expected);
  });

  it('字符串输入同样校验;空串与纯空白为 null', () => {
    expect(parseStaleDaysInput(' 7 ')).toBe(7);
    expect(parseStaleDaysInput('')).toBeNull();
    expect(parseStaleDaysInput('abc')).toBeNull();
    expect(parseStaleDaysInput(null)).toBeNull();
  });
});
