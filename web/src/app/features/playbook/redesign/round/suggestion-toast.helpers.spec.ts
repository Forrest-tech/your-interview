import { describe, expect, it } from '@jest/globals';
import {
  SUGGESTION_TOAST_SEEN_CAP,
  appendSeenSuggestionIds,
  parseSeenSuggestionIds,
  suggestionToastKey,
  unseenSuggestionIdsForRound,
} from './suggestion-toast.helpers';

const pending = [
  { id: 's1', source: { roundId: 'r1' } },
  { id: 's2', source: { roundId: 'r2' } },
  { id: 's3', source: { roundId: 'r1' } },
  { id: 's4', source: { roundId: 'r1' } },
];

describe('S20 round toast: unseen suggestions for one round', () => {
  it('returns only this round\'s pending suggestions, in list order', () => {
    expect(unseenSuggestionIdsForRound(pending, 'r1', [])).toEqual(['s1', 's3', 's4']);
  });

  it('skips ids already announced', () => {
    expect(unseenSuggestionIdsForRound(pending, 'r1', ['s3'])).toEqual(['s1', 's4']);
  });

  it('returns nothing for a round with no suggestions', () => {
    expect(unseenSuggestionIdsForRound(pending, 'r9', [])).toEqual([]);
    expect(unseenSuggestionIdsForRound([], 'r1', [])).toEqual([]);
  });
});

describe('S20 round toast: seen-id bookkeeping', () => {
  it('appends new ids without duplicates', () => {
    expect(appendSeenSuggestionIds(['a', 'b'], ['b', 'c'])).toEqual(['a', 'b', 'c']);
  });

  it('caps the list by dropping the oldest ids', () => {
    const seen = Array.from({ length: SUGGESTION_TOAST_SEEN_CAP }, (_, i) => `old${i}`);
    const next = appendSeenSuggestionIds(seen, ['new1', 'new2']);
    expect(next).toHaveLength(SUGGESTION_TOAST_SEEN_CAP);
    expect(next.slice(-2)).toEqual(['new1', 'new2']);
    expect(next[0]).toBe('old2');
  });

  it('parses stored values and tolerates corruption', () => {
    expect(parseSeenSuggestionIds(null)).toEqual([]);
    expect(parseSeenSuggestionIds('not json')).toEqual([]);
    expect(parseSeenSuggestionIds('{"a":1}')).toEqual([]);
    expect(parseSeenSuggestionIds('["x",1,"y"]')).toEqual(['x', 'y']);
  });
});

describe('S20 round toast: copy key choice', () => {
  it('uses the singular key for exactly one suggestion', () => {
    expect(suggestionToastKey(1)).toBe('pb.v2.sugg.toastOne');
    expect(suggestionToastKey(3)).toBe('pb.v2.sugg.toastMany');
  });
});
