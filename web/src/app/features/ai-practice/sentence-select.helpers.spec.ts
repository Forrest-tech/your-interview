/**
 * sentence-select.helpers(票 269 一句话模式选区)单测。
 * 口径源:源码注释 —— 词序复用 tokenizePassage;区间按 token 下标切片 join;
 * 脏区间返回空串;端点解析不到返回 null;tooltip 超长截断加省略号。
 */
import { describe, expect, it } from '@jest/globals';
import { tokenizePassage } from './dictionary.helpers';
import {
  extendSelection, restoreSentenceText, SENTENCE_BADGE_TIP_CHARS, SENTENCE_MIN_WORDS,
  sentenceWordCountOf, truncateSentenceTip, wordIndexOfSelectionNode
} from './sentence-select.helpers';

describe('常量', () => {
  it('下限 10 词,tooltip 60 字', () => {
    expect(SENTENCE_MIN_WORDS).toBe(10);
    expect(SENTENCE_BADGE_TIP_CHARS).toBe(60);
  });
});

describe('extendSelection', () => {
  it('wordCount ≤ 0:原样返回锚点区间', () => {
    expect(extendSelection(2, 5, 'ArrowRight', 0)).toEqual({ anchor: 2, focus: 5, start: 2, end: 2 });
    expect(extendSelection(1, 1, 'End', -3)).toEqual({ anchor: 1, focus: 1, start: 1, end: 1 });
  });

  it('向右扩展:锚点不动,焦点前进', () => {
    expect(extendSelection(2, 2, 'ArrowRight', 10)).toEqual({ anchor: 2, focus: 3, start: 2, end: 3 });
  });

  it('焦点越过锚点向左:start/end 取 min/max', () => {
    expect(extendSelection(2, 2, 'ArrowLeft', 10)).toEqual({ anchor: 2, focus: 1, start: 1, end: 2 });
  });

  it('Home/End 跳到两端', () => {
    expect(extendSelection(4, 4, 'Home', 10)).toEqual({ anchor: 4, focus: 0, start: 0, end: 4 });
    expect(extendSelection(4, 4, 'End', 10)).toEqual({ anchor: 4, focus: 9, start: 4, end: 9 });
  });

  it('边界钳制:末尾再右移不越界,开头再左移不越界', () => {
    expect(extendSelection(9, 9, 'ArrowRight', 10).focus).toBe(9);
    expect(extendSelection(0, 0, 'ArrowLeft', 10).focus).toBe(0);
  });

  it('非导航键焦点不动', () => {
    expect(extendSelection(3, 5, 'a', 10)).toEqual({ anchor: 3, focus: 5, start: 3, end: 5 });
  });
});

describe('restoreSentenceText', () => {
  const text = 'Hello, world! This is a test.';
  const tokens = tokenizePassage(text);

  it('按 token 区间切片还原,标点与空白取原文', () => {
    expect(restoreSentenceText(tokens, { start: 0, end: 1 })).toBe('Hello, world');
    expect(restoreSentenceText(tokens, { start: 2, end: 5 })).toBe('This is a test');
  });

  it('单词区间', () => {
    expect(restoreSentenceText(tokens, { start: 3, end: 3 })).toBe('is');
  });

  it('全区间等于去掉首尾非词部分的原文', () => {
    expect(restoreSentenceText(tokens, { start: 0, end: 5 })).toBe('Hello, world! This is a test');
  });

  it('脏区间(倒序/越界/负数/空 tokens)→ 空串', () => {
    expect(restoreSentenceText(tokens, { start: 3, end: 1 })).toBe('');
    expect(restoreSentenceText(tokens, { start: 0, end: 99 })).toBe('');
    expect(restoreSentenceText(tokens, { start: -1, end: 2 })).toBe('');
    expect(restoreSentenceText([], { start: 0, end: 0 })).toBe('');
  });
});

describe('sentenceWordCountOf', () => {
  it('普通句子按词计数', () => {
    expect(sentenceWordCountOf('Hello, world! This is a test.')).toBe(6);
  });

  it('空串与纯标点为 0', () => {
    expect(sentenceWordCountOf('')).toBe(0);
    expect(sentenceWordCountOf('  ... !! ')).toBe(0);
  });

  it('纯数字不计', () => {
    expect(sentenceWordCountOf('I have 3 apples and 42 pears')).toBe(5);
  });

  it('与 tokenizePassage 的 word 数一致', () => {
    const s = "It's a well-known co-op in the U.S. with 2nd-tier members.";
    expect(sentenceWordCountOf(s)).toBe(tokenizePassage(s).filter(t => t.kind === 'word').length);
  });
});

describe('truncateSentenceTip', () => {
  it('不超过上限原样返回(含恰好等于上限)', () => {
    expect(truncateSentenceTip('short')).toBe('short');
    const exact = 'x'.repeat(60);
    expect(truncateSentenceTip(exact)).toBe(exact);
    expect(truncateSentenceTip('')).toBe('');
  });

  it('超过上限截断并加省略号', () => {
    expect(truncateSentenceTip('x'.repeat(61))).toBe('x'.repeat(60) + '…');
  });

  it('自定义上限', () => {
    expect(truncateSentenceTip('abcdef', 3)).toBe('abc…');
    expect(truncateSentenceTip('abc', 0)).toBe('…');
  });
});

describe('wordIndexOfSelectionNode', () => {
  const span = (wi: string | null) => ({ getAttribute: (n: string) => (n === 'data-wi' ? wi : null) });
  const elementIn = (s: unknown) => ({ nodeType: 1, closest: (sel: string) => (sel === '.dict-word' ? s : null) });
  const textIn = (s: unknown) => ({ nodeType: 3, parentElement: elementIn(s) });

  it('非对象/空值 → null', () => {
    expect(wordIndexOfSelectionNode(null)).toBeNull();
    expect(wordIndexOfSelectionNode(undefined)).toBeNull();
    expect(wordIndexOfSelectionNode(5)).toBeNull();
    expect(wordIndexOfSelectionNode('x')).toBeNull();
  });

  it('元素节点:自身 closest 到 .dict-word 取 data-wi', () => {
    expect(wordIndexOfSelectionNode(elementIn(span('7')))).toBe(7);
    expect(wordIndexOfSelectionNode(elementIn(span('0')))).toBe(0);
  });

  it('文本节点:取 parentElement 再 closest', () => {
    expect(wordIndexOfSelectionNode(textIn(span('3')))).toBe(3);
  });

  it('文本节点无 parentElement / 元素无 closest → null', () => {
    expect(wordIndexOfSelectionNode({ nodeType: 3, parentElement: null })).toBeNull();
    expect(wordIndexOfSelectionNode({ nodeType: 1 })).toBeNull();
    expect(wordIndexOfSelectionNode({ nodeType: 3, parentElement: {} })).toBeNull();
  });

  it('不在词 span 内 / span 无 getAttribute → null', () => {
    expect(wordIndexOfSelectionNode(elementIn(null))).toBeNull();
    expect(wordIndexOfSelectionNode(elementIn({}))).toBeNull();
  });

  it('data-wi 缺失 / 非整数 / 负数 / 非数字 → null', () => {
    expect(wordIndexOfSelectionNode(elementIn(span(null)))).toBeNull();
    expect(wordIndexOfSelectionNode(elementIn(span('1.5')))).toBeNull();
    expect(wordIndexOfSelectionNode(elementIn(span('-1')))).toBeNull();
    expect(wordIndexOfSelectionNode(elementIn(span('abc')))).toBeNull();
  });

  it("空串 data-wi:Number('') 为 0,按现状解析为 0", () => {
    expect(wordIndexOfSelectionNode(elementIn(span('')))).toBe(0);
  });
});
