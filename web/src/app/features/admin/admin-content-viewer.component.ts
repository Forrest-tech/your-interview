import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { AdminApiService } from '../../core/api/admin-api.service';
import { ContentViewApiService } from '../../core/api/content-view-api.service';
import { ContentViewerSessionService } from '../../core/auth/content-viewer-session.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { Application } from '../../core/models/api.models';

/**
 * 管理员只读查看用户内容(S09)。
 * 授权令牌只在内存里;横幅显示理由与剩余时间;结束查看即撤销授权。
 * 当前只接入求职跟踪(Tracker);其余模块见 admin.content.otherModules。
 */
@Component({
  selector: 'app-admin-content-viewer',
  standalone: true,
  imports: [CommonModule, MatButtonModule, MatIconModule, MatSnackBarModule],
  template: `
    @if (session(); as s) {
      <div class="cv-banner" role="status" data-testid="content-banner">
        <mat-icon>visibility</mat-icon>
        <div class="cv-banner-text">
          <strong>{{ i18nTf('admin.content.banner', { user: s.targetLabel }) }}</strong>
          <span class="cv-reason">{{ i18nTf('admin.content.reason', { reason: s.reason }) }}</span>
          <span class="cv-countdown" data-testid="content-countdown">
            {{ i18nTf('admin.content.expiresIn', { time: timeText() }) }}
          </span>
        </div>
        <button mat-stroked-button color="warn" data-testid="content-end" (click)="endSession()">
          {{ t('admin.content.end') }}
        </button>
      </div>

      <h3 class="cv-section">{{ t('admin.content.trackerTab') }}</h3>
      @if (loading()) {
        <p class="muted">…</p>
      }
      @if (error()) {
        <p class="cv-error" role="alert">{{ error() }}</p>
      }
      <ul class="cv-list" data-testid="content-tracker-list">
        @for (a of applications(); track a.id) {
          <li>{{ a.companyName }} · {{ a.status }}</li>
        }
      </ul>
      <p class="muted">{{ t('admin.content.otherModules') }}</p>
    } @else {
      <p class="muted" data-testid="content-no-session">{{ t('admin.content.noSession') }}</p>
      <button mat-stroked-button (click)="back()">{{ t('common.back') }}</button>
    }
  `,
  styles: [`
    :host { display: block; padding: 16px 20px; max-width: 960px; margin: 0 auto; }
    .cv-banner {
      display: flex; align-items: center; gap: 12px; padding: 12px 14px;
      border-radius: 8px; background: #fff7ed; border: 1px solid #fdba74; color: #7c2d12;
    }
    .cv-banner-text { flex: 1 1 auto; display: flex; flex-direction: column; gap: 2px; font-size: 13px; }
    .cv-reason, .cv-countdown { font-size: 12.5px; opacity: 0.85; }
    .cv-section { margin: 18px 0 8px; }
    .cv-list { padding-left: 18px; font-size: 14px; }
    .cv-error { color: #dc2626; }
    .muted { opacity: 0.6; font-size: 13px; }
  `]
})
export class AdminContentViewerComponent implements OnInit, OnDestroy {
  private readonly sessions = inject(ContentViewerSessionService);
  private readonly content = inject(ContentViewApiService);
  private readonly adminApi = inject(AdminApiService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(I18nService);

  t = (key: string): string => this.i18n.t(key);
  i18nTf = (key: string, params: Record<string, string | number | null | undefined>): string =>
    this.i18n.tf(key, params);

  /** 只有路由里的用户与当前会话一致才显示(防止换人后复用旧授权)。 */
  readonly session = computed(() => {
    const s = this.sessions.session();
    const routeId = this.route.snapshot.paramMap.get('id');
    return s && s.targetUserId === routeId ? s : null;
  });

  readonly now = signal(Date.now());
  readonly remainingMs = computed(() => Math.max(0, (this.session()?.expiresAt ?? 0) - this.now()));
  readonly timeText = computed(() => {
    const total = Math.ceil(this.remainingMs() / 1000);
    const m = Math.floor(total / 60).toString().padStart(2, '0');
    const sec = (total % 60).toString().padStart(2, '0');
    return `${m}:${sec}`;
  });

  readonly applications = signal<Application[]>([]);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  private timer: ReturnType<typeof setInterval> | null = null;

  ngOnInit(): void {
    const s = this.session();
    if (!s) return;
    this.loading.set(true);
    this.content.trackerApplications(s.token).subscribe({
      next: (page) => { this.applications.set(page.items); this.loading.set(false); },
      error: (e: { status?: number; message?: string }) => {
        this.loading.set(false);
        if (e?.status === 401) this.finish(true);
        else this.error.set(e?.message ?? 'Error');
      }
    });
    this.timer = setInterval(() => {
      this.now.set(Date.now());
      if (this.remainingMs() <= 0) this.finish(true);
    }, 1000);
  }

  ngOnDestroy(): void {
    if (this.timer) clearInterval(this.timer);
    // 离开页面即撤销(尽力而为);会话已结束则不重复撤销
    if (this.sessions.session()) this.finish(false, true);
  }

  endSession(): void {
    this.finish(true);
  }

  back(): void {
    void this.router.navigateByUrl('/admin');
  }

  /**
   * 结束会话:清内存令牌;revoke=true 时撤销授权。
   * ended=true 表示由过期/401 触发,提示用户并返回管理后台。
   */
  private finish(navigateBack: boolean, silent = false): void {
    const s = this.sessions.session();
    this.sessions.clear();
    if (this.timer) { clearInterval(this.timer); this.timer = null; }
    this.applications.set([]);
    if (s) {
      this.adminApi.revokeContentAccess(s.grantId).subscribe({ error: () => undefined });
    }
    if (!silent && navigateBack) {
      this.snack.open(this.t('admin.content.ended'), undefined, { duration: 4000 });
      void this.router.navigateByUrl('/admin');
    }
  }
}
