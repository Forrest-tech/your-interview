import { describe, expect, it } from '@jest/globals';
import { ContentViewerSessionService } from './content-viewer-session.service';

/**
 * S09:管理员查看会话只放内存(不写 localStorage),结束即清空。
 * (HTTP 上下文与拦截器路径依赖 Angular 运行时,Jest 只做 @angular 替身,由 ng build 与活体验证覆盖。)
 */
describe('ContentViewerSessionService', () => {
  it('keeps the grant in memory and clears it on demand', () => {
    const sessions = new ContentViewerSessionService();
    sessions.start({
      grantId: 'g1', targetUserId: 'u1', targetLabel: 'Ann', token: 'tok', reason: 'twelve chars', expiresAt: 1
    });
    expect(sessions.session()?.token).toBe('tok');
    sessions.clear();
    expect(sessions.session()).toBeNull();
  });
});
