import { Injectable, inject, signal } from '@angular/core';
import { Observable, Subject, catchError, of, switchMap, throwError } from 'rxjs';

import { ApiClient } from './api-client';
import { AuthService } from '../auth/auth.service';
import {
  CustomCategoryDto, EnsureState, shouldEnsureLoad, validateCategoryName,
} from './techstack-local.helpers';

/**
 * Tech Stack 自定义分类的**单一读写路径**(COD-10c/票16,口径同票14
 * TrackerPreferencesService)。真源 = Knowledge 后端(custom-categories CRUD);
 * 分类信号是全应用唯一一份(Tech Stack 页与分类弹窗共用)。
 *
 * S30 Part B 已移除一次性 localStorage 导入(ts.customCategories / ts.reviewActivity),
 * 旧键不再读取。后端不可达时保持空列表、不闩锁,下次进页面重试。
 *
 * 票82 口径:失败不闩锁;按账号闩锁(换账号重载);未登录不触发。
 */
@Injectable({ providedIn: 'root' })
export class TechStackLocalService {
  private readonly api = inject(ApiClient);
  private readonly auth = inject(AuthService);

  /** 全应用唯一一份自定义分类状态(名字列表,录入序)。 */
  readonly customCategories = signal<string[]>([]);

  /**
   * 票84:分类删除成功事件(被删名)。分类管理器在删除落服务端后发出,
   * Tech Stack 页订阅后即时把本地条目/chip 同步回落 Uncategorized ——
   * 旧实现只有弹窗自己的列表副本更新,背后页面要等关弹窗重拉、Topic
   * chips 更是要整页刷新才消失(F4)。
   */
  readonly categoryDeleted$ = new Subject<string>();

  /**
   * 票84:登记一次已成功的分类删除 —— 本服务自己的 customCategories
   * 信号先摘名(count>0 的分类若同时是自定义行,不摘会在重开管理器时
   * 复活;只动本地信号,不多发请求),再广播给页面做条目/chip 同步。
   */
  notifyCategoryDeleted(name: string): void {
    this.customCategories.update((list) =>
      list.filter((x) => x.toLowerCase() !== name.toLowerCase()));
    this.categoryDeleted$.next(name);
  }

  /**
   * 票84 邻居:分类改名成功事件 —— 与删分类同病(弹窗只更新自己列表,
   * 背后条目卡靠关弹窗 load() 恢复、Topic chips 不重拉恒旧名),同一通道
   * 同步。改名链路本身(请求/确认/合并语义)不动,只补本地呈现同步。
   */
  readonly categoryRenamed$ = new Subject<{ oldName: string; newName: string }>();

  /** 登记一次已成功的改名:customCategories 信号原位改名(合并时摘旧名)后广播。 */
  notifyCategoryRenamed(oldName: string, newName: string): void {
    this.customCategories.update((list) => {
      if (!list.some((x) => x.toLowerCase() === oldName.toLowerCase())) return list;
      const rest = list.filter((x) => x.toLowerCase() !== oldName.toLowerCase());
      return rest.some((x) => x.toLowerCase() === newName.toLowerCase())
        ? rest : [...rest, newName];
    });
    this.categoryRenamed$.next({ oldName, newName });
  }

  private state: EnsureState = 'idle';
  /** state==='loaded' 时对应的用户(票82:换账号必须重载)。 */
  private loadedUserId: string | null = null;

  /**
   * 首次调用:读后端分类。票82:是否发起由 shouldEnsureLoad 判定;
   * 成功才闩锁 loaded;失败回 idle,下次进页面重试。
   */
  ensureLoaded(): void {
    const uid = this.auth.user()?.id ?? null;
    if (!shouldEnsureLoad(this.state, this.loadedUserId, uid)) return;
    this.state = 'loading';

    this.api.get<CustomCategoryDto[]>('/api/knowledge/custom-categories')
      .pipe(catchError(() => of(null)))
      .subscribe((cats) => {
        if (cats === null) {
          this.state = 'idle';
          return;
        }
        this.customCategories.set(cats.map((c) => c.name));
        if (uid !== null && (this.auth.user()?.id ?? null) === uid) {
          this.loadedUserId = uid;
          this.state = 'loaded';
        } else {
          this.state = 'idle';
        }
      });
  }

  /**
   * 新增空分类:乐观更新信号,后端 PUT 成功才算数。
   * 票83:返回可订阅结果 —— 失败时回读后端真源纠正乐观信号 **并把错误
   * 透传给调用方显示**(旧实现 subscribe 只 reload、吞掉错误,分类管理器
   * 又无条件把名字加进弹窗列表 → 假成功、刷新即失,D4b)。
   * 提交前先跑纯校验 validateCategoryName(与后端 100 上限同口径):
   * 不合法直接以带 validation 的错误拒,不发请求。
   */
  addCategory(name: string): Observable<void> {
    const n = name.trim();
    const v = validateCategoryName(n);
    if (!v.valid) {
      return throwError(() => Object.assign(
        new Error(v.reason === 'tooLong' ? 'Category name too long' : 'Category name is empty'),
        { validation: v }));
    }
    if (!this.customCategories().some((x) => x.toLowerCase() === n.toLowerCase())) {
      this.customCategories.update((list) => [...list, n]);
    }
    return this.api.put<void>(`/api/knowledge/custom-categories/${encodeURIComponent(n)}`)
      .pipe(catchError((e: unknown) => {
        this.reloadCategories();
        return throwError(() => e);
      }));
  }

  /**
   * 删除空分类:乐观移除,后端 DELETE 失败则回读纠正。
   * 票92:改为返回 Observable 供调用方订阅并在结算时释放提交守卫
   * (错误已被 catchError 收敛为正常完成,调用方无需再处理 error)。
   */
  removeCategory(name: string): Observable<void> {
    this.customCategories.update((list) =>
      list.filter((x) => x.toLowerCase() !== name.toLowerCase()));
    return this.api.delete<void>(`/api/knowledge/custom-categories/${encodeURIComponent(name)}`)
      .pipe(catchError(() => {
        this.reloadCategories();
        return of(undefined);
      }));
  }

  /**
   * 空分类改名(有条目的分类改名仍走既有 topics/rename,不经此处)。
   * 票83:与 addCategory 同口径 —— 先纯校验新名;请求改 **PUT 新名先行、
   * 成功后再 DELETE 旧名**(旧顺序 DELETE 先行、PUT 失败时旧名已删 =
   * 改名失败顺带丢数据);失败回读纠正乐观信号并透传错误给调用方显示,
   * 不再吞错假成功。
   */
  renameCategory(oldName: string, newName: string): Observable<void> {
    const n = newName.trim();
    const v = validateCategoryName(n);
    if (!v.valid) {
      return throwError(() => Object.assign(
        new Error(v.reason === 'tooLong' ? 'Category name too long' : 'Category name is empty'),
        { validation: v }));
    }
    // 同名(大小写不敏感)= 无操作:不能走 PUT 后 DELETE,会把自己删掉
    if (oldName.toLowerCase() === n.toLowerCase()) return of(undefined);
    this.customCategories.update((list) => {
      const rest = list.filter((x) => x.toLowerCase() !== oldName.toLowerCase());
      // 合并改名(目标已存在)时不重复加同名行
      return rest.some((x) => x.toLowerCase() === n.toLowerCase())
        ? rest : [...rest, n];
    });
    return this.api.put<void>(`/api/knowledge/custom-categories/${encodeURIComponent(n)}`)
      .pipe(
        switchMap(() => this.api.delete<void>(
          `/api/knowledge/custom-categories/${encodeURIComponent(oldName)}`)),
        catchError((e: unknown) => {
          this.reloadCategories();
          return throwError(() => e);
        }),
      );
  }

  // ---------- 内部 ----------

  private reloadCategories(): void {
    this.api.get<CustomCategoryDto[]>('/api/knowledge/custom-categories')
      .pipe(catchError(() => of([] as CustomCategoryDto[])))
      .subscribe((rows) => this.customCategories.set((rows ?? []).map((c) => c.name)));
  }
}
