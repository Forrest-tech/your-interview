/**
 * techstack-local.helpers(COD-10c/票16、票82/83/84/92)单测。
 * 口径源:源码注释 —— 本地日期键不用 UTC;分类名 Trim 后按 UTF-16 计数、上限 100;
 * 删/改名分类与服务端同语义(回落 Uncategorized、大小写不敏感、未命中保持原引用);
 * 错误呈现只透出 tooLong 与 ValidationProblemDetails.errors,其余 generic。
 */
import { describe, expect, it } from '@jest/globals';
import {
  classifyCategoryError, isValidLocalDateKey, localDateKey, MAX_CATEGORY_NAME_LENGTH,
  remapDeletedCategoryTopic, remapTopicName, shouldEnsureLoad, shouldStartCategorySubmit,
  topicDetailsAfterCategoryDelete, topicDetailsAfterCategoryRename, topicNamesAfterCategoryDelete,
  topicNamesAfterCategoryRename, UNCATEGORIZED_TOPIC, validateCategoryName
} from './techstack-local.helpers';

describe('localDateKey', () => {
  it('按本地年月日补零拼键', () => {
    expect(localDateKey(new Date(2026, 0, 5))).toBe('2026-01-05');
    expect(localDateKey(new Date(2026, 11, 31, 23, 59, 59))).toBe('2026-12-31');
  });

  it('本地深夜不跨到第二天(不走 UTC)', () => {
    const d = new Date(2026, 5, 30, 23, 30);
    expect(localDateKey(d)).toBe('2026-06-30');
  });
});

describe('isValidLocalDateKey', () => {
  it('合法日期,含闰日', () => {
    expect(isValidLocalDateKey('2026-12-16')).toBe(true);
    expect(isValidLocalDateKey('2024-02-29')).toBe(true);
    expect(isValidLocalDateKey('2026-01-31')).toBe(true);
  });

  it('不存在的日期', () => {
    expect(isValidLocalDateKey('2026-02-30')).toBe(false);
    expect(isValidLocalDateKey('2025-02-29')).toBe(false);
    expect(isValidLocalDateKey('2026-04-31')).toBe(false);
    expect(isValidLocalDateKey('2026-13-01')).toBe(false);
    expect(isValidLocalDateKey('2026-00-10')).toBe(false);
    expect(isValidLocalDateKey('2026-01-00')).toBe(false);
    expect(isValidLocalDateKey('2026-01-32')).toBe(false);
  });

  it('格式不符 / 非字符串', () => {
    for (const v of ['2026-1-05', '26-01-05', '2026/01/05', '2026-01-05T00:00', ' 2026-01-05', '', null, undefined, 20260105, {}]) {
      expect(isValidLocalDateKey(v)).toBe(false);
    }
  });

  it('与 localDateKey 往返一致', () => {
    expect(isValidLocalDateKey(localDateKey(new Date(2026, 1, 28)))).toBe(true);
  });

  it('现状:0000–0099 年被 Date 构造映射到 19xx,判为非法', () => {
    expect(isValidLocalDateKey('0050-01-01')).toBe(false);
    expect(isValidLocalDateKey('0100-01-01')).toBe(true);
  });
});

describe('shouldEnsureLoad', () => {
  it('未登录 / 在飞 → false;idle → true;loaded 换账号 → true', () => {
    expect(shouldEnsureLoad('idle', null, null)).toBe(false);
    expect(shouldEnsureLoad('idle', null, '')).toBe(false);
    expect(shouldEnsureLoad('loading', null, 'u')).toBe(false);
    expect(shouldEnsureLoad('idle', 'u', 'u')).toBe(true);
    expect(shouldEnsureLoad('loaded', 'u', 'u')).toBe(false);
    expect(shouldEnsureLoad('loaded', 'u', 'v')).toBe(true);
  });
});

describe('validateCategoryName', () => {
  it('null / undefined / 空 / 纯空白 → empty', () => {
    for (const v of [null, undefined, '', '   ', '\n\t']) {
      expect(validateCategoryName(v)).toEqual({ valid: false, reason: 'empty', length: 0, max: 100 });
    }
  });

  it('上限 100 边界(Trim 后计数,前后空白不占额度)', () => {
    expect(MAX_CATEGORY_NAME_LENGTH).toBe(100);
    expect(validateCategoryName('a'.repeat(100))).toEqual({ valid: true, reason: null, length: 100, max: 100 });
    expect(validateCategoryName('  ' + 'a'.repeat(100) + '  ').valid).toBe(true);
    expect(validateCategoryName('a'.repeat(101))).toEqual({ valid: false, reason: 'tooLong', length: 101, max: 100 });
  });

  it('astral 字符按 UTF-16 计 2', () => {
    expect(validateCategoryName('🎯').length).toBe(2);
    expect(validateCategoryName('🎯'.repeat(50)).valid).toBe(true);
    expect(validateCategoryName('🎯'.repeat(50) + 'a').reason).toBe('tooLong');
  });
});

describe('remapTopicName / remapDeletedCategoryTopic', () => {
  const items = [
    { id: 1, topic: 'React' },
    { id: 2, topic: ' react ' },
    { id: 3, topic: 'Go' },
    { id: 4, topic: null },
    { id: 5 } as { id: number; topic?: string | null }
  ];

  it('Trim + 大小写不敏感命中;未命中保持原引用;不改入参', () => {
    const out = remapTopicName(items, 'REACT', 'Frontend');
    expect(out.map(i => i.topic)).toEqual(['Frontend', 'Frontend', 'Go', null, undefined]);
    expect(out[2]).toBe(items[2]);
    expect(out[0]).not.toBe(items[0]);
    expect(items[0].topic).toBe('React');
  });

  it('fromName 为空串时命中 topic 为 null / undefined / 空 的条目(现状)', () => {
    const out = remapTopicName(items, '', 'X');
    expect(out.map(i => i.topic)).toEqual(['React', ' react ', 'Go', 'X', 'X']);
  });

  it('删分类回落 Uncategorized', () => {
    expect(UNCATEGORIZED_TOPIC).toBe('Uncategorized');
    expect(remapDeletedCategoryTopic(items, 'go').map(i => i.topic)).toEqual(['React', ' react ', 'Uncategorized', null, undefined]);
  });

  it('空列表', () => {
    expect(remapTopicName([], 'a', 'b')).toEqual([]);
  });
});

describe('topicNamesAfterCategoryRename', () => {
  it('无旧名:返回副本', () => {
    const names = ['A', 'B'];
    const out = topicNamesAfterCategoryRename(names, 'Z', 'Y');
    expect(out).toEqual(['A', 'B']);
    expect(out).not.toBe(names);
  });

  it('原位改名,位置不变', () => {
    expect(topicNamesAfterCategoryRename(['A', 'b', 'C'], 'B', 'X')).toEqual(['A', 'X', 'C']);
  });

  it('新名已存在:合并只留一份,保新名原位置', () => {
    expect(topicNamesAfterCategoryRename(['New', 'A', 'Old'], 'old', 'new')).toEqual(['New', 'A']);
  });

  it('新名排在旧名之后:保留先出现的那份(即旧名位置的新名)', () => {
    expect(topicNamesAfterCategoryRename(['Old', 'A', 'New'], 'Old', 'New')).toEqual(['New', 'A']);
  });

  it('仅大小写改名', () => {
    expect(topicNamesAfterCategoryRename(['react', 'Go'], 'react', 'React')).toEqual(['React', 'Go']);
  });
});

describe('topicDetailsAfterCategoryRename', () => {
  type Row = { topic: string; total: number; mastered?: number };

  it('无旧名行:返回副本', () => {
    const rows: Row[] = [{ topic: 'A', total: 1 }];
    const out = topicDetailsAfterCategoryRename(rows, 'Z', 'Y');
    expect(out).toEqual(rows);
    expect(out).not.toBe(rows);
  });

  it('新名不存在:旧行原位改名,聚合字段保留', () => {
    const rows: Row[] = [{ topic: 'A', total: 1 }, { topic: 'Old', total: 3, mastered: 2 }];
    expect(topicDetailsAfterCategoryRename(rows, 'old', 'New')).toEqual([
      { topic: 'A', total: 1 }, { topic: 'New', total: 3, mastered: 2 }
    ]);
  });

  it('新名已存在:摘旧行,total 并入新名行,其余字段沿用新名行', () => {
    const rows: Row[] = [{ topic: 'Old', total: 3, mastered: 3 }, { topic: 'New', total: 2, mastered: 1 }];
    expect(topicDetailsAfterCategoryRename(rows, 'Old', 'new')).toEqual([{ topic: 'New', total: 5, mastered: 1 }]);
  });

  it('现状:新旧名仅大小写不同 → 原样返回(行名不改)', () => {
    const rows: Row[] = [{ topic: 'react', total: 2 }];
    expect(topicDetailsAfterCategoryRename(rows, 'react', 'React')).toEqual([{ topic: 'react', total: 2 }]);
  });
});

describe('topicNamesAfterCategoryDelete', () => {
  it('摘掉被删名(大小写不敏感),其余顺序不动', () => {
    expect(topicNamesAfterCategoryDelete(['A', 'b', 'C'], 'B', false)).toEqual(['A', 'C']);
  });

  it('有条目回落且无 Uncategorized → 追加末尾', () => {
    expect(topicNamesAfterCategoryDelete(['A', 'B'], 'A', true)).toEqual(['B', 'Uncategorized']);
  });

  it('已有 Uncategorized(大小写不敏感)不重复追加', () => {
    expect(topicNamesAfterCategoryDelete(['uncategorized', 'A'], 'A', true)).toEqual(['uncategorized']);
  });

  it('无条目回落不追加;被删名不存在时返回等值副本', () => {
    expect(topicNamesAfterCategoryDelete(['A'], 'Z', false)).toEqual(['A']);
  });
});

describe('topicDetailsAfterCategoryDelete', () => {
  type Row = { topic: string; total: number; mastered?: number };

  it('被删名无行 → 副本', () => {
    const rows: Row[] = [{ topic: 'A', total: 1 }];
    const out = topicDetailsAfterCategoryDelete(rows, 'Z');
    expect(out).toEqual(rows);
    expect(out).not.toBe(rows);
  });

  it('被删行 total ≤ 0:只摘掉,不新增 Uncategorized', () => {
    expect(topicDetailsAfterCategoryDelete([{ topic: 'A', total: 0 }, { topic: 'B', total: 1 }], 'a'))
      .toEqual([{ topic: 'B', total: 1 }]);
  });

  it('已有 Uncategorized 行:total 累加,其余字段沿用该行', () => {
    expect(topicDetailsAfterCategoryDelete(
      [{ topic: 'A', total: 2, mastered: 2 }, { topic: 'Uncategorized', total: 1, mastered: 0 }], 'A'
    )).toEqual([{ topic: 'Uncategorized', total: 3, mastered: 0 }]);
  });

  it('无 Uncategorized 行:以被删行为底换名追加末尾', () => {
    expect(topicDetailsAfterCategoryDelete(
      [{ topic: 'A', total: 2, mastered: 1 }, { topic: 'B', total: 1 }], 'A'
    )).toEqual([{ topic: 'B', total: 1 }, { topic: 'Uncategorized', total: 2, mastered: 1 }]);
  });
});

describe('shouldStartCategorySubmit', () => {
  it('在飞拒绝', () => {
    expect(shouldStartCategorySubmit(true)).toBe(false);
    expect(shouldStartCategorySubmit(false)).toBe(true);
  });
});

describe('classifyCategoryError', () => {
  it('null / undefined / 原始异常 → generic(绝不露原文)', () => {
    expect(classifyCategoryError(null)).toEqual({ kind: 'generic' });
    expect(classifyCategoryError(undefined)).toEqual({ kind: 'generic' });
    expect(classifyCategoryError(new Error('Npgsql stack trace'))).toEqual({ kind: 'generic' });
    expect(classifyCategoryError({ message: 'boom', error: { detail: 'EF exception' } })).toEqual({ kind: 'generic' });
  });

  it('服务层 tooLong 标记优先', () => {
    expect(classifyCategoryError({ validation: { reason: 'tooLong' }, error: { errors: { Name: ['x'] } } }))
      .toEqual({ kind: 'tooLong' });
    expect(classifyCategoryError({ validation: { reason: 'empty' } })).toEqual({ kind: 'generic' });
  });

  it('ValidationProblemDetails.errors:original 优先于 error,多条以空格拼接,空值过滤', () => {
    expect(classifyCategoryError({
      original: { error: { errors: { Name: ['Too long (max 100).', ''], Other: ['Bad.'] } } },
      error: { errors: { X: ['ignored'] } }
    })).toEqual({ kind: 'validation', text: 'Too long (max 100). Bad.' });
    expect(classifyCategoryError({ error: { errors: { Name: ['Required.'] } } }))
      .toEqual({ kind: 'validation', text: 'Required.' });
  });

  it('errors 为空字典 / 全空 → generic', () => {
    expect(classifyCategoryError({ error: { errors: {} } })).toEqual({ kind: 'generic' });
    expect(classifyCategoryError({ error: { errors: { Name: [] } } })).toEqual({ kind: 'generic' });
  });
});
