// S17：decideInitialState 的五类情况。
import { describe, expect, it } from '@jest/globals';
import { decideInitialState, ResumeDraft } from './resume-draft.helpers';

const draft = (text: string, basedOnVersion: number | null): ResumeDraft =>
  ({ text, basedOnVersion, savedAt: '2026-12-09T00:00:00Z' });

describe('S17 decideInitialState', () => {
  it('no draft: shows server text and no banner', () => {
    const s = decideInitialState({ text: 'SERVER', rowVersion: 3 }, null, null);
    expect(s).toEqual({ editorText: 'SERVER', restoreDraft: null, rowVersion: 3, reason: 'no-draft' });
  });

  it('same version and same text: no banner, the draft is not offered', () => {
    const s = decideInitialState({ text: 'SAME', rowVersion: 3 }, draft('SAME', 3), null);
    expect(s.restoreDraft).toBeNull();
    expect(s.reason).toBe('same-version-same-text');
    expect(s.editorText).toBe('SAME');
  });

  it('stale draft from an older server version: banner, server text stays in the editor', () => {
    const s = decideInitialState({ text: 'SERVER-NEW', rowVersion: 5 }, draft('LOCAL-EDIT', 3), null);
    expect(s.editorText).toBe('SERVER-NEW');
    expect(s.restoreDraft?.text).toBe('LOCAL-EDIT');
    expect(s.reason).toBe('newer-server');
  });

  it('unsaved edit on the current version: banner with reason stale-draft', () => {
    const s = decideInitialState({ text: 'SERVER', rowVersion: 3 }, draft('UNSAVED', 3), null);
    expect(s.restoreDraft?.text).toBe('UNSAVED');
    expect(s.reason).toBe('stale-draft');
    expect(s.editorText).toBe('SERVER');
  });

  it('legacy key: offered once as a draft candidate when it differs from the server', () => {
    const s = decideInitialState({ text: 'SERVER', rowVersion: 1 }, null, 'OLD-LOCAL');
    expect(s.reason).toBe('legacy-key');
    expect(s.restoreDraft?.text).toBe('OLD-LOCAL');
    expect(s.restoreDraft?.basedOnVersion).toBeNull();
  });

  it('legacy key equal to the server text: no banner', () => {
    const s = decideInitialState({ text: 'SAME', rowVersion: 1 }, null, 'SAME');
    expect(s.restoreDraft).toBeNull();
  });

  it('empty server text yields an empty editor, not a null one', () => {
    const s = decideInitialState({ text: '   ', rowVersion: null }, null, null);
    expect(s.editorText).toBe('');
  });
});
