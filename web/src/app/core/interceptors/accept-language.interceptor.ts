import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { I18nService } from '../i18n/i18n.service';
import { acceptLanguageFor } from '../i18n/accept-language.helpers';

/**
 * S29:每个 API 请求都带上当前界面语言,让后端 ProblemDetails 的 detail 按同一语言返回。
 * Accept-Language 是 CORS 安全头,不会触发预检。已显式设置的请求头不覆盖。
 */
export const acceptLanguageInterceptor: HttpInterceptorFn = (req, next) => {
  if (req.headers.has('Accept-Language')) return next(req);
  const i18n = inject(I18nService);
  return next(req.clone({ setHeaders: { 'Accept-Language': acceptLanguageFor(i18n.lang()) } }));
};
