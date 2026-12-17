/**
 * tracker-goal.helpers(票45 §7)单测。
 * 口径源:源码注释 —— 输入用 parseInt 截断,≤0/NaN → null,>100 不在解析层拒绝;
 * clamp 先 round 再钳 [1,100],NaN/0 经 `|| 5` 回落 5。
 */
import { describe, expect, it } from '@jest/globals';
import { clampWeeklyGoal, parseWeeklyGoalInput } from './tracker-goal.helpers';

describe('parseWeeklyGoalInput', () => {
  it('null/undefined → null', () => {
    expect(parseWeeklyGoalInput(null)).toBeNull();
    expect(parseWeeklyGoalInput(undefined)).toBeNull();
  });

  it('parseInt 截断口径', () => {
    expect(parseWeeklyGoalInput('12abc')).toBe(12);
    expect(parseWeeklyGoalInput(' 7 ')).toBe(7);
    expect(parseWeeklyGoalInput('3.9')).toBe(3);
    expect(parseWeeklyGoalInput('1')).toBe(1);
  });

  it('空串/纯空白/非数字 → null', () => {
    expect(parseWeeklyGoalInput('')).toBeNull();
    expect(parseWeeklyGoalInput('   ')).toBeNull();
    expect(parseWeeklyGoalInput('abc')).toBeNull();
  });

  it('≤0(含负数、"0.5" 截断为 0)→ null', () => {
    expect(parseWeeklyGoalInput('0')).toBeNull();
    expect(parseWeeklyGoalInput('-3')).toBeNull();
    expect(parseWeeklyGoalInput('0.5')).toBeNull();
  });

  it('>100 不在解析层拒绝', () => {
    expect(parseWeeklyGoalInput('101')).toBe(101);
    expect(parseWeeklyGoalInput('99999')).toBe(99999);
  });
});

describe('clampWeeklyGoal', () => {
  it('区间内取整', () => {
    expect(clampWeeklyGoal(1)).toBe(1);
    expect(clampWeeklyGoal(10)).toBe(10);
    expect(clampWeeklyGoal(100)).toBe(100);
    expect(clampWeeklyGoal(7.4)).toBe(7);
    expect(clampWeeklyGoal(7.5)).toBe(8);
  });

  it('上界钳到 100', () => {
    expect(clampWeeklyGoal(101)).toBe(100);
    expect(clampWeeklyGoal(1e9)).toBe(100);
  });

  it('NaN 与 round 后为 0 → 默认 5', () => {
    expect(clampWeeklyGoal(NaN)).toBe(5);
    expect(clampWeeklyGoal(0)).toBe(5);
    expect(clampWeeklyGoal(0.4)).toBe(5);
  });

  it('负数钳到下界 1', () => {
    expect(clampWeeklyGoal(-3)).toBe(1);
    expect(clampWeeklyGoal(0.5)).toBe(1);
  });

  it('Infinity 钳到 100,-Infinity 钳到 1', () => {
    expect(clampWeeklyGoal(Infinity)).toBe(100);
    expect(clampWeeklyGoal(-Infinity)).toBe(1);
  });
});
