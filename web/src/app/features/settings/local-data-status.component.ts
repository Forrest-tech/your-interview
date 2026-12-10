import { Component, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';

import { I18nService } from '../../core/i18n/i18n.service';
import { LocalStoreName, LocalStoreStatus, localDataStatuses } from '../../core/api/tracker-preferences.helpers';

/**
 * 票73 / S16:设置页「本地数据状态」一行。
 * 对每个旧浏览器存储(收藏、每周目标、幽灵提醒、自备问题)说明:无旧数据 / 未导入 / 已导入。
 * 这是 S30 删除旧导入代码的门槛(PREREQUISITES P9):每台设备确认显示「已导入」。
 * 判定为纯函数 localDataStatuses(单测覆盖),本组件只负责读取 localStorage 与渲染。
 */
@Component({
  selector: 'app-local-data-status',
  standalone: true,
  imports: [CommonModule],
  template: `
    <section class="local-data-status" data-testid="local-data-status">
      <h3 class="lds-title">{{ t('settings.localData.title') }}</h3>
      <p class="lds-hint">{{ t('settings.localData.hint') }}</p>
      <p class="lds-line" data-testid="local-data-line">
        @for (row of rows(); track row.store) {
          <span class="lds-item" [attr.data-store]="row.store" [attr.data-state]="row.state">
            {{ storeLabel(row.store) }}: {{ stateLabel(row.state) }}
          </span>
        }
      </p>
    </section>
  `,
  styles: [`
    .local-data-status { margin: 0 0 16px; padding: 12px 14px; border: 1px solid var(--border, #e5e7eb); border-radius: 8px; }
    .lds-title { margin: 0 0 4px; font-size: 14px; }
    .lds-hint { margin: 0 0 8px; color: var(--muted, #6b7280); font-size: 12px; }
    .lds-line { margin: 0; font-size: 13px; display: flex; flex-wrap: wrap; gap: 4px 16px; }
    .lds-item[data-state="imported"] { color: var(--go, #15803d); }
    .lds-item[data-state="pending"] { color: var(--attention, #b45309); }
  `],
})
export class LocalDataStatusComponent {
  private readonly i18n = inject(I18nService);

  /** 启动时读取一次:旧数据只减不增,无需响应式刷新。 */
  readonly rows = signal<LocalStoreStatus[]>(this.compute());

  t(key: string): string {
    return this.i18n.t(key);
  }

  storeLabel(store: LocalStoreName): string {
    return this.t(`settings.localData.${store}`);
  }

  stateLabel(state: LocalStoreStatus['state']): string {
    return this.t(`settings.localData.${state}`);
  }

  private compute(): LocalStoreStatus[] {
    try {
      const keys = Object.keys(localStorage);
      return localDataStatuses(keys, (k) => localStorage.getItem(k));
    } catch {
      return [];
    }
  }
}
