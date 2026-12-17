/**
 * material-trash.helpers(票124 回收站纯逻辑层)同目录单测 —— 补边界。
 * 既有覆盖:practice-api-trash.spec.ts F2/F3/F5 主路径;本文件补空白/非有限值/阈值边界。
 * 口径源:源码注释(规格 §8.1/§8.2:失败绝不渲染成空态;>99 显示 99+;顶层 ≥2 才显示全部恢复)。
 */
import { describe, expect, it } from '@jest/globals';
import { DeletedMaterialDto } from '../../core/api/practice-api.service';
import {
  shouldShowRestoreAll, shouldShowTrashEmpty, shouldShowTrashError, TRASH_DATE_FORMAT,
  trashBadgeLabel, trashItemView
} from './material-trash.helpers';

const item = (over: Partial<DeletedMaterialDto> = {}): DeletedMaterialDto => ({
  id: 'm1', name: 'Doc', folder: false, parentId: null, path: null, categoryId: null,
  categoryName: null, markColor: null, deletedAt: '2026-12-01T10:00:00Z',
  descendantTotal: 0, descendantDeleted: 0, recordingCount: 0, ...over
});
const fmt = (iso: string) => `T(${iso})`;
const tf = (key: string, p: Record<string, string | number>) => `${key}:${p['count']}`;

describe('trashItemView', () => {
  it('文件、无路径无类别无子项无录音', () => {
    expect(trashItemView(item(), fmt, tf)).toEqual({
      icon: 'description', name: 'Doc', path: null, categoryName: null,
      deletedAt: 'T(2026-12-01T10:00:00Z)', containsItems: null, containsRecordings: null
    });
  });

  it('文件夹图标 folder', () => {
    expect(trashItemView(item({ folder: true }), fmt, tf).icon).toBe('folder');
  });

  it('纯空白 path / categoryName 视同无', () => {
    const v = trashItemView(item({ path: '   ', categoryName: '\t' }), fmt, tf);
    expect(v.path).toBeNull();
    expect(v.categoryName).toBeNull();
  });

  it('有值的 path / categoryName 原样(不 trim)', () => {
    const v = trashItemView(item({ path: ' A / B ', categoryName: 'Behavioral' }), fmt, tf);
    expect(v.path).toBe(' A / B ');
    expect(v.categoryName).toBe('Behavioral');
  });

  it('计数 > 0 才出提示,用 tf 插值;已删后代数不影响', () => {
    const v = trashItemView(item({ descendantTotal: 3, descendantDeleted: 3, recordingCount: 1 }), fmt, tf);
    expect(v.containsItems).toBe('practice.trash.containsItems:3');
    expect(v.containsRecordings).toBe('practice.trash.containsRecordings:1');
    const z = trashItemView(item({ descendantTotal: 0, descendantDeleted: 5 }), fmt, tf);
    expect(z.containsItems).toBeNull();
  });

  it('时间交给注入的格式化函数', () => {
    expect(TRASH_DATE_FORMAT).toBe('yyyy-MM-dd HH:mm');
    expect(trashItemView(item(), () => '2026-12-01 18:00', tf).deletedAt).toBe('2026-12-01 18:00');
  });
});

describe('trashBadgeLabel', () => {
  it('0 / 负数 / NaN / Infinity → null', () => {
    expect(trashBadgeLabel(0)).toBeNull();
    expect(trashBadgeLabel(-1)).toBeNull();
    expect(trashBadgeLabel(NaN)).toBeNull();
    expect(trashBadgeLabel(Infinity)).toBeNull();
  });

  it('1..99 原样,99 边界', () => {
    expect(trashBadgeLabel(1)).toBe('1');
    expect(trashBadgeLabel(99)).toBe('99');
  });

  it('> 99 → 99+(含 99.5)', () => {
    expect(trashBadgeLabel(100)).toBe('99+');
    expect(trashBadgeLabel(99.5)).toBe('99+');
  });

  it('小数向下取整', () => {
    expect(trashBadgeLabel(2.9)).toBe('2');
    expect(trashBadgeLabel(0.5)).toBe('0');
  });
});

describe('shouldShowRestoreAll', () => {
  it('≥ 2 才显示', () => {
    expect(shouldShowRestoreAll(0)).toBe(false);
    expect(shouldShowRestoreAll(1)).toBe(false);
    expect(shouldShowRestoreAll(2)).toBe(true);
    expect(shouldShowRestoreAll(50)).toBe(true);
  });
});

describe('空态 / 失败态', () => {
  it('只有 loaded + 空列表才显示空态', () => {
    expect(shouldShowTrashEmpty('loaded', [])).toBe(true);
    expect(shouldShowTrashEmpty('loaded', [item()])).toBe(false);
    expect(shouldShowTrashEmpty('loading', [])).toBe(false);
    expect(shouldShowTrashEmpty('failed', [])).toBe(false);
  });

  it('只有 failed 显示失败态', () => {
    expect(shouldShowTrashError('failed')).toBe(true);
    expect(shouldShowTrashError('loading')).toBe(false);
    expect(shouldShowTrashError('loaded')).toBe(false);
  });
});
