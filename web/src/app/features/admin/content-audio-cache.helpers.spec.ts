import { describe, expect, it } from '@jest/globals';
import { Observable, Subject, of, throwError } from 'rxjs';
import { ContentAudioCache, AudioUrlSink } from './content-audio-cache.helpers';

/**
 * S09 录音回放(Jest 单测,假录音源):
 * 不依赖真实后端与浏览器 URL API。假录音源返回 Blob;假 sink 记录创建与释放的 URL。
 */
function fakeSink() {
  const created: string[] = [];
  const revoked: string[] = [];
  let n = 0;
  const sink: AudioUrlSink = {
    create: () => { const u = `blob:fake/${++n}`; created.push(u); return u; },
    revoke: (u) => { revoked.push(u); }
  };
  return { sink, created, revoked };
}

/** 假录音源:按 id 返回一段音频 Blob(不发网络请求)。 */
function fakeRecordingSource(ids: string[]): Map<string, Observable<Blob>> {
  return new Map(ids.map((id) => [id, of(new Blob([`audio-${id}`], { type: 'audio/webm' }))]));
}

describe('ContentAudioCache (S09 recording playback)', () => {
  it('turns a fetched recording into a playable blob URL under its key', () => {
    const { sink, created } = fakeSink();
    const cache = new ContentAudioCache(sink);
    const src = fakeRecordingSource(['r1']);
    let url = '';
    cache.load('practice:r1', src.get('r1')!).subscribe((u) => { url = u; });
    expect(url).toBe(created[0]);
    expect(cache.get('practice:r1')).toBe(url);
    expect(cache.keys()).toEqual(['practice:r1']);
    expect(cache.snapshot()).toEqual({ 'practice:r1': url });
  });

  it('replaces (and revokes) the previous URL when the same recording is loaded again', () => {
    const { sink, created, revoked } = fakeSink();
    const cache = new ContentAudioCache(sink);
    const src = fakeRecordingSource(['r1']);
    cache.load('practice:r1', src.get('r1')!).subscribe();
    cache.load('practice:r1', src.get('r1')!).subscribe();
    expect(created.length).toBe(2);
    expect(revoked).toEqual([created[0]]);
    expect(cache.get('practice:r1')).toBe(created[1]);
  });

  it('keeps separate URLs for playbook and practice recordings', () => {
    const { sink } = fakeSink();
    const cache = new ContentAudioCache(sink);
    const src = fakeRecordingSource(['a', 'b']);
    cache.load('playbook:a', src.get('a')!).subscribe();
    cache.load('practice:b', src.get('b')!).subscribe();
    expect(cache.keys().sort()).toEqual(['playbook:a', 'practice:b']);
  });

  it('releases every URL on releaseAll and empties the snapshot', () => {
    const { sink, created, revoked } = fakeSink();
    const cache = new ContentAudioCache(sink);
    const src = fakeRecordingSource(['a', 'b']);
    cache.load('playbook:a', src.get('a')!).subscribe();
    cache.load('practice:b', src.get('b')!).subscribe();
    cache.releaseAll();
    expect([...revoked].sort()).toEqual([...created].sort());
    expect(cache.keys()).toEqual([]);
    expect(cache.snapshot()).toEqual({});
  });

  it('discards a request that completes after releaseAll (no URL survives the grant)', () => {
    const { sink, created, revoked } = fakeSink();
    const cache = new ContentAudioCache(sink);
    const late = new Subject<Blob>();
    const values: string[] = [];
    cache.load('practice:late', late.asObservable()).subscribe((u) => values.push(u));
    cache.releaseAll();
    late.next(new Blob(['late']));
    late.complete();
    expect(values).toEqual([]);
    expect(created).toEqual([]);
    expect(revoked).toEqual([]);
    expect(cache.keys()).toEqual([]);
  });

  it('propagates a fetch failure and stores nothing', () => {
    const { sink, created } = fakeSink();
    const cache = new ContentAudioCache(sink);
    let failure: unknown = null;
    cache.load('practice:x', throwError(() => ({ status: 403 }))).subscribe({
      error: (e: unknown) => { failure = e; }
    });
    expect(failure).toEqual({ status: 403 });
    expect(created).toEqual([]);
    expect(cache.keys()).toEqual([]);
  });
});
