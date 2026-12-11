import { describe, expect, it } from '@jest/globals';
import {
  CategoryRow, classifyCategoryWriteError, isDeletableCategory, mergeTargetsFor,
  validateCategoryDraft,
} from './category-manager.helpers';

const rows: CategoryRow[] = [
  { id: 'a', name: 'Redis', count: 3 },
  { id: 'b', name: 'Kafka', count: 0 },
  { id: 'c', name: 'Uncategorized', count: 1 },
];

describe('validateCategoryDraft (S19 分类管理校验)', () => {
  it('空白名字 → empty', () => {
    expect(validateCategoryDraft('   ', rows)).toBe('empty');
  });

  it('超过 100 字符 → tooLong(trim 后计)', () => {
    expect(validateCategoryDraft('x'.repeat(101), rows)).toBe('tooLong');
    expect(validateCategoryDraft('  ' + 'x'.repeat(100) + '  ', rows)).toBeNull();
  });

  it('新建:与已有分类同名(大小写不敏感)→ duplicate', () => {
    expect(validateCategoryDraft('redis', rows)).toBe('duplicate');
    expect(validateCategoryDraft(' KAFKA ', rows)).toBe('duplicate');
  });

  it('新建:新名字可提交 → null', () => {
    expect(validateCategoryDraft('Go', rows)).toBeNull();
  });

  it('改名:仅改大小写是合法改名(与自身不算重复)', () => {
    expect(validateCategoryDraft('REDIS', rows, 'a')).toBeNull();
  });

  it('改名:与他人同名(忽略大小写)→ duplicate,应引导合并', () => {
    expect(validateCategoryDraft('kafka', rows, 'a')).toBe('duplicate');
  });

  it('改名:与当前名逐字相同 → unchanged', () => {
    expect(validateCategoryDraft('Redis', rows, 'a')).toBe('unchanged');
    expect(validateCategoryDraft('  Redis  ', rows, 'a')).toBe('unchanged');
  });
});

describe('mergeTargetsFor', () => {
  it('排除源分类自身,按名字排序', () => {
    expect(mergeTargetsFor(rows, 'a').map(r => r.name)).toEqual(['Kafka', 'Uncategorized']);
  });
});

describe('isDeletableCategory', () => {
  it('未分类不可删,其余可删', () => {
    expect(isDeletableCategory({ name: 'Uncategorized' })).toBe(false);
    expect(isDeletableCategory({ name: 'Redis' })).toBe(true);
  });
});

describe('classifyCategoryWriteError', () => {
  it('409 category.exists → exists', () => {
    expect(classifyCategoryWriteError({ status: 409, code: 'category.exists' })).toBe('exists');
  });

  it('409 category.protected → protected', () => {
    expect(classifyCategoryWriteError({ status: 409, code: 'category.protected' })).toBe('protected');
  });

  it('校验超长 → tooLong;其余 → generic(不透传原始 message)', () => {
    expect(classifyCategoryWriteError({ validation: { reason: 'tooLong' } })).toBe('tooLong');
    expect(classifyCategoryWriteError({ status: 500, message: 'NullReferenceException' })).toBe('generic');
  });
});
