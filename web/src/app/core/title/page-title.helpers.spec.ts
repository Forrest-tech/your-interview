/**
 * page-title.helpers(REQ-12 / 票44 定稿)单测。
 * 口径源:源码头注 —— 格式「模块名 · Your Interview」;无匹配/根路径回退裸产品名;
 * 先剥 query/hash,再按「路径段边界 + 最长前缀」匹配。只加测试,不改被测函数。
 */
import { describe, expect, it } from '@jest/globals';
import { formatPageTitle, PRODUCT_NAME, ROUTE_TITLE_KEYS, titleKeyForUrl } from './page-title.helpers';

describe('titleKeyForUrl', () => {
  it('空值/根路径/未知路由返回 null', () => {
    expect(titleKeyForUrl(null)).toBeNull();
    expect(titleKeyForUrl(undefined)).toBeNull();
    expect(titleKeyForUrl('')).toBeNull();
    expect(titleKeyForUrl('/')).toBeNull();
    expect(titleKeyForUrl('/nope')).toBeNull();
  });

  it('每个登记前缀精确命中自己的键', () => {
    for (const [prefix, key] of ROUTE_TITLE_KEYS) {
      expect(titleKeyForUrl(prefix)).toBe(key);
    }
  });

  it('子路径按段边界命中', () => {
    expect(titleKeyForUrl('/tracker/123')).toBe('nav.tracker');
    expect(titleKeyForUrl('/admin/users/9')).toBe('nav.admin');
  });

  it('不在段边界的前缀不算命中(/playbookxyz ≠ /playbook)', () => {
    expect(titleKeyForUrl('/playbookxyz')).toBeNull();
    expect(titleKeyForUrl('/settingsx/voice')).toBeNull();
  });

  it('最长前缀优先:/playbook/calendar 压过 /playbook,/settings/voice 压过 /settings', () => {
    expect(titleKeyForUrl('/playbook/calendar')).toBe('pb.cal.title');
    expect(titleKeyForUrl('/playbook/calendar/2026-12')).toBe('pb.cal.title');
    expect(titleKeyForUrl('/playbook/abc')).toBe('nav.playbook');
    expect(titleKeyForUrl('/settings/voice')).toBe('setting.voiceTitle');
    expect(titleKeyForUrl('/settings/llm')).toBe('ai.pageTitle');
    expect(titleKeyForUrl('/settings/other')).toBe('settings.title');
  });

  it('先剥 query 与 hash', () => {
    expect(titleKeyForUrl('/tracker?tab=1')).toBe('nav.tracker');
    expect(titleKeyForUrl('/tracker#top')).toBe('nav.tracker');
    expect(titleKeyForUrl('/playbook/calendar?x=/a#/b')).toBe('pb.cal.title');
    expect(titleKeyForUrl('?/tracker')).toBeNull();
  });

  it('尾斜杠视作段边界命中', () => {
    expect(titleKeyForUrl('/tracker/')).toBe('nav.tracker');
  });
});

describe('formatPageTitle', () => {
  it('有模块名 → 「模块名 · Your Interview」并去首尾空白', () => {
    expect(formatPageTitle('Tracker')).toBe('Tracker · Your Interview');
    expect(formatPageTitle('  投递  ')).toBe('投递 · Your Interview');
  });

  it('空/空白/null/undefined 回退裸产品名', () => {
    expect(formatPageTitle(null)).toBe(PRODUCT_NAME);
    expect(formatPageTitle(undefined)).toBe(PRODUCT_NAME);
    expect(formatPageTitle('')).toBe(PRODUCT_NAME);
    expect(formatPageTitle(' \n\t ')).toBe('Your Interview');
  });
});
