import { Injectable, signal } from '@angular/core';

/** 一次管理员内容查看会话。只放内存,页面刷新即失效(不落 localStorage)。 */
export interface ContentViewerSession {
  grantId: string;
  targetUserId: string;
  targetLabel: string;
  token: string;
  reason: string;
  /** 授权到期时间(epoch ms)。 */
  expiresAt: number;
}

@Injectable({ providedIn: 'root' })
export class ContentViewerSessionService {
  private readonly current = signal<ContentViewerSession | null>(null);
  readonly session = this.current.asReadonly();

  start(session: ContentViewerSession): void {
    this.current.set(session);
  }

  clear(): void {
    this.current.set(null);
  }
}
