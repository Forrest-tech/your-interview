import { describe, expect, it, jest } from '@jest/globals';
import { of, throwError } from 'rxjs';
import { putRoundWithCurrentVersion, roundVersionFromDetail } from './round-card.component';

/**
 * S15 回归:提醒对账(GET /reminders)回填轮次时区会让轮次行 version 变化。
 * 快捷保存(只改结果/日期)必须用 PUT 前现读的服务端版本,否则 409 → 待填条不消失。
 */
function fakeServer(initialVersion: number) {
  let version = initialVersion;
  const updateRound = jest.fn((_e: string, _r: string, body: Record<string, unknown>) => {
    if (body['version'] !== version) {
      return throwError(() => ({ status: 409 }));
    }
    version += 1;
    return of({ version });
  });
  const api = {
    getEntry: (_id: string) => of({ rounds: [{ id: 'round-1', version }] }),
    updateRound,
  };
  return {
    api,
    updateRound,
    /** 模拟提醒对账的时区回填:服务端行版本前进一次。 */
    reminderBackfill: () => { version += 1; },
  };
}

const BODY = { stage: 'Screen', outcome: 'Rejected' };

describe('round card quick save after reminder load (S15)', () => {
  it('uses the refreshed server version when reminders moved it', async () => {
    const server = fakeServer(4);
    // 页面快照:版本 4;随后提醒对账回填 → 服务端版本变为 5
    server.reminderBackfill();

    await expect(putRoundWithCurrentVersion(server.api, 'entry-1', 'round-1', BODY)).resolves.toBeDefined();

    expect(server.updateRound).toHaveBeenCalledTimes(1);
    expect(server.updateRound.mock.calls[0]?.[2]).toMatchObject({ version: 5 });
  });

  it('still saves when the version has not moved', async () => {
    const server = fakeServer(4);
    await putRoundWithCurrentVersion(server.api, 'entry-1', 'round-1', BODY);
    expect(server.updateRound.mock.calls[0]?.[2]).toMatchObject({ version: 4 });
  });

  it('rejects instead of writing when the round is missing from the detail', async () => {
    const server = fakeServer(4);
    const api = { ...server.api, getEntry: () => of({ rounds: [] }) };
    await expect(putRoundWithCurrentVersion(api, 'entry-1', 'round-1', BODY)).rejects.toThrow('round-1');
    expect(server.updateRound).not.toHaveBeenCalled();
  });

  it('reads the version out of an entry detail', () => {
    expect(roundVersionFromDetail({ rounds: [{ id: 'a', version: 7 }] }, 'a')).toBe(7);
    expect(roundVersionFromDetail({ rounds: [{ id: 'a', version: 7 }] }, 'b')).toBeUndefined();
    expect(roundVersionFromDetail(null, 'a')).toBeUndefined();
  });
});
