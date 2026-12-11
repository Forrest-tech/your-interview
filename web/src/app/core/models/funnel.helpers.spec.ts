import { describe, expect, it } from '@jest/globals';
import { conversionPercent, formatPercent } from './funnel.helpers';

describe('S22 funnel helpers', () => {
  describe('conversionPercent', () => {
    it('divides and keeps one decimal', () => {
      expect(conversionPercent(1, 3)).toBe(33.3);
      expect(conversionPercent(2, 3)).toBe(66.7);
      expect(conversionPercent(3, 4)).toBe(75);
    });

    it('rounds at the first decimal', () => {
      expect(conversionPercent(1, 8)).toBe(12.5);
      expect(conversionPercent(5, 5)).toBe(100);
      expect(conversionPercent(0, 5)).toBe(0);
    });

    it('returns null when the denominator is zero, not 0', () => {
      expect(conversionPercent(0, 0)).toBeNull();
      expect(conversionPercent(3, 0)).toBeNull();
    });

    it('returns null for missing or non-finite inputs', () => {
      expect(conversionPercent(3, null)).toBeNull();
      expect(conversionPercent(undefined, 3)).toBeNull();
      expect(conversionPercent(NaN, 3)).toBeNull();
      expect(conversionPercent(3, Infinity)).toBeNull();
    });

    it('may exceed 100 when a later stage is reached without the earlier one', () => {
      expect(conversionPercent(4, 2)).toBe(200);
    });
  });

  describe('formatPercent', () => {
    it('shows a dash for null and one decimal otherwise', () => {
      expect(formatPercent(null)).toBe('—');
      expect(formatPercent(undefined)).toBe('—');
      expect(formatPercent(0)).toBe('0.0%');
      expect(formatPercent(33.3)).toBe('33.3%');
    });
  });
});
