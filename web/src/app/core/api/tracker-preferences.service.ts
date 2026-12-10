import { Injectable, inject, signal } from '@angular/core';
import { Observable, catchError, forkJoin, map, of, switchMap, tap } from 'rxjs';

import { TrackerApi, ApplicationQuestionDto } from './tracker-api.service';
import { AuthService } from '../auth/auth.service';
import {
  EnsureState, hasLegacyGhostingHidden, mergeFavoriteIds, parseLegacyGoal, parseStringArray,
  shouldAttemptImport, shouldEnsureLoad, shouldImportPreferences,
} from './tracker-preferences.helpers';

/** 票73 / S16:偏好的默认值(与后端 TrackerPreference 默认一致)。 */
const DEFAULT_STALE_DAYS = 14;
const DEFAULT_WEEKLY_GOAL = 5;
/** 偏好保存的防抖间隔:连续调整只发最后一次。 */
const SAVE_DEBOUNCE_MS = 400;
/** 旧版每周目标 localStorage 键(仅用于一次性导入与展示初值)。 */
const LEGACY_GOAL_KEY = 'yi-tracker-weekly-goal';
const PREFS_IMPORTED_KEY = 'yi.trackerPrefsImported';

/** 票73 / S16:读取旧每周目标作为未导入前的展示初值;读不到则默认 5。 */
function initialWeeklyGoal(): number {
  try {
    const legacy = parseLegacyGoal(localStorage.getItem(LEGACY_GOAL_KEY));
    const imported = localStorage.getItem(PREFS_IMPORTED_KEY) === '1';
    if (legacy !== null && !imported) return legacy;
  } catch { /* 忽略:退回默认 */ }
  return DEFAULT_WEEKLY_GOAL;
}

/**
 * Tracker 收藏 + 按投递自备问题的**单一读写路径**(COD-10a/票14)。
 *
 * 此前这两类数据只有 localStorage,且收藏在列表组件与详情弹窗各有一套
 * 独立实现读写同一 key(yi-tracker-favorites),状态可分叉。现在:
 *   - 真源 = Jobs 后端(application_favorites / application_questions 两表);
 *   - 列表与详情都只经本服务读写 —— 收藏信号是全应用一份,详情里切换
 *     收藏,列表立即同步,不再有第二份状态;
 *   - 首次加载时把本地已有数据一次性导入后端(迁移式导入,见下)。
 *
 * 导入与本地键的处置(不丢数据原则):
 *   - 导入成功后打标(yi-tracker-favorites-imported / yi-tracker-questions-imported-{id}),
 *     后续加载不再重复发起导入;后端导入本身也幂等(收藏按 (UserId, ApplicationId)
 *     去重、自备问题按正文去重),双保险 —— 即使标记丢失,重复导入也不会产生重复行;
 *   - 本地旧键**保留不清除**:后端数据成为真源后它们不再被读取,留作用户本地的
 *     最后一份兜底副本;清除没有任何收益,保留零风险(展示只读后端)。
 *
 * 票82 同型修正(与 TechStackLocalService 同口径):一次性闩锁改为
 * 「失败不闩锁(回 idle 下次重试)+ 按账号闩锁(换账号重载)+ 未登录不触发」,
 * 旧实现失败也置 loaded 且不认账号,同一 SPA 会话内导入永不重试、
 * 换账号看到上一账号的收藏残留。
 */
@Injectable({ providedIn: 'root' })
export class TrackerPreferencesService {
  private readonly trackerApi = inject(TrackerApi);
  private readonly auth = inject(AuthService);

  private static readonly FAV_KEY = 'yi-tracker-favorites';
  private static readonly FAV_IMPORTED_KEY = 'yi-tracker-favorites-imported';
  private static readonly QUESTION_KEY_PREFIX = 'yi-tracker-questions-';
  private static readonly QUESTION_IMPORTED_PREFIX = 'yi-tracker-questions-imported-';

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
  /** 每周投递目标。账号级,默认 5。未导入前展示旧 localStorage 值。 */
  readonly weeklyGoal = signal<number>(initialWeeklyGoal());
  /** 幽灵横幅「不再提示」的投递 id(账号级,按投递)。 */
  readonly ghostingDismissed = signal<Set<string>>(new Set());

  private prefsState: EnsureState = 'idle';
  private prefsUserId: string | null = null;
  private prefsVersion: number | undefined = undefined;
  private saveTimer: ReturnType<typeof setTimeout> | null = null;
  private saveDirty = false;

  /**
   * 首次调用时:(本地有旧数据且未导入过)先一次性导入 → 读后端偏好与「不再提示」。
   * 导入只补缺失值(后端保证);失败不闩锁,下次进 Tracker 自动重试(票82 口径)。
   */
  ensurePreferencesLoaded(): void {
    const uid = this.auth.user()?.id ?? null;
    if (!shouldEnsureLoad(this.prefsState, this.prefsUserId, uid)) return;
    this.prefsState = 'loading';
    let complete = true;

    const legacyGoal = this.readLegacyGoal();
    const legacyHidden = this.readLegacyGhostingHidden();
    const needImport = shouldImportPreferences(uid !== null, this.isImported(PREFS_IMPORTED_KEY), legacyGoal, legacyHidden);
    const importStep$: Observable<unknown> = needImport
      ? this.trackerApi.importPreferences({ weeklyGoal: legacyGoal, ghostingDismissed: [] }).pipe(
          tap(() => this.markImported(PREFS_IMPORTED_KEY)),
          catchError(() => { complete = false; return of(null); })
        )
      : of(null);

    importStep$.pipe(
      switchMap(() => forkJoin({
        prefs: this.trackerApi.getPreferences(),
        dismissed: this.trackerApi.listGhostingDismissals(),
      })),
    ).subscribe({
      next: ({ prefs, dismissed }) => {
        this.staleDays.set(prefs.staleDays);
        // 用户在加载途中已改过目标(待保存)时不被服务端旧值覆盖
        if (!this.saveDirty) this.weeklyGoal.set(prefs.weeklyGoal);
        this.prefsVersion = prefs.version;
        this.ghostingDismissed.set(new Set(dismissed));
        if (complete && uid !== null && (this.auth.user()?.id ?? null) === uid) {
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
    this.trackerApi.putPreferences({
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
      this.trackerApi.addGhostingDismissal(id).subscribe({
        error: () => {
          const back = new Set(this.ghostingDismissed());
          back.delete(id);
          this.ghostingDismissed.set(back);
        },
      });
    }
  }

  private readLegacyGoal(): number | null {
    try { return parseLegacyGoal(localStorage.getItem(LEGACY_GOAL_KEY)); } catch { return null; }
  }

  private readLegacyGhostingHidden(): boolean {
    try { return hasLegacyGhostingHidden(localStorage.getItem('yi.ghostingDismissed')); } catch { return false; }
  }

  /**
   * 首次调用时:读后端收藏 → (未导入过且本地有旧数据时)一次性导入 → 以后端为准刷新。
   * 票82:发起由 shouldEnsureLoad 判定;本轮完整结束才闩锁 loaded,
   * 导入失败/后端不可达回 idle,下次进 Tracker 自动重试。
   */
  ensureFavoritesLoaded(): void {
    const uid = this.auth.user()?.id ?? null;
    if (!shouldEnsureLoad(this.favoritesState, this.favoritesUserId, uid)) return;
    this.favoritesState = 'loading';
    let complete = true;

    this.trackerApi.listFavorites().pipe(
      switchMap((rows) => {
        const serverIds = rows.map((r) => r.applicationId);
        const local = this.readLocalFavorites();
        if (!shouldAttemptImport(uid !== null,
          this.isImported(TrackerPreferencesService.FAV_IMPORTED_KEY), local.length)) {
          return of(serverIds);
        }
        return this.trackerApi.importFavorites(local).pipe(
          tap(() => this.markImported(TrackerPreferencesService.FAV_IMPORTED_KEY)),
          switchMap(() => this.trackerApi.listFavorites()),
          map((rows2) => rows2.map((r) => r.applicationId)),
          // 导入失败:不打标、不闩锁(下次加载重试),本次展示先用「后端 ∪ 本地」不丢数据
          catchError(() => {
            complete = false;
            return of(mergeFavoriteIds(serverIds, local));
          })
        );
      }),
      // 后端不可达:回落本地旧数据展示(不打标、不闩锁、不冒充已同步)
      catchError(() => {
        complete = false;
        return of(this.readLocalFavorites());
      })
    ).subscribe((ids) => {
      this.favorites.set(new Set(ids));
      if (complete && uid !== null && (this.auth.user()?.id ?? null) === uid) {
        this.favoritesUserId = uid;
        this.favoritesState = 'loaded';
      } else {
        this.favoritesState = 'idle';
      }
    });
  }

  /** 切换收藏:乐观更新共享信号,后端失败回滚。返回切换后是否为收藏。 */
  toggleFavorite(id: string): boolean {
    const adding = !this.favorites().has(id);
    const next = new Set(this.favorites());
    if (adding) next.add(id); else next.delete(id);
    this.favorites.set(next);

    const req = adding
      ? this.trackerApi.addFavorite(id)
      : this.trackerApi.removeFavorite(id);
    req.subscribe({
      error: () => {
        const back = new Set(this.favorites());
        if (adding) back.delete(id); else back.add(id);
        this.favorites.set(back);
      }
    });
    return adding;
  }

  /**
   * 读某条投递的自备问题(后端为准)。未导入过且本地有旧数据时先一次性导入再读回,
   * 调用方拿到的是导入后的完整列表(对账即以此列表条数为准)。
   */
  loadQuestions(applicationId: string): Observable<ApplicationQuestionDto[]> {
    const importedKey = TrackerPreferencesService.QUESTION_IMPORTED_PREFIX + applicationId;
    const local = this.readLocalQuestions(applicationId);
    // 票82:未登录不尝试导入(本方法无闩锁,失败本就下次打开重试,口径不变)
    if (!shouldAttemptImport(this.auth.user() !== null, this.isImported(importedKey), local.length)) {
      return this.trackerApi.listQuestions(applicationId);
    }
    return this.trackerApi.importQuestions(applicationId, local).pipe(
      tap(() => this.markImported(importedKey)),
      switchMap(() => this.trackerApi.listQuestions(applicationId)),
      // 导入失败:不打标(下次打开重试),本次仍读后端已有的部分
      catchError(() => this.trackerApi.listQuestions(applicationId))
    );
  }

  addQuestion(applicationId: string, text: string): Observable<{ id: string }> {
    return this.trackerApi.addQuestion(applicationId, text);
  }

  deleteQuestion(applicationId: string, questionId: string): Observable<void> {
    return this.trackerApi.deleteQuestion(applicationId, questionId);
  }

  // ---------- localStorage 旧数据读取(仅导入用,展示永不读这里) ----------

  private readLocalFavorites(): string[] {
    try {
      return parseStringArray(localStorage.getItem(TrackerPreferencesService.FAV_KEY));
    } catch { return []; }
  }

  private readLocalQuestions(applicationId: string): string[] {
    try {
      return parseStringArray(
        localStorage.getItem(TrackerPreferencesService.QUESTION_KEY_PREFIX + applicationId));
    } catch { return []; }
  }

  private isImported(key: string): boolean {
    try { return localStorage.getItem(key) === '1'; } catch { return false; }
  }

  private markImported(key: string): void {
    try { localStorage.setItem(key, '1'); } catch { /* 忽略:后端导入幂等,丢标只是下次多一次空导入 */ }
  }
}
