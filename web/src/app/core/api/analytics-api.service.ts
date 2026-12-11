import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from './api-client';
import { AbilityTrend, Dashboard, Funnel, Radar } from '../models/api.models';

@Injectable({ providedIn: 'root' })
export class AnalyticsApiService {
  private readonly api = inject(ApiClient);

  getDashboard(): Observable<Dashboard> {
    return this.api.get<Dashboard>('/api/analytics/dashboard');
  }

  /** S21:雷达按来源返回;传 source 只取该来源(interview | mock | practice | knowledge)。 */
  getRadar(source?: string): Observable<Radar> {
    return this.api.get<Radar>('/api/analytics/radar', source ? { source } : undefined);
  }

  /** S22:漏斗(曾到达 / 当前 / 转化率)。from / to 为 yyyy-MM-dd,作用于首次到达日期。 */
  getFunnel(from?: string, to?: string): Observable<Funnel> {
    const params: Record<string, string> = {};
    if (from) params['from'] = from;
    if (to) params['to'] = to;
    return this.api.get<Funnel>('/api/analytics/funnel',
      Object.keys(params).length > 0 ? params : undefined);
  }

  /** S21:趋势可指定来源;缺省由后端取主来源。 */
  getAbilityTrend(days = 30, source?: string): Observable<AbilityTrend> {
    return this.api.get<AbilityTrend>('/api/analytics/ability/trend',
      source ? { days, source } : { days });
  }
}
