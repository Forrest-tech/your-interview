// ============================================================================
//  日历按月的纯函数 —— S14(模块复审 2026-12)
//  网格周一起始、固定 42 格(6 周);范围端点只接受闭区间 yyyy-MM-dd。
//  全部按本地日历日计算,日期只做字符串比较,避免时区把日期挪一天。
// ============================================================================

import { roundDisplayState } from './redesign/v2.helpers';

/** 月历网格格数(6 周 × 7 天)。 */
export const CALENDAR_GRID_DAYS = 42;

/** 本地日历日 yyyy-MM-dd。 */
export function calendarDateKey(d: Date): string {
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, '0');
  const day = String(d.getDate()).padStart(2, '0');
  return `${y}-${m}-${day}`;
}

/** 缓存键 yyyy-MM(按月缓存用)。 */
export function calendarMonthKey(d: Date): string {
  return calendarDateKey(d).slice(0, 7);
}

/** 所在月的第一天(本地零点)。 */
export function startOfCalendarMonth(d: Date): Date {
  return new Date(d.getFullYear(), d.getMonth(), 1);
}

/**
 * 月历可见网格的起止。start 为周一起始的第一格(可能落在上月),
 * from / to 为网格首尾两格的 yyyy-MM-dd(闭区间,跨度恰为 42 天)。
 */
export function calendarGridRange(viewMonth: Date): { start: Date; from: string; to: string } {
  const first = startOfCalendarMonth(viewMonth);
  // JS getDay():周日=0 → 周一起始时周一=0
  const lead = (first.getDay() + 6) % 7;
  const start = new Date(first.getFullYear(), first.getMonth(), 1 - lead);
  const last = new Date(start.getFullYear(), start.getMonth(), start.getDate() + CALENDAR_GRID_DAYS - 1);
  return { start, from: calendarDateKey(start), to: calendarDateKey(last) };
}

/**
 * 过去轮次(含待填结果)与已有结果的轮次在日历格上的结果标签键。
 * 状态沿用 S12 roundDisplayState:awaitingResult → 待填结果;done → 对应结果枚举文案;
 * 其余(未来、今天、无日期)不显示结果标签。
 */
export function calendarOutcomeKey(
  round: { scheduledDate?: string | null; outcome?: string | null },
  today: string
): string | null {
  const state = roundDisplayState(round, today);
  if (state === 'awaitingResult') return 'pb.v2.state.awaiting';
  if (state === 'done' && round.outcome) return `pb.roundOutcome.${round.outcome}`;
  return null;
}
