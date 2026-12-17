/**
 * resume.helpers(FUN-10 / 票37)单测。
 * 口径源:源码注释 —— 文本空(含纯空白)且无待传文件才拦截;有待传文件一律放行。
 */
import { describe, expect, it } from '@jest/globals';
import { isResumeTextEmpty, resumeSaveBlock } from './resume.helpers';

describe('isResumeTextEmpty', () => {
  it.each([null, undefined, '', ' ', '\n', '\t', ' \r\n\t '])('%p 算空', (v) => {
    expect(isResumeTextEmpty(v as string | null | undefined)).toBe(true);
  });

  it('有任一非空白字符即非空', () => {
    expect(isResumeTextEmpty('a')).toBe(false);
    expect(isResumeTextEmpty('  简历  ')).toBe(false);
    expect(isResumeTextEmpty('0')).toBe(false);
  });
});

describe('resumeSaveBlock', () => {
  it('文本为空且无待传文件 → empty-text', () => {
    expect(resumeSaveBlock('', false)).toBe('empty-text');
    expect(resumeSaveBlock(null, false)).toBe('empty-text');
    expect(resumeSaveBlock(undefined, false)).toBe('empty-text');
    expect(resumeSaveBlock('  \n ', false)).toBe('empty-text');
  });

  it('有待传文件时放行(扫描版 PDF 文本可为空)', () => {
    expect(resumeSaveBlock('', true)).toBeNull();
    expect(resumeSaveBlock(null, true)).toBeNull();
    expect(resumeSaveBlock('text', true)).toBeNull();
  });

  it('有文本无文件放行', () => {
    expect(resumeSaveBlock('My resume', false)).toBeNull();
  });
});
