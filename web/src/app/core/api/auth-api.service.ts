import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from './api-client';

import { AuthResult, AuthUser } from '../models/api.models';

/** S08:删除申请的回执。scheduledFor 为 ISO 时间。 */
export interface AccountDeletionScheduled {
  status: 'pendingDeletion';
  scheduledFor: string;
}

/** 注册回执(S05):202 verificationRequired,不含任何令牌,须先点击验证邮件。 */
export interface RegistrationAccepted {
  status: 'verificationRequired';
  email: string;
}

/** 匿名公开配置(后端 GET /api/auth/client-config):Turnstile 站点密钥与 Google 登录开关。 */
export interface AuthClientConfig {
  turnstileSiteKey: string;
  googleEnabled: boolean;
}

@Injectable({ providedIn: 'root' })
export class AuthApiService {
  private readonly api = inject(ApiClient);

  /** 站点密钥从后端环境变量读取,前端不在构建期写死。 */
  getClientConfig(): Observable<AuthClientConfig> {
    return this.api.get<AuthClientConfig>('/api/auth/client-config');
  }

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

  /**
   * S06 忘记密码:发送重置链接。后端对任何邮箱都回 202,调用方不据此判断邮箱是否存在。
   * Turnstile 未通过时后端回 400(auth.botCheckFailed)。
   */
  forgotPassword(email: string, turnstileToken: string): Observable<unknown> {
    return this.api.post('/api/auth/forgot-password', { email, turnstileToken });
  }

  /** S06 重置密码:凭邮件链接中的令牌设新密码(204)。过期 410;无效或已用 400。 */
  resetPassword(token: string, newPassword: string): Observable<unknown> {
    return this.api.post('/api/auth/reset-password', { token, newPassword });
  }

  changePassword(body: unknown): Observable<unknown> {
    return this.api.post('/api/auth/change-password', body);
  }

  /** S08:申请删除自己的账号(202 + 到期日)。密码用户传 password;Google 用户传 confirmEmail。 */
  requestAccountDeletion(body: { password?: string; confirmEmail?: string }): Observable<AccountDeletionScheduled> {
    return this.api.deleteWithBody<AccountDeletionScheduled>('/api/auth/me', body);
  }

  /** S08:宽限期内用密码恢复账号(成功即签发会话,由调用方落库)。 */
  restoreAccount(email: string, password: string, turnstileToken: string): Observable<AuthResult> {
    return this.api.post<AuthResult>('/api/auth/restore', { email, password, turnstileToken });
  }

  /** S08:宽限期内的 Google 账号恢复入口(重新走一次 Google 授权,带 restore 标记)。 */
  getGoogleRestoreUrl(returnUrl: string): string {
    return '/api/auth/google/authorize?restore=true&returnUrl=' + encodeURIComponent(returnUrl);
  }

  getGoogleAuthorizeUrl(returnUrl: string): string {
    return '/api/auth/google/authorize?returnUrl=' + encodeURIComponent(returnUrl);
  }
}
