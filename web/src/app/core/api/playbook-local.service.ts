import { Injectable, inject, signal } from '@angular/core';
import { EMPTY, Observable, catchError, finalize, map, of } from 'rxjs';

import { ApiClient } from './api-client';
import { AuthService } from '../auth/auth.service';
import {
  EnsureState, PlaybookStarStory, StarStoryDto,
  shouldEnsureLoad, shouldStartStorySaveFor, toLocalStory,
} from './playbook-local.helpers';

/**
 * Playbook STAR 故事库的**单一读写路径**(COD-10b/票15)。
 *
 * 真源 = Interviews 后端(star_stories 表),本服务信号是全应用一份。
 * S30 Part B 已移除一次性 localStorage 导入(pb.starStories / 历史复盘 / 粘贴材料),
 * 旧键不再读取;后端不可达时保持空列表、不闩锁,下次进页面重试。
 *
 * 票82 口径:失败不闩锁(回 idle 下次重试)+ 按账号闩锁(换账号重载)+ 未登录不触发。
 */
@Injectable({ providedIn: 'root' })
export class PlaybookLocalService {
  private readonly api = inject(ApiClient);
  private readonly auth = inject(AuthService);

  /** 全应用唯一一份故事库状态(Playbook 列表页消费)。 */
  readonly starStories = signal<PlaybookStarStory[]>([]);

  private storiesState: EnsureState = 'idle';
  /** storiesState==='loaded' 时对应的用户(票82:换账号必须重载)。 */
  private storiesUserId: string | null = null;

  /**
   * 首次调用:读后端故事。票82:发起由 shouldEnsureLoad 判定;成功才闩锁 loaded,失败回 idle 重试。
   */
  ensureStarStoriesLoaded(): void {
    const uid = this.auth.user()?.id ?? null;
    if (!shouldEnsureLoad(this.storiesState, this.storiesUserId, uid)) return;
    this.storiesState = 'loading';

    this.api.get<StarStoryDto[]>('/api/interviews/star-stories')
      .pipe(catchError(() => of(null)))
      .subscribe((rows) => {
        if (rows === null) {
          this.storiesState = 'idle';
          return;
        }
        this.starStories.set(rows.map(toLocalStory));
        if (uid !== null && (this.auth.user()?.id ?? null) === uid) {
          this.storiesUserId = uid;
          this.storiesState = 'loaded';
        } else {
          this.storiesState = 'idle';
        }
      });
  }

  /** 票78:保存在飞的 clientId 集合(服务级守卫,防同故事同帧连发双 PUT)。 */
  private readonly storySavesInFlight = new Set<string>();

  /**
   * 保存一个故事:乐观更新信号,后端 PUT 失败则回读后端真源纠正。
   * 票78:改为返回 Observable(同票92 removeCategory 先例)—— 调用方订阅后
   * 才真正发起,并在结算时释放自己的组件级守卫;同一 clientId 已有保存在
   * 飞时直接返回 EMPTY(不重复发 PUT,后端 upsert 收敛是第二道防线)。
   */
  saveStory(story: PlaybookStarStory): Observable<unknown> {
    if (!shouldStartStorySaveFor(this.storySavesInFlight, story.id)) return EMPTY;
    this.storySavesInFlight.add(story.id);

    const list = [...this.starStories()];
    const idx = list.findIndex((x) => x.id === story.id);
    if (idx >= 0) list[idx] = story; else list.push(story);
    this.starStories.set(list);

    return this.api.put(`/api/interviews/star-stories/${encodeURIComponent(story.id)}`, {
      title: story.title, situation: story.situation, task: story.task,
      action: story.action, result: story.result, tags: story.tags,
    }).pipe(
      catchError(() => { this.reloadStories(); return of(null); }),
      finalize(() => this.storySavesInFlight.delete(story.id))
    );
  }

  /** 删除一个故事:乐观移除,后端 DELETE 失败则回读纠正。★ 票111 段3(I05):带本地所持故事行版本作 If-Match 钉版(无版本则不带,兼容)。 */
  deleteStory(clientId: string): void {
    const version = this.starStories().find((x) => x.id === clientId)?.version;
    this.starStories.set(this.starStories().filter((x) => x.id !== clientId));
    this.api.delete(`/api/interviews/star-stories/${encodeURIComponent(clientId)}`, ApiClient.ifMatch(version))
      .subscribe({ error: () => this.reloadStories() });
  }

  // ---------- 内部 ----------

  private reloadStories(): void {
    this.api.get<StarStoryDto[]>('/api/interviews/star-stories')
      .pipe(catchError(() => of([] as StarStoryDto[])))
      .subscribe((rows) => this.starStories.set((rows ?? []).map(toLocalStory)));
  }
}
