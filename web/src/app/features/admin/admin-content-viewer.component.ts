import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { Observable, switchMap, tap } from 'rxjs';
import { AdminApiService } from '../../core/api/admin-api.service';
import { ContentViewApiService, ContentViewTranscript } from '../../core/api/content-view-api.service';
import { ContentViewerSessionService } from '../../core/auth/content-viewer-session.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { Application, Dashboard, InterviewAsset, InterviewDetail, InterviewEntry, KnowledgeItem, Paged } from '../../core/models/api.models';
import { MockSession } from '../../core/api/assessment-api.service';
import { MaterialNodeDto, RecordingDto } from '../../core/api/practice-api.service';
import {
  CONTENT_VIEW_AREAS,
  CONTENT_VIEW_AREA_LABEL_KEY,
  ContentViewArea,
  resolveContentViewArea
} from './content-viewer-areas.helpers';

/**
 * 管理员只读查看用户内容(S09)。
 * 授权令牌只在内存里;横幅显示理由与剩余时间;结束查看即撤销授权。
 * 六个分区(求职跟踪 / 实战机经 / 技术栈 / 练习 / 模拟 / 分析)按需加载,全部只读:
 * 本视图不渲染任何写控件,服务端对非 GET 的请求一律 403(ContentGrantMiddleware)。
 * 录音以带授权头的 Blob 取回后用 Blob URL 播放,离开视图即释放。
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

      <nav class="cv-tabs" role="tablist" [attr.aria-label]="t('admin.content.tabsLabel')">
        @for (area of areas; track area) {
          <button type="button" role="tab" class="cv-tab"
            [class.active]="tab() === area"
            [attr.aria-selected]="tab() === area"
            [attr.data-testid]="'content-tab-' + area"
            (click)="select(area)">{{ label(area) }}</button>
        }
      </nav>
      <p class="muted">{{ t('admin.content.readOnlyNote') }}</p>

      @if (error()) {
        <p class="cv-error" role="alert" data-testid="content-error">{{ error() }}</p>
      }

      @switch (tab()) {
        @case ('tracker') {
          <h3 class="cv-section">{{ label('tracker') }}</h3>
          @if (loading('tracker')) { <p class="muted">…</p> }
          <ul class="cv-list" data-testid="content-tracker-list">
            @for (a of applications(); track a.id) {
              <li>{{ a.companyName }} · {{ a.status }}</li>
            }
          </ul>
        }

        @case ('playbook') {
          <h3 class="cv-section">{{ label('playbook') }}</h3>
          @if (loading('playbook')) { <p class="muted">…</p> }
          <ul class="cv-list" data-testid="content-playbook-list">
            @for (e of entries(); track e.id) {
              <li>
                <button type="button" class="cv-link" [attr.data-testid]="'content-entry-' + e.id" (click)="openEntry(e)">
                  {{ e.companyName }} · {{ e.role }} · R{{ e.roundNo }} · {{ e.status }}
                </button>
              </li>
            }
          </ul>
          @if (entryDetail(); as d) {
            <div class="cv-detail" data-testid="content-entry-detail">
              <strong>{{ d.companyName }} · {{ d.role }}</strong>
              <ul class="cv-list">
                @for (a of d.assets ?? []; track a.id) {
                  <li>
                    {{ a.fileName }} ({{ a.kind }})
                    @if (a.kind === 'Audio') {
                      <button type="button" class="cv-link" [attr.data-testid]="'content-play-' + a.id"
                        (click)="playPlaybookAudio(d.id, a)">{{ t('admin.content.play') }}</button>
                    }
                    @if (a.hasTranscript) {
                      <button type="button" class="cv-link" [attr.data-testid]="'content-transcript-' + a.id"
                        (click)="showTranscript(d.id, a)">{{ t('admin.content.showTranscript') }}</button>
                    }
                  </li>
                }
              </ul>
              @if (audioKeys().length) {
                @for (key of audioKeys(); track key) {
                  @if (key.startsWith('playbook:')) { <audio controls [src]="audioUrls()[key]"></audio> }
                }
              }
              @if (transcript(); as tr) {
                <pre class="cv-transcript" data-testid="content-transcript">{{ tr.transcriptText || t('admin.content.noTranscript') }}</pre>
              }
            </div>
          }
        }

        @case ('techstack') {
          <h3 class="cv-section">{{ label('techstack') }}</h3>
          @if (loading('techstack')) { <p class="muted">…</p> }
          <ul class="cv-list" data-testid="content-techstack-list">
            @for (k of techItems(); track k.id) {
              <li>{{ k.title }} · {{ k.topic }}</li>
            }
          </ul>
        }

        @case ('practice') {
          <h3 class="cv-section">{{ label('practice') }}</h3>
          @if (loading('practice')) { <p class="muted">…</p> }
          <h4 class="cv-sub">{{ t('admin.content.materials') }}</h4>
          <ul class="cv-list" data-testid="content-practice-materials">
            @for (m of materials(); track m.id) {
              <li>{{ m.folder ? '📁 ' : '' }}{{ m.name }}</li>
            }
          </ul>
          <h4 class="cv-sub">{{ t('admin.content.recordings') }}</h4>
          <ul class="cv-list" data-testid="content-practice-recordings">
            @for (r of recordings(); track r.id) {
              <li>
                {{ r.createdAt | date: 'short' }} · {{ r.durationSeconds }}s
                <button type="button" class="cv-link" [attr.data-testid]="'content-rec-play-' + r.id"
                  (click)="playRecording(r)">{{ t('admin.content.play') }}</button>
              </li>
            }
          </ul>
          @for (key of audioKeys(); track key) {
            @if (key.startsWith('practice:')) { <audio controls [src]="audioUrls()[key]"></audio> }
          }
        }

        @case ('mock') {
          <h3 class="cv-section">{{ label('mock') }}</h3>
          @if (loading('mock')) { <p class="muted">…</p> }
          <ul class="cv-list" data-testid="content-mock-list">
            @for (m of sessionsList(); track m.id) {
              <li>{{ m.title }} · {{ m.mode }} · {{ m.status }} · {{ m.answeredCount }}/{{ m.questionCount }}</li>
            }
          </ul>
        }

        @case ('analytics') {
          <h3 class="cv-section">{{ label('analytics') }}</h3>
          @if (loading('analytics')) { <p class="muted">…</p> }
          @if (dashboard(); as d) {
            <p data-testid="content-analytics-activity">
              {{ t('admin.content.practiceDays') }}: {{ d.activity.practiceDays }} ·
              {{ t('admin.content.sessionsThisWeek') }}: {{ d.activity.sessionsThisWeek }}
            </p>
            <h4 class="cv-sub">{{ t('admin.content.masteryByTopic') }}</h4>
            <ul class="cv-list" data-testid="content-analytics-mastery">
              @for (topic of d.mastery; track topic.topic) {
                <li>{{ topic.topic }}: {{ topic.mastered }}/{{ topic.total }}</li>
              }
            </ul>
          }
        }
      }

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
    .cv-tabs { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 16px; }
    .cv-tab {
      padding: 6px 12px; border-radius: 16px; border: 1px solid #cbd5e1; background: #fff;
      cursor: pointer; font-size: 13px;
    }
    .cv-tab.active { background: #1e293b; color: #fff; border-color: #1e293b; }
    .cv-section { margin: 18px 0 8px; }
    .cv-sub { margin: 12px 0 4px; font-size: 13px; }
    .cv-list { padding-left: 18px; font-size: 14px; }
    .cv-link {
      background: none; border: none; padding: 0; margin-left: 6px; color: #1d4ed8;
      cursor: pointer; text-decoration: underline; font-size: 13px;
    }
    .cv-detail { margin-top: 12px; padding: 10px; border: 1px solid #e2e8f0; border-radius: 8px; }
    .cv-transcript { white-space: pre-wrap; font-size: 12.5px; max-height: 260px; overflow: auto; }
    .cv-error { color: #dc2626; }
    .muted { opacity: 0.6; font-size: 13px; }
    audio { display: block; margin: 8px 0; max-width: 100%; }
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

  readonly areas = CONTENT_VIEW_AREAS;

  t = (key: string): string => this.i18n.t(key);
  i18nTf = (key: string, params: Record<string, string | number | null | undefined>): string =>
    this.i18n.tf(key, params);
  label = (area: ContentViewArea): string => this.i18n.t(CONTENT_VIEW_AREA_LABEL_KEY[area]);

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

  /** 当前分区与各分区数据。分区首次打开才请求。 */
  readonly tab = signal<ContentViewArea>('tracker');
  readonly loadingArea = signal<ContentViewArea | null>(null);
  readonly error = signal<string | null>(null);
  readonly applications = signal<Application[]>([]);
  readonly entries = signal<InterviewEntry[]>([]);
  readonly entryDetail = signal<InterviewDetail | null>(null);
  readonly transcript = signal<ContentViewTranscript | null>(null);
  readonly techItems = signal<KnowledgeItem[]>([]);
  readonly materials = signal<MaterialNodeDto[]>([]);
  readonly recordings = signal<RecordingDto[]>([]);
  readonly sessionsList = signal<MockSession[]>([]);
  readonly dashboard = signal<Dashboard | null>(null);

  /** 录音 Blob URL,键为 "playbook:<assetId>" 或 "practice:<recordingId>";离开视图即全部释放。 */
  readonly audioUrls = signal<Record<string, string>>({});
  readonly audioKeys = computed(() => Object.keys(this.audioUrls()));

  private readonly loaded = new Set<ContentViewArea>();
  private timer: ReturnType<typeof setInterval> | null = null;

  ngOnInit(): void {
    const s = this.session();
    if (!s) return;
    this.timer = setInterval(() => {
      this.now.set(Date.now());
      if (this.remainingMs() <= 0) this.finish(true);
    }, 1000);
    this.select(resolveContentViewArea(this.route.snapshot.queryParamMap.get('tab')));
  }

  ngOnDestroy(): void {
    if (this.timer) clearInterval(this.timer);
    this.releaseAudio();
    // 离开页面即撤销(尽力而为);会话已结束则不重复撤销
    if (this.sessions.session()) this.finish(false, true);
  }

  /** 切换分区;未加载过的分区才发请求。 */
  select(area: ContentViewArea): void {
    this.tab.set(area);
    if (this.loaded.has(area) || !this.sessions.session()) return;
    this.loadingArea.set(area);
    this.request(area).subscribe({
      next: () => { this.loaded.add(area); this.loadingArea.set(null); },
      error: (e: unknown) => this.onError(e)
    });
  }

  loading(area: ContentViewArea): boolean {
    return this.loadingArea() === area;
  }

  openEntry(entry: InterviewEntry): void {
    const token = this.token();
    if (!token) return;
    this.transcript.set(null);
    this.content.playbookEntry(token, entry.id).subscribe({
      next: (d) => this.entryDetail.set(d),
      error: (e: unknown) => this.onError(e)
    });
  }

  showTranscript(entryId: string, asset: InterviewAsset): void {
    const token = this.token();
    if (!token) return;
    this.content.playbookTranscript(token, entryId, asset.id).subscribe({
      next: (t) => this.transcript.set(t),
      error: (e: unknown) => this.onError(e)
    });
  }

  playPlaybookAudio(entryId: string, asset: InterviewAsset): void {
    const token = this.token();
    if (!token) return;
    this.fetchAudio(`playbook:${asset.id}`, this.content.playbookAudio(token, entryId, asset.id));
  }

  playRecording(rec: RecordingDto): void {
    const token = this.token();
    if (!token) return;
    this.fetchAudio(`practice:${rec.id}`, this.content.practiceRecordingAudio(token, rec.id));
  }

  back(): void {
    void this.router.navigateByUrl('/admin');
  }

  endSession(): void {
    this.finish(true);
  }

  private token(): string | null {
    return this.sessions.session()?.token ?? null;
  }

  private request(area: ContentViewArea): Observable<unknown> {
    const token = this.token() ?? '';
    switch (area) {
      case 'tracker':
        return this.content.trackerApplications(token).pipe(tap((p: Paged<Application>) => this.applications.set(p.items)));
      case 'playbook':
        return this.content.playbookEntries(token).pipe(tap((p: Paged<InterviewEntry>) => this.entries.set(p.items)));
      case 'techstack':
        return this.content.techStackItems(token).pipe(tap((p: Paged<KnowledgeItem>) => this.techItems.set(p.items)));
      case 'practice':
        return this.content.practiceMaterials(token).pipe(
          tap((m) => this.materials.set(m)),
          switchMap(() => this.content.practiceRecordings(token)),
          tap((r) => this.recordings.set(r))
        );
      case 'mock':
        return this.content.mockSessions(token).pipe(tap((p: Paged<MockSession>) => this.sessionsList.set(p.items)));
      case 'analytics':
        return this.content.analyticsDashboard(token).pipe(tap((d) => this.dashboard.set(d)));
    }
  }

  private fetchAudio(key: string, request: Observable<Blob>): void {
    request.subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const prev = this.audioUrls()[key];
        if (prev) URL.revokeObjectURL(prev);
        this.audioUrls.update((m) => ({ ...m, [key]: url }));
      },
      error: (e: unknown) => this.onError(e)
    });
  }

  private releaseAudio(): void {
    for (const url of Object.values(this.audioUrls())) URL.revokeObjectURL(url);
    this.audioUrls.set({});
  }

  private onError(e: unknown): void {
    const err = e as { status?: number; message?: string };
    this.loadingArea.set(null);
    if (err?.status === 401) this.finish(true);
    else this.error.set(err?.message ?? this.t('admin.content.loadFailed'));
  }

  /**
   * 结束会话:清内存令牌并释放录音 URL;撤销授权。
   * navigateBack=true 时提示并返回管理后台(过期 / 401 / 主动结束)。
   */
  private finish(navigateBack: boolean, silent = false): void {
    const s = this.sessions.session();
    this.sessions.clear();
    if (this.timer) { clearInterval(this.timer); this.timer = null; }
    this.releaseAudio();
    this.applications.set([]);
    this.entryDetail.set(null);
    this.transcript.set(null);
    this.techItems.set([]);
    this.materials.set([]);
    this.recordings.set([]);
    this.sessionsList.set([]);
    this.dashboard.set(null);
    if (s) {
      this.adminApi.revokeContentAccess(s.grantId).subscribe({ error: () => undefined });
    }
    if (!silent && navigateBack) {
      this.snack.open(this.t('admin.content.ended'), undefined, { duration: 4000 });
      void this.router.navigateByUrl('/admin');
    }
  }
}
