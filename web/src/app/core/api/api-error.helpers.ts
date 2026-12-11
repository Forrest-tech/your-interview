/**
 * ApiClient 错误文案的**纯映射逻辑**(S29)。
 *
 * 口径:后端 ProblemDetails 的 detail/title 优先透传 —— 它已按 Accept-Language 本地化;
 * 后端没给任何文案时,才用状态码对应的 i18n 兜底词条(不在这里写死中文)。
 * 不依赖 Angular,便于 Jest 直接测试;翻译由调用方注入。
 */

export interface ApiErrorTranslator {
  t(key: string): string;
  tf(key: string, params: Record<string, string | number | null | undefined>): string;
}

export interface DescribedApiError {
  message: string;
  status?: number;
  code?: string;
}

interface ProblemBody {
  detail?: string;
  title?: string;
  code?: string;
}

export function describeApiError(err: unknown, tr: ApiErrorTranslator): DescribedApiError {
  const e = err as {
    status?: number;
    error?: ProblemBody | string | null;
    headers?: { get?: (name: string) => string | null };
  };

  // 注意 error 可能是字符串(某些非 JSON 响应),别直接当对象取属性。
  const body = e?.error;
  const obj = body && typeof body === 'object' ? body : null;
  const backendText =
    obj?.detail
    || obj?.title
    || (typeof body === 'string' && body.trim() ? body.trim() : null);

  const statusFallback = (): string => {
    switch (e?.status) {
      case 0: return tr.t('api.err.network');
      case 400: return tr.t('api.err.400');
      case 401: return tr.t('api.err.401');
      case 403: return tr.t('api.err.403');
      case 404: return tr.t('api.err.404');
      case 409: return tr.t('api.err.409');
      case 500: return tr.t('api.err.500');
      case 502: return tr.t('api.err.502');
      case 503: return tr.t('api.err.503');
      default: return tr.tf('api.err.generic', {
        status: e?.status ?? tr.t('api.err.unknownStatus')
      });
    }
  };

  let message = backendText || statusFallback();

  // COD-05:乐观并发冲突(409 + code=concurrency_conflict)—— 给可执行的提示。
  if (e?.status === 409 && obj?.code === 'concurrency_conflict') {
    message = tr.t('api.err.concurrency');
  }

  // 空响应体的 401(框架 [Authorize] 拦截)没有 JSON:从 WWW-Authenticate 抠出原因。
  if (!backendText && e?.status === 401) {
    const wwwAuth = e?.headers?.get?.('WWW-Authenticate') ?? '';
    const desc = /error_description="([^"]+)"/i.exec(wwwAuth)?.[1];
    const code = /error="([^"]+)"/i.exec(wwwAuth)?.[1];
    if (desc || code) {
      message = tr.tf('api.err.401Detail', {
        code: code ?? 'invalid_token',
        desc: desc ?? tr.t('api.err.noDescription')
      });
    }
  }

  return { message, status: e?.status, code: obj?.code };
}
