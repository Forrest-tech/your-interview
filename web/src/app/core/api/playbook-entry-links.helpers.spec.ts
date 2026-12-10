import { describe, expect, it } from '@jest/globals';
import { chunkApplicationIds, toEntryIdMap, PLAYBOOK_LINK_BATCH_SIZE } from './playbook-entry-links.helpers';

describe('S11 playbook-entry-links helpers', () => {
  describe('chunkApplicationIds', () => {
    it('returns no batches for empty input', () => {
      expect(chunkApplicationIds([])).toEqual([]);
    });

    it('drops blanks and duplicates, keeping first-seen order', () => {
      expect(chunkApplicationIds(['a', '', ' b ', 'a', 'c', '  '])).toEqual([['a', 'b', 'c']]);
    });

    it('splits exactly at the 200 limit without an empty trailing batch', () => {
      const ids = Array.from({ length: PLAYBOOK_LINK_BATCH_SIZE }, (_, i) => `id-${i}`);
      const batches = chunkApplicationIds(ids);
      expect(batches.length).toBe(1);
      expect(batches[0].length).toBe(200);
    });

    it('moves the 201st id into a second batch', () => {
      const ids = Array.from({ length: PLAYBOOK_LINK_BATCH_SIZE + 1 }, (_, i) => `id-${i}`);
      const batches = chunkApplicationIds(ids);
      expect(batches.map((b) => b.length)).toEqual([200, 1]);
      expect(batches[1]).toEqual(['id-200']);
    });

    it('honours a custom size', () => {
      expect(chunkApplicationIds(['a', 'b', 'c'], 2)).toEqual([['a', 'b'], ['c']]);
    });
  });

  describe('toEntryIdMap', () => {
    it('maps applicationId to entryId', () => {
      const map = toEntryIdMap([
        { applicationId: 'app-1', entryId: 'entry-1' },
        { applicationId: 'app-2', entryId: 'entry-2' },
      ]);
      expect(map.get('app-1')).toBe('entry-1');
      expect(map.get('app-2')).toBe('entry-2');
      expect(map.size).toBe(2);
    });

    it('ignores malformed rows and empty entry ids', () => {
      const map = toEntryIdMap([
        { applicationId: 'app-1', entryId: '' },
        { entryId: 'entry-x' },
        { applicationId: 'app-3', entryId: 'entry-3' },
      ]);
      expect(map.has('app-1')).toBe(false);
      expect(map.size).toBe(1);
    });

    it('returns an empty map for null or undefined', () => {
      expect(toEntryIdMap(null).size).toBe(0);
      expect(toEntryIdMap(undefined).size).toBe(0);
    });
  });
});
