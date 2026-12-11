import { describe, expect, it } from '@jest/globals';
import { ApiErrorTranslator, describeApiError } from './api-error.helpers';

/** 测试用翻译器:t 返回 key 本身,tf 追加参数,便于断言选中了哪个词条。 */
const tr: ApiErrorTranslator = {
  t: (key) => key,
  tf: (key, params) => `${key}${JSON.stringify(params)}`
};

describe('describeApiError (S29)', () => {
  it('passes the backend detail through untouched', () => {
    expect(describeApiError({ status: 400, error: { detail: '后端原文' } }, tr).message).toBe('后端原文');
  });

  it('prefers detail over title', () => {
    expect(describeApiError({ status: 400, error: { title: 'T', detail: 'D' } }, tr).message).toBe('D');
  });

  it('uses the plain-text body when the response is a string', () => {
    expect(describeApiError({ status: 500, error: '  plain  ' }, tr).message).toBe('plain');
  });

  it('uses the i18n status fallback when the body is empty', () => {
    expect(describeApiError({ status: 404, error: null }, tr).message).toBe('api.err.404');
  });

  it('maps a status with no body to the matching key', () => {
    expect(describeApiError({ status: 0 }, tr).message).toBe('api.err.network');
    expect(describeApiError({ status: 409 }, tr).message).toBe('api.err.409');
  });

  it('uses the generic key with the status for unknown statuses', () => {
    expect(describeApiError({ status: 418 }, tr).message).toBe('api.err.generic{"status":418}');
  });

  it('uses the concurrency key for code concurrency_conflict, overriding the backend text', () => {
    const out = describeApiError({ status: 409, error: { code: 'concurrency_conflict', detail: 'English' } }, tr);
    expect(out.message).toBe('api.err.concurrency');
    expect(out.code).toBe('concurrency_conflict');
  });

  it('builds the 401 message from WWW-Authenticate when the body is empty', () => {
    const headers = {
      get: (name: string) => (name === 'WWW-Authenticate'
        ? 'Bearer error="invalid_token", error_description="The token expired"'
        : null)
    };
    expect(describeApiError({ status: 401, error: null, headers }, tr).message)
      .toBe('api.err.401Detail{"code":"invalid_token","desc":"The token expired"}');
  });

  it('falls back to the no-description key for a 401 with no detail in the header', () => {
    const headers = { get: () => 'Bearer error="invalid_token"' };
    expect(describeApiError({ status: 401, error: null, headers }, tr).message)
      .toBe('api.err.401Detail{"code":"invalid_token","desc":"api.err.noDescription"}');
  });

  it('returns the plain 401 key when there is no WWW-Authenticate header', () => {
    expect(describeApiError({ status: 401, error: null }, tr).message).toBe('api.err.401');
  });
});
