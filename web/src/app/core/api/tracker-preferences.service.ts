import { Injectable, inject, signal } from '@angular/core';
import { Observable, forkJoin } from 'rxjs';

import { ApplicationQuestionDto, JobsApiService } from './jobs-api.service';
import { AuthService } from '../auth/auth.service';
import { EnsureState, shouldEnsureLoad } from './tracker-preferences.helpers';

/** 票73 / S16:偏好的默认值(与后端 TrackerPreference 默认一致)。 */
const DEFAULT_STALE_DAYS = 14;
const DEFAULT_WEEKLY_GOAL = 5;
/** 偏好保存的防抖间隔:连续调整只发最后一次。 */
const SAVE_DEBOUNCE_MS = 400;

/**
 * Tracker 收藏 + 按投递自备问题的**单一读写路径**(COD-10a/票14)。
 *
 * 旧版 localStorage 数据已在 S30 Part B 移除一次性导入(旧键不再读取)。
 * 真源 = Jobs 后端(application_favorites / application_questions 两表);
 * 列表与详情都只经本服务读写 —— 收藏信号是全应用一份。
 *
 * 票82 同型修正(与 TechStackLocalService 同口径):一次性闩锁改为
 * 「失败不闩锁(回 idle 下次重试)+ 按账号闩锁(换账号重载)+ 未登录不触发」,
 * 旧实现失败也置 loaded 且不认账号,同一 SPA 会话内导入永不重试、
 * 换账号看到上一账号的收藏残留。
 */
@Injectable({ providedIn: 'root' })
export class TrackerPreferencesService {
  private readonly jobsApi = inject(JobsApiService);
  private readonly auth = inject(AuthService);

  /** 全应用唯一一份收藏状态(列表与详情共用)。 */
  readonly favorites = signal<Set<string>>(new Set());

  private favoritesState: EnsureState = 'idle';
  /** favoritesState==='loaded' 时对应的用户(票82:换账号必须重载)。 */
  private favoritesUserId: string | null = null;

  isFavorite(id: string): boolean {
    return this.favorites().has(id);
  }

  // ---------- 票73 / S16:账号级偏好(停滞阈值、每周目标)与「不再提示」 ----------

  /** 停滞阈值(天)。账号级,默认 14;后端区间 3–90。 */
  readonly staleDays = signal<number>(DEFAULT_STALE_DAYS);
  /** 每周投递目标。账号级,默认 5。 */
  readonly weeklyGoal = signal<number>(DEFAULT_WEEKLY_GOAL);
  /** 幽灵横幅「不再提示」的投递 id(账号级,按投递)。 */
  readonly ghostingDismissed = signal<Set<string>>(new Set());

  private prefsState: EnsureState = 'idle';
  private prefsUserId: string | null = null;
  private prefsVersion: number | undefined = undefined;
  private saveTimer: ReturnType<typeof setTimeout> | null = null;
  private saveDirty = false;

  /** 首次调用时读后端偏好与「不再提示」。失败回 idle,下次进 Tracker 自动重试(票82 口径)。 */
  ensurePreferencesLoaded(): void {
    const uid = this.auth.user()?.id ?? null;
    if (!shouldEnsureLoad(this.prefsState, this.prefsUserId, uid)) return;
    this.prefsState = 'loading';

    forkJoin({
      prefs: this.jobsApi.getPreferences(),
      dismissed: this.jobsApi.listGhostingDismissals(),
    }).subscribe({
      next: ({ prefs, dismissed }) => {
        this.staleDays.set(prefs.staleDays);
        // 用户在加载途中已改过目标(待保存)时不被服务端旧值覆盖
        if (!this.saveDirty) this.weeklyGoal.set(prefs.weeklyGoal);
        this.prefsVersion = prefs.version;
        this.ghostingDismissed.set(new Set(dismissed));
        if (uid !== null && (this.auth.user()?.id ?? null) === uid) {
          this.prefsUserId = uid;
          this.prefsState = 'loaded';
        } else {
          this.prefsState = 'idle';
        }
      },
      error: () => { this.prefsState = 'idle'; },
    });
  }

  /** 设置停滞阈值:立即更新信号(界面即时生效),保存防抖。调用方负责校验区间。 */
  setStaleDays(n: number): void {
    this.staleDays.set(n);
    this.scheduleSave();
  }

  /** 设置每周目标:立即更新信号,保存防抖。调用方负责校验区间。 */
  setWeeklyGoal(n: number): void {
    this.weeklyGoal.set(n);
    this.scheduleSave();
  }

  /** 立即提交尚未发出的偏好修改(组件销毁前调用,避免防抖窗口内丢失)。 */
  flushPreferences(): void {
    if (this.saveTimer) { clearTimeout(this.saveTimer); this.saveTimer = null; }
    if (this.saveDirty) this.sendPreferences();
  }

  private scheduleSave(): void {
    this.saveDirty = true;
    if (this.saveTimer) clearTimeout(this.saveTimer);
    this.saveTimer = setTimeout(() => {
      this.saveTimer = null;
      this.sendPreferences();
    }, SAVE_DEBOUNCE_MS);
  }

  private sendPreferences(): void {
    this.saveDirty = false;
    this.jobsApi.putPreferences({
      staleDays: this.staleDays(),
      weeklyGoal: this.weeklyGoal(),
      version: this.prefsVersion,
    }).subscribe({
      next: (p) => { this.prefsVersion = p.version; },
      // 冲突或失败:以服务端为准,重新读取(口径同收藏的回滚,不静默保留不一致状态)
      error: () => {
        this.prefsState = 'idle';
        this.prefsUserId = null;
        this.ensurePreferencesLoaded();
      },
    });
  }

  /** 幽灵横幅「不再提示」:按投递写入后端;界面先行,失败回滚。 */
  dismissGhosting(applicationIds: readonly string[]): void {
    if (applicationIds.length === 0) return;
    const next = new Set(this.ghostingDismissed());
    for (const id of applicationIds) next.add(id);
    this.ghostingDismissed.set(next);
    for (const id of applicationIds) {
      this.jobsApi.addGhostingDismissal(id).subscribe({
        error: () => {
          const back = new Set(this.ghostingDismissed());
          back.delete(id);
          this.ghostingDismissed.set(back);
        },
      });
    }
  }

  /** 首次调用时读后端收藏。失败回 idle,下次进 Tracker 自动重试(票82 口径)。 */
  ensureFavoritesLoaded(): void {
    const uid = this.auth.user()?.id ?? null;
    if (!shouldEnsureLoad(this.favoritesState, this.favoritesUserId, uid)) return;
    this.favoritesState = 'loading';

    this.jobsApi.listFavorites().subscribe({
      next: (rows) => {
        this.favorites.set(new Set(rows.map((r) => r.applicationId)));
        if (uid !== null && (this.auth.user()?.id ?? null) === uid) {
          this.favoritesUserId = uid;
          this.favoritesState = 'loaded';
        } else {
          this.favoritesState = 'idle';
        }
      },
      error: () => { this.favoritesState = 'idle'; },
    });
  }

  /** 切换收藏:乐观更新共享信号,后端失败回滚。返回切换后是否为收藏。 */
  toggleFavorite(id: string): boolean {
    const adding = !this.favorites().has(id);
    const next = new Set(this.favorites());
    if (adding) next.add(id); else next.delete(id);
    this.favorites.set(next);

    const req = adding
      ? this.jobsApi.addFavorite(id)
      : this.jobsApi.removeFavorite(id);
    req.subscribe({
      error: () => {
        const back = new Set(this.favorites());
        if (adding) back.delete(id); else back.add(id);
        this.favorites.set(back);
      }
    });
    return adding;
  }

  /** 读某条投递的自备问题(后端为准)。 */
  loadQuestions(applicationId: string): Observable<ApplicationQuestionDto[]> {
    return this.jobsApi.listQuestions(applicationId);
  }

  addQuestion(applicationId: string, text: string): Observable<{ id: string }> {
    return this.jobsApi.addQuestion(applicationId, text);
  }

  deleteQuestion(applicationId: string, questionId: string): Observable<void> {
    return this.jobsApi.deleteQuestion(applicationId, questionId);
  }
}
