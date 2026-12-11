import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { CONTENT_GRANT_TOKEN } from '../auth/content-grant';
import { Application, Paged } from '../models/api.models';

/**
 * 管理员内容查看的只读数据通道(S09)。
 * 每个请求都经 CONTENT_GRANT_TOKEN 上下文携带授权令牌,不使用管理员自己的会话令牌。
 */
@Injectable({ providedIn: 'root' })
export class ContentViewApiService {
  private readonly http = inject(HttpClient);
  private readonly base = environment.apiBaseUrl;

  private ctx(token: string): HttpContext {
    return new HttpContext().set(CONTENT_GRANT_TOKEN, token);
  }

  /** 目标用户的求职跟踪列表(只读)。 */
  trackerApplications(token: string, pageSize = 50): Observable<Paged<Application>> {
    return this.http.get<Paged<Application>>(`${this.base}/api/jobs/applications`, {
      params: { pageSize },
      context: this.ctx(token)
    });
  }
}
