/**
 * S14(模块复审 2026-12)日历按月纯函数:周一起始、42 格、月初月末边界,
 * 以及过去轮次的结果标签映射(沿用 S12 roundDisplayState)。
 */
import { describe, expect, it } from '@jest/globals';
import {
  CALENDAR_GRID_DAYS,
  calendarDateKey,
  calendarGridRange,
  calendarMonthKey,
  calendarOutcomeKey
} from './playbook-calendar.helpers';

const DAY_MS = 24 * 3600 * 1000;

/** 两个 yyyy-MM-dd 之间的闭区间天数(含首尾)。 */
function inclusiveDays(from: string, to: string): number {
  const a = Date.UTC(+from.slice(0, 4), +from.slice(5, 7) - 1, +from.slice(8, 10));
  const b = Date.UTC(+to.slice(0, 4), +to.slice(5, 7) - 1, +to.slice(8, 10));
  return Math.round((b - a) / DAY_MS) + 1;
}

describe('calendarGridRange:周一起始的 42 格网格', () => {
  it('网格恒为 42 格', () => {
    expect(CALENDAR_GRID_DAYS).toBe(42);
  });

  it('1 号是周二(2026-12):网格从上月周一 11-30 起', () => {
    const r = calendarGridRange(new Date(2026, 11, 1));
    expect(r.from).toBe('2026-11-30');
    expect(r.to).toBe('2027-01-10');
    expect(inclusiveDays(r.from, r.to)).toBe(42);
  });

  it('1 号恰是周一(2027-02):网格从 2 月 1 日起,不回溯', () => {
    const r = calendarGridRange(new Date(2027, 1, 1));
    expect(r.from).toBe('2027-02-01');
    expect(r.to).toBe('2027-03-14');
  });

  it('1 号是周日(2024-12):周一起始需回溯 6 天到 11-25', () => {
    const r = calendarGridRange(new Date(2024, 11, 1));
    expect(r.from).toBe('2024-11-25');
    expect(r.to).toBe('2025-01-05');
  });

  it('闰年 2 月(2028-02,1 号周二)网格跨 1 月末', () => {
    const r = calendarGridRange(new Date(2028, 1, 15));
    expect(r.from).toBe('2028-01-31');
    expect(inclusiveDays(r.from, r.to)).toBe(42);
  });

  it('网格起点恒为周一', () => {
    for (let m = 0; m < 12; m++) {
      const r = calendarGridRange(new Date(2026, m, 1));
      expect(r.start.getDay()).toBe(1);
    }
  });

  it('网格必然覆盖整个所在月', () => {
    for (let m = 0; m < 12; m++) {
      const month = new Date(2026, m, 1);
      const last = new Date(2026, m + 1, 0);
      const r = calendarGridRange(month);
      expect(r.from <= calendarDateKey(month)).toBe(true);
      expect(r.to >= calendarDateKey(last)).toBe(true);
    }
  });

  it('同一月内任一日期取到的网格相同', () => {
    expect(calendarGridRange(new Date(2026, 4, 1))).toEqual(calendarGridRange(new Date(2026, 4, 31)));
  });
});

describe('calendarMonthKey / calendarDateKey', () => {
  it('月份键 yyyy-MM,日期键 yyyy-MM-dd(本地日历日,不偏移)', () => {
    expect(calendarMonthKey(new Date(2026, 0, 31))).toBe('2026-01');
    expect(calendarDateKey(new Date(2026, 0, 5))).toBe('2026-01-05');
  });
});

describe('calendarOutcomeKey:过去轮次的结果标签', () => {
  const today = '2026-12-10';

  it('过去日期且无结果 → 待填结果', () => {
    expect(calendarOutcomeKey({ scheduledDate: '2026-11-20', outcome: 'Pending' }, today))
      .toBe('pb.v2.state.awaiting');
  });

  it('过去日期已有结果 → 对应结果文案', () => {
    expect(calendarOutcomeKey({ scheduledDate: '2026-11-20', outcome: 'Passed' }, today))
      .toBe('pb.roundOutcome.Passed');
    expect(calendarOutcomeKey({ scheduledDate: '2026-11-20', outcome: 'Rejected' }, today))
      .toBe('pb.roundOutcome.Rejected');
  });

  it('未来或今天的待定轮次不显示标签', () => {
    expect(calendarOutcomeKey({ scheduledDate: '2026-12-10', outcome: 'Pending' }, today)).toBeNull();
    expect(calendarOutcomeKey({ scheduledDate: '2026-12-20', outcome: 'Pending' }, today)).toBeNull();
  });

  it('无日期轮次不显示标签', () => {
    expect(calendarOutcomeKey({ scheduledDate: null, outcome: 'Pending' }, today)).toBeNull();
  });
});
