import { HttpContextToken, HttpRequest } from '@angular/common/http';

/**
 * 管理员内容查看授权令牌(S09)。
 * 只在请求上下文里携带,由 authInterceptor 替换默认的会话令牌;不走刷新/重放逻辑。
 * 令牌只存在于内存中,绝不写入 localStorage。
 */
export const CONTENT_GRANT_TOKEN = new HttpContextToken<string | null>(() => null);

/** 若请求带授权上下文,返回改写了 Authorization 的请求;否则返回 null。纯函数,便于单测。 */
export function withGrantAuthorization<T>(req: HttpRequest<T>): HttpRequest<T> | null {
  const token = req.context.get(CONTENT_GRANT_TOKEN);
  return token ? req.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : null;
}
