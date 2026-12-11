import { readFileSync } from 'fs';
import { join } from 'path';
import { describe, expect, it } from '@jest/globals';
import {
  CONTENT_GRANT_READ_PERMISSIONS,
  CONTENT_VIEW_AREAS,
  CONTENT_VIEW_AREA_LABEL_KEY,
  CONTENT_VIEW_AREA_PERMISSION,
  DEFAULT_CONTENT_VIEW_AREA,
  isContentViewArea,
  resolveContentViewArea
} from './content-viewer-areas.helpers';

/**
 * S09 管理员只读内容查看 · 分区 tab(Jest 纯逻辑部分)。
 * 组件渲染不在 Jest 覆盖(本仓库 Jest 不挂 TestBed);这里锁定分区清单、权限映射、
 * 参数回落与 i18n 三语完备性。
 */
describe('content viewer areas', () => {
  it('lists the six areas named by S09 in display order, tracker first', () => {
    expect([...CONTENT_VIEW_AREAS]).toEqual(['tracker', 'playbook', 'techstack', 'practice', 'mock', 'analytics']);
    expect(DEFAULT_CONTENT_VIEW_AREA).toBe('tracker');
  });

  it('maps every area to a read permission that the grant token carries', () => {
    for (const area of CONTENT_VIEW_AREAS) {
      expect(CONTENT_GRANT_READ_PERMISSIONS).toContain(CONTENT_VIEW_AREA_PERMISSION[area]);
      expect(CONTENT_VIEW_AREA_PERMISSION[area].endsWith('.read')).toBe(true);
    }
  });

  it('covers the whole grant read set (no read permission left without a viewer area)', () => {
    const used = new Set(CONTENT_VIEW_AREAS.map((a) => CONTENT_VIEW_AREA_PERMISSION[a]));
    expect([...used].sort()).toEqual([...CONTENT_GRANT_READ_PERMISSIONS].sort());
  });

  it('gives every area a distinct-per-area i18n label key', () => {
    const keys = CONTENT_VIEW_AREAS.map((a) => CONTENT_VIEW_AREA_LABEL_KEY[a]);
    expect(new Set(keys).size).toBe(CONTENT_VIEW_AREAS.length);
    for (const k of keys) expect(k.startsWith('admin.content.')).toBe(true);
  });

  it('defines every area label key in zh, en and fr', () => {
    const source = readFileSync(join(__dirname, '..', '..', 'core', 'i18n', 'i18n.service.ts'), 'utf8');
    for (const area of CONTENT_VIEW_AREAS) {
      const key = CONTENT_VIEW_AREA_LABEL_KEY[area];
      const start = source.indexOf(`'${key}': {`);
      expect(start).toBeGreaterThanOrEqual(0);
      const block = source.slice(start, source.indexOf('}', start) + 1);
      for (const lang of ['zh:', 'en:', 'fr:']) expect(block).toContain(lang);
    }
  });

  it('accepts only known area ids', () => {
    expect(isContentViewArea('playbook')).toBe(true);
    expect(isContentViewArea('admin')).toBe(false);
    expect(isContentViewArea(null)).toBe(false);
    expect(isContentViewArea(3)).toBe(false);
  });

  it('falls back to the default area for missing or unknown tab parameters', () => {
    expect(resolveContentViewArea(null)).toBe('tracker');
    expect(resolveContentViewArea('bogus')).toBe('tracker');
    expect(resolveContentViewArea('mock')).toBe('mock');
  });
});
