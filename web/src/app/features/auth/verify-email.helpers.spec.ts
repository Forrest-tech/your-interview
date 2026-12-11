/**
 * S05 spec —— verify-email.helpers:从验证链接取 token 的纯函数。
 * 覆盖:完整链接、纯查询串、裸查询、缺失、空白、片段、多余参数、编码字符。
 */
import { describe, expect, it } from '@jest/globals';
import { extractVerificationToken } from './verify-email.helpers';

describe('extractVerificationToken', () => {
  it('reads token from a full verification URL', () => {
    expect(extractVerificationToken('http://localhost:4200/verify-email?token=abc123')).toBe('abc123');
  });

  it('reads token from a bare query string with a leading question mark', () => {
    expect(extractVerificationToken('?token=abc123')).toBe('abc123');
  });

  it('reads token from a bare query without a question mark', () => {
    expect(extractVerificationToken('token=abc123')).toBe('abc123');
  });

  it('returns null when there is no token parameter', () => {
    expect(extractVerificationToken('http://localhost:4200/verify-email')).toBeNull();
    expect(extractVerificationToken('?other=1')).toBeNull();
  });

  it('returns null for empty, null or undefined input', () => {
    expect(extractVerificationToken('')).toBeNull();
    expect(extractVerificationToken(null)).toBeNull();
    expect(extractVerificationToken(undefined)).toBeNull();
  });

  it('returns null for a whitespace-only token', () => {
    expect(extractVerificationToken('?token=%20%20')).toBeNull();
  });

  it('ignores a URL fragment', () => {
    expect(extractVerificationToken('http://x.test/verify-email?token=abc#frag')).toBe('abc');
    expect(extractVerificationToken('http://x.test/verify-email#token=abc')).toBeNull();
  });

  it('picks the token when other parameters are present and decodes percent-encoding', () => {
    expect(extractVerificationToken('?lang=fr&token=a%2Bb%2Fc&x=1')).toBe('a+b/c');
  });

  it('trims surrounding whitespace from the token value', () => {
    expect(extractVerificationToken('?token=%20abc%20')).toBe('abc');
  });
});
