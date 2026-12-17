/**
 * tracker-preferences.helpers(COD-10a/票14、票82、票73/S16)单测。
 * 口径源:源码注释 —— 脏数据收敛不抛错;ensure 状态机换账号必须重载;
 * 旧每周目标仅认 (0,100] 整数;本地数据状态 none/pending/imported 三态。
 */
import { describe, expect, it } from '@jest/globals';
import {
  hasLegacyGhostingHidden, localDataStatuses, parseLegacyGoal, parseStringArray, shouldEnsureLoad
} from './tracker-preferences.helpers';

describe('parseStringArray', () => {
  it('null / 非法 JSON / 非数组 → []', () => {
    expect(parseStringArray(null)).toEqual([]);
    expect(parseStringArray('')).toEqual([]);
    expect(parseStringArray('{bad')).toEqual([]);
    expect(parseStringArray('{"a":1}')).toEqual([]);
    expect(parseStringArray('"str"')).toEqual([]);
    expect(parseStringArray('null')).toEqual([]);
  });

  it('只保留字符串项,完好条目不丢', () => {
    expect(parseStringArray('["a",1,null,"b",{"x":1},["c"],""]')).toEqual(['a', 'b', '']);
    expect(parseStringArray('[]')).toEqual([]);
  });
});

describe('shouldEnsureLoad', () => {
  it('未登录不触发(无论状态)', () => {
    expect(shouldEnsureLoad('idle', null, null)).toBe(false);
    expect(shouldEnsureLoad('loaded', 'u1', null)).toBe(false);
    expect(shouldEnsureLoad('idle', null, '')).toBe(false);
  });

  it('在飞不重复', () => {
    expect(shouldEnsureLoad('loading', null, 'u1')).toBe(false);
    expect(shouldEnsureLoad('loading', 'u0', 'u1')).toBe(false);
  });

  it('idle 总是发起', () => {
    expect(shouldEnsureLoad('idle', null, 'u1')).toBe(true);
    expect(shouldEnsureLoad('idle', 'u1', 'u1')).toBe(true);
  });

  it('loaded:同一用户不重载,换账号重载', () => {
    expect(shouldEnsureLoad('loaded', 'u1', 'u1')).toBe(false);
    expect(shouldEnsureLoad('loaded', 'u1', 'u2')).toBe(true);
    expect(shouldEnsureLoad('loaded', null, 'u2')).toBe(true);
  });
});

describe('parseLegacyGoal', () => {
  it('null / 非数字 / ≤0 / >100 → null', () => {
    expect(parseLegacyGoal(null)).toBeNull();
    expect(parseLegacyGoal('')).toBeNull();
    expect(parseLegacyGoal('abc')).toBeNull();
    expect(parseLegacyGoal('0')).toBeNull();
    expect(parseLegacyGoal('-1')).toBeNull();
    expect(parseLegacyGoal('101')).toBeNull();
  });

  it('边界 1 与 100 可用;parseInt 截断', () => {
    expect(parseLegacyGoal('1')).toBe(1);
    expect(parseLegacyGoal('100')).toBe(100);
    expect(parseLegacyGoal('12.9')).toBe(12);
    expect(parseLegacyGoal('8x')).toBe(8);
  });
});

describe('hasLegacyGhostingHidden', () => {
  it("只认 '1'", () => {
    expect(hasLegacyGhostingHidden('1')).toBe(true);
    expect(hasLegacyGhostingHidden(null)).toBe(false);
    expect(hasLegacyGhostingHidden('true')).toBe(false);
    expect(hasLegacyGhostingHidden('0')).toBe(false);
  });
});

describe('localDataStatuses', () => {
  const run = (store: Record<string, string>) =>
    localDataStatuses(Object.keys(store), (k) => (k in store ? store[k] : null));
  const asMap = (r: ReturnType<typeof run>) => Object.fromEntries(r.map(s => [s.store, s.state]));

  it('空存储 → 四项全 none,且顺序固定', () => {
    const r = run({});
    expect(r.map(s => s.store)).toEqual(['favorites', 'weeklyGoal', 'ghosting', 'questions']);
    expect(r.every(s => s.state === 'none')).toBe(true);
  });

  it('有旧数据未导入 → pending', () => {
    expect(asMap(run({
      'yi-tracker-favorites': '["q1"]',
      'yi-tracker-weekly-goal': '7',
      'yi.ghostingDismissed': '1',
      'yi-tracker-questions-app1': '["Q?"]'
    }))).toEqual({ favorites: 'pending', weeklyGoal: 'pending', ghosting: 'pending', questions: 'pending' });
  });

  it('有旧数据且已导入 → imported;目标与幽灵共用 yi.trackerPrefsImported', () => {
    expect(asMap(run({
      'yi-tracker-favorites': '["q1"]', 'yi-tracker-favorites-imported': '1',
      'yi-tracker-weekly-goal': '7', 'yi.ghostingDismissed': '1', 'yi.trackerPrefsImported': '1',
      'yi-tracker-questions-app1': '["Q?"]', 'yi-tracker-questions-imported-app1': '1'
    }))).toEqual({ favorites: 'imported', weeklyGoal: 'imported', ghosting: 'imported', questions: 'imported' });
  });

  it('已导入标记但没有旧数据 → none', () => {
    expect(asMap(run({
      'yi-tracker-favorites-imported': '1', 'yi.trackerPrefsImported': '1',
      'yi-tracker-questions-imported-app1': '1'
    }))).toEqual({ favorites: 'none', weeklyGoal: 'none', ghosting: 'none', questions: 'none' });
  });

  it('脏数据视同无旧数据:空收藏数组、非法目标、幽灵非 1、空问题数组', () => {
    expect(asMap(run({
      'yi-tracker-favorites': '[]', 'yi-tracker-weekly-goal': '500',
      'yi.ghostingDismissed': 'yes', 'yi-tracker-questions-app1': '[1,2]'
    }))).toEqual({ favorites: 'none', weeklyGoal: 'none', ghosting: 'none', questions: 'none' });
  });

  it('问题:多个投递只要有一个未导入就 pending;空数组的投递不参与判定', () => {
    expect(asMap(run({
      'yi-tracker-questions-a': '["x"]', 'yi-tracker-questions-imported-a': '1',
      'yi-tracker-questions-b': '["y"]'
    }))['questions']).toBe('pending');
    expect(asMap(run({
      'yi-tracker-questions-a': '["x"]', 'yi-tracker-questions-imported-a': '1',
      'yi-tracker-questions-b': '[]'
    }))['questions']).toBe('imported');
  });

  it('只按传入 keys 枚举问题键', () => {
    const store: Record<string, string> = { 'yi-tracker-questions-a': '["x"]' };
    expect(localDataStatuses([], k => store[k] ?? null)[3].state).toBe('none');
  });
});
