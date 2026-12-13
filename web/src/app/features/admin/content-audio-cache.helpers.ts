import { Observable } from 'rxjs';

/**
 * 管理员内容查看的录音回放缓存(S09)。纯 TS、无 Angular 依赖,便于 Jest 用假录音源单测。
 *
 * - 音频以 Blob 取回(带授权头),这里把 Blob 转成 Blob URL 供 <audio> 播放。
 * - 同一键再次加载时先释放旧 URL,避免泄漏。
 * - releaseAll()(离开视图 / 结束查看)后才到达的旧请求,直接释放其 URL、不落库,
 *   防止授权结束后仍残留可播放的地址。
 */
export interface AudioUrlSink {
  create(blob: Blob): string;
  revoke(url: string): void;
}

const BROWSER_SINK: AudioUrlSink = {
  create: (blob) => URL.createObjectURL(blob),
  revoke: (url) => URL.revokeObjectURL(url)
};

export class ContentAudioCache {
  private readonly urls = new Map<string, string>();
  private generation = 0;

  constructor(private readonly sink: AudioUrlSink = BROWSER_SINK) {}

  /**
   * 以 request 取回音频并缓存为 Blob URL;完成时发出该 URL。
   * 若期间已 releaseAll(),则丢弃结果(不创建 URL、不发出值)。
   */
  load(key: string, request: Observable<Blob>): Observable<string> {
    const gen = this.generation;
    return new Observable<string>((subscriber) => {
      const sub = request.subscribe({
        next: (blob) => {
          if (gen !== this.generation) return;
          const url = this.sink.create(blob);
          const prev = this.urls.get(key);
          if (prev !== undefined) this.sink.revoke(prev);
          this.urls.set(key, url);
          subscriber.next(url);
        },
        error: (e: unknown) => subscriber.error(e),
        complete: () => subscriber.complete()
      });
      return () => sub.unsubscribe();
    });
  }

  get(key: string): string | undefined {
    return this.urls.get(key);
  }

  keys(): string[] {
    return [...this.urls.keys()];
  }

  /** 当前所有键到 URL 的快照(供信号使用)。 */
  snapshot(): Record<string, string> {
    return Object.fromEntries(this.urls);
  }

  /** 释放全部 URL,并使所有在途加载失效。 */
  releaseAll(): void {
    for (const url of this.urls.values()) this.sink.revoke(url);
    this.urls.clear();
    this.generation++;
  }
}
