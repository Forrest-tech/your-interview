/**
 * comm-items.helpers(S28)单测:Communication / 条目级材料 → CommItem 映射与未处理判定。
 * 口径源:源码本体与注释(特征测试锁现状,不改被测函数)。
 */
import { describe, expect, it } from '@jest/globals';
import { Communication, InterviewAsset } from '../../../core/models/api.models';
import { commFromAsset, commFromJobs, isPending } from './comm-items.helpers';
import { CommItem } from './v2.models';

function comm(over: Partial<Communication> = {}): Communication {
  return {
    id: 'c1', applicationId: 'a1', type: 'Email' as Communication['type'],
    subject: 'Hi', content: 'body', contactName: 'Ann', occurredAt: '2026-12-01T00:00:00Z',
    createdAt: '2026-12-01T00:00:00Z', ...over
  };
}

function asset(over: Partial<InterviewAsset & { transcriptPreview?: string }> = {}): InterviewAsset {
  return {
    id: 'as1', kind: 'Notes', fileName: 'notes.txt', sizeBytes: 1,
    uploadedAt: '2026-11-30T00:00:00Z', ...over
  } as InterviewAsset;
}

describe('commFromJobs', () => {
  it('基本字段直传,source=jobs,metaJson 缺省时 meta={}', () => {
    const r = commFromJobs(comm());
    expect(r).toEqual({
      source: 'jobs', id: 'c1', type: 'Email', subject: 'Hi', content: 'body',
      contactName: 'Ann', occurredAt: '2026-12-01T00:00:00Z', meta: {},
      handlingStatus: null, assetId: undefined
    });
  });

  it('非法 metaJson 回落为 {}', () => {
    expect(commFromJobs(comm({ metaJson: '{bad' })).meta).toEqual({});
  });

  it('handlingStatus:记录自身优先,其次 meta,再 null', () => {
    const meta = JSON.stringify({ handlingStatus: 'Ignored', assetId: 'as9' });
    expect(commFromJobs(comm({ metaJson: meta, handlingStatus: 'Done' })).handlingStatus).toBe('Done');
    expect(commFromJobs(comm({ metaJson: meta, handlingStatus: null })).handlingStatus).toBe('Ignored');
    expect(commFromJobs(comm({ metaJson: meta })).assetId).toBe('as9');
  });
});

describe('commFromAsset', () => {
  it('无 meta:subject=fileName、content 空串、contactName null、occurredAt=uploadedAt、assetId=id', () => {
    const r = commFromAsset(asset());
    expect(r).toEqual({
      source: 'asset', id: 'as1', type: 'Notes', subject: 'notes.txt', content: '',
      contactName: null, occurredAt: '2026-11-30T00:00:00Z', meta: {},
      handlingStatus: null, assetId: 'as1'
    });
  });

  it('meta 的 subject/from/date/handlingStatus 覆盖默认值;transcriptText 作 content', () => {
    const metaJson = JSON.stringify({ subject: 'S', from: 'x@y.com', date: '2026-12-02', handlingStatus: 'Done' });
    const r = commFromAsset(asset({ metaJson, transcriptText: 'T' } as Partial<InterviewAsset>));
    expect(r.subject).toBe('S');
    expect(r.contactName).toBe('x@y.com');
    expect(r.occurredAt).toBe('2026-12-02');
    expect(r.handlingStatus).toBe('Done');
    expect(r.content).toBe('T');
  });
});

describe('isPending', () => {
  const base = (over: Partial<CommItem>): CommItem => ({
    source: 'jobs', id: '1', type: 'Email', content: '', occurredAt: '', meta: {}, ...over
  });
  const arr = { arrangement: { kind: 'Interview' } } as unknown as CommItem['meta'];

  it('没有提取到安排 → false', () => {
    expect(isPending(base({}))).toBe(false);
  });

  it('有安排且状态未落定(null/undefined/其他值)→ true', () => {
    expect(isPending(base({ meta: arr }))).toBe(true);
    expect(isPending(base({ meta: arr, handlingStatus: null }))).toBe(true);
    expect(isPending(base({ meta: arr, handlingStatus: 'InProgress' }))).toBe(true);
  });

  it('Done / Ignored → false', () => {
    expect(isPending(base({ meta: arr, handlingStatus: 'Done' }))).toBe(false);
    expect(isPending(base({ meta: arr, handlingStatus: 'Ignored' }))).toBe(false);
  });
});
