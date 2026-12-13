/**
 * Cloudflare Turnstile 的纯函数部分(无 Angular / DOM 依赖,供 Jest 直接测试)。
 *
 * 服务端校验是唯一的安全门;这里只负责把站点密钥和回调拼成渲染参数、
 * 识别后端返回的 auth.botCheckFailed。
 */

/** Turnstile 官方脚本(显式渲染模式:由组件决定何时、在哪里渲染)。 */
export const TURNSTILE_API_SRC = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';

/** Turnstile 令牌有效期 300 秒;到期前组件清空令牌并重新挑战。 */
export const TURNSTILE_TOKEN_TTL_MS = 300_000;

/** 后端 400 ProblemDetails 的 code(人机验证未通过 / 缺失)。 */
export const BOT_CHECK_FAILED_CODE = 'auth.botCheckFailed';

export interface TurnstileRenderCallbacks {
  onToken(token: string): void;
  onExpired(): void;
  /** Turnstile 的错误码(如 110200、600010),原样传出以便排查。 */
  onError(code: string): void;
}

/** 传给 turnstile.render() 的参数。 */
export interface TurnstileRenderOptions {
  sitekey: string;
  /** 应用目前没有深色模式,固定浅色;出现深色主题时在此处改为跟随。 */
  theme: 'light';
  callback: (token: string) => void;
  'expired-callback': () => void;
  'error-callback': (code: string) => void;
}

export function buildTurnstileRenderOptions(
  siteKey: string,
  cb: TurnstileRenderCallbacks
): TurnstileRenderOptions {
  return {
    sitekey: siteKey,
    theme: 'light',
    callback: (token: string) => cb.onToken(token),
    'expired-callback': () => cb.onExpired(),
    'error-callback': (code: string) => cb.onError(code)
  };
}

/** 错误是否为服务端人机验证失败(ApiClient.rethrow 把 ProblemDetails.code 挂在 Error 上)。 */
export function isBotCheckFailure(err: unknown): boolean {
  return (err as { code?: unknown } | null | undefined)?.code === BOT_CHECK_FAILED_CODE;
}
