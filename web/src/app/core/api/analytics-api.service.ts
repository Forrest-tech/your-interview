import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from './api-client';
import { AbilityTrend, Dashboard, Radar } from '../models/api.models';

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

  /** S21:趋势可指定来源;缺省由后端取主来源。 */
  getAbilityTrend(days = 30, source?: string): Observable<AbilityTrend> {
    return this.api.get<AbilityTrend>('/api/analytics/ability/trend',
      source ? { days, source } : { days });
  }
}
