import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from './api-client';

import { AuthUser } from '../models/api.models';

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

  changePassword(body: unknown): Observable<unknown> {
    return this.api.post('/api/auth/change-password', body);
  }

  getGoogleAuthorizeUrl(returnUrl: string): string {
    return '/api/auth/google/authorize?returnUrl=' + encodeURIComponent(returnUrl);
  }
}
