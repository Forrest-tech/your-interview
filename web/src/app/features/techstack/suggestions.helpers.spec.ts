/**
 * S20 知识点建议:纯函数单测(本仓 Jest = node 环境,无 TestBed,只测形态与边界)。
 */
import { describe, expect, it } from '@jest/globals';
import {
  defaultCategoryIdFor,
  isWeakScore,
  suggestionBadge,
  withoutSuggestion,
  WEAK_SCORE_THRESHOLD,
} from './suggestions.helpers';
import type { KnowledgeSuggestion } from '../../core/models/api.models';

describe('S20 isWeakScore(与后端阈值 60 一致)', () => {
  it('阈值为 60', () => {
    expect(WEAK_SCORE_THRESHOLD).toBe(60);
  });

  it('严格小于 60 才是弱项', () => {
    expect(isWeakScore(59)).toBe(true);
    expect(isWeakScore(0)).toBe(true);
    expect(isWeakScore(60)).toBe(false);
    expect(isWeakScore(100)).toBe(false);
  });

  it('非有限数不算弱项', () => {
    expect(isWeakScore(Number.NaN)).toBe(false);
    expect(isWeakScore(Number.POSITIVE_INFINITY)).toBe(false);
  });
});

describe('S20 suggestionBadge', () => {
  it('0 与负数不显示', () => {
    expect(suggestionBadge(0)).toBe('');
    expect(suggestionBadge(-3)).toBe('');
  });

  it('正常计数原样显示,超过 99 显示 99+', () => {
    expect(suggestionBadge(1)).toBe('1');
    expect(suggestionBadge(99)).toBe('99');
    expect(suggestionBadge(100)).toBe('99+');
  });
});

describe('S20 defaultCategoryIdFor', () => {
  const cats = [
    { id: 'c1', name: 'Backend' },
    { id: 'c2', name: 'Uncategorized' },
  ];

  it('按名忽略大小写匹配分类', () => {
    expect(defaultCategoryIdFor({ categoryName: 'backend' }, cats)).toBe('c1');
  });

  it('无匹配时返回 null(交给后端默认分类)', () => {
    expect(defaultCategoryIdFor({ categoryName: 'Frontend' }, cats)).toBeNull();
    expect(defaultCategoryIdFor({ categoryName: 'Backend' }, [])).toBeNull();
  });
});

describe('S20 withoutSuggestion', () => {
  const s = (id: string) => ({ id } as KnowledgeSuggestion);

  it('只移除目标条目,不改原数组', () => {
    const list = [s('a'), s('b'), s('c')];
    const next = withoutSuggestion(list, 'b');
    expect(next.map((x) => x.id)).toEqual(['a', 'c']);
    expect(list.length).toBe(3);
  });
});
