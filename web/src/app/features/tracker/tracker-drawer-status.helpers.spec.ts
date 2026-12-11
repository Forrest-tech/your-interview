import { describe, expect, it } from '@jest/globals';
import type { ApplicationStatus } from '../../core/models/api.models';
import { DRAWER_STATUS_OPTIONS, drawerSelectedOption } from './tracker-form.helpers';

/** 与后端 ApplicationStatus 枚举一一对应;新增状态时此处编译期即报错。 */
const ALL_STATUSES: Record<ApplicationStatus, true> = {
  Saved: true, Applied: true, Screen: true, Interview: true, Offer: true,
  Accepted: true, Rejected: true, Ghosted: true, Paused: true, Withdrawn: true,
};
const STATUSES = Object.keys(ALL_STATUSES) as ApplicationStatus[];

describe('抽屉状态下拉: 可选项', () => {
  it('提供全部 10 个状态,无重复', () => {
    expect(new Set(DRAWER_STATUS_OPTIONS).size).toBe(DRAWER_STATUS_OPTIONS.length);
    expect([...DRAWER_STATUS_OPTIONS].sort()).toEqual([...STATUSES].sort());
  });

  it.each(STATUSES)('状态 %s 出现在下拉中', (status) => {
    expect(DRAWER_STATUS_OPTIONS).toContain(status);
  });
});

describe('抽屉状态下拉: 已存储状态回显为选中', () => {
  it.each(STATUSES)('存储状态 %s 被选中', (status) => {
    expect(drawerSelectedOption(status)).toBe(status);
  });

  it('未知或空状态不选中任何项', () => {
    expect(drawerSelectedOption('Bogus')).toBeNull();
    expect(drawerSelectedOption('')).toBeNull();
    expect(drawerSelectedOption(undefined)).toBeNull();
    expect(drawerSelectedOption(null)).toBeNull();
  });
});
