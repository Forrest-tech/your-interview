import { describe, expect, it, jest } from '@jest/globals';
import {
  BOT_CHECK_FAILED_CODE,
  TURNSTILE_API_SRC,
  TURNSTILE_TOKEN_TTL_MS,
  buildTurnstileRenderOptions,
  isBotCheckFailure
} from './turnstile.helpers';

describe('Turnstile helpers (S07)', () => {
  it('脚本以显式渲染模式加载,令牌有效期 300 秒', () => {
    expect(TURNSTILE_API_SRC).toBe('https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit');
    expect(TURNSTILE_TOKEN_TTL_MS).toBe(300_000);
  });

  it('渲染参数带站点密钥、浅色主题,回调转发到处理器', () => {
    const onToken = jest.fn();
    const onExpired = jest.fn();
    const onError = jest.fn();
    const opts = buildTurnstileRenderOptions('site-key-123', { onToken, onExpired, onError });

    expect(opts.sitekey).toBe('site-key-123');
    expect(opts.theme).toBe('light');

    opts.callback('tok-abc');
    opts['expired-callback']();
    opts['error-callback']('600010');

    expect(onToken).toHaveBeenCalledWith('tok-abc');
    expect(onExpired).toHaveBeenCalledTimes(1);
    expect(onError).toHaveBeenCalledTimes(1);
    expect(onError).toHaveBeenCalledWith('600010');
  });

  it('只把 auth.botCheckFailed 识别为人机验证失败', () => {
    expect(BOT_CHECK_FAILED_CODE).toBe('auth.botCheckFailed');
    expect(isBotCheckFailure(Object.assign(new Error('x'), { code: 'auth.botCheckFailed' }))).toBe(true);
    expect(isBotCheckFailure(Object.assign(new Error('x'), { code: 'concurrency_conflict' }))).toBe(false);
    expect(isBotCheckFailure(new Error('邮箱或密码不正确'))).toBe(false);
    expect(isBotCheckFailure(null)).toBe(false);
    expect(isBotCheckFailure(undefined)).toBe(false);
    expect(isBotCheckFailure('auth.botCheckFailed')).toBe(false);
  });
});
