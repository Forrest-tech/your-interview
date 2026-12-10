import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from './api-client';

import { AuthResult, AuthUser } from '../models/api.models';

/** 注册回执(S05):202 verificationRequired,不含任何令牌,须先点击验证邮件。 */
export interface RegistrationAccepted {
  status: 'verificationRequired';
  email: string;
}

@Injectable({ providedIn: 'root' })
export class AuthApiService {
  private readonly api = inject(ApiClient);

  getMe(): Observable<AuthUser> {
    return this.api.get<AuthUser>('/api/auth/me');
  }

  /** 点击验证邮件链接后调用:成功即返回会话(AuthResult)。过期 410 / 无效 400 由 ApiClient 转为带 status 的错误。 */
  verifyEmail(token: string): Observable<AuthResult> {
    return this.api.post<AuthResult>('/api/auth/verify-email', { token });
  }

  /** 重发验证邮件。后端对任何邮箱都回 202,调用方不据此判断邮箱是否存在。 */
  resendVerification(email: string): Observable<unknown> {
    return this.api.post('/api/auth/resend-verification', { email });
  }

  changePassword(body: unknown): Observable<unknown> {
    return this.api.post('/api/auth/change-password', body);
  }

  getGoogleAuthorizeUrl(returnUrl: string): string {
    return '/api/auth/google/authorize?returnUrl=' + encodeURIComponent(returnUrl);
  }
}
