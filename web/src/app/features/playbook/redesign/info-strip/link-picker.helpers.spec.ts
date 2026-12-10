import { describe, expect, it } from '@jest/globals';
import type { Application } from '../../../../core/models/api.models';
import {
  filterLinkCandidates,
  isSameCompany,
  linkCandidates,
  normLinkName,
  sortLinkCandidates
} from './link-picker.helpers';

function app(id: string, companyName: string, role: string): Application {
  return { id, companyId: 'c-' + id, companyName, role } as unknown as Application;
}

const APPS: Application[] = [
  app('1', 'Acme', 'Backend Engineer'),
  app('2', 'Globex', 'Frontend Engineer'),
  app('3', 'Acme', 'Data Analyst'),
  app('4', 'Initech', 'Platform Engineer'),
];

describe('S13 link picker helpers', () => {
  describe('normLinkName', () => {
    it('trims, lowercases and collapses whitespace', () => {
      expect(normLinkName('  Acme   Corp ')).toBe('acme corp');
    });
    it('treats null / undefined as empty', () => {
      expect(normLinkName(null)).toBe('');
      expect(normLinkName(undefined)).toBe('');
    });
  });

  describe('isSameCompany', () => {
    it('matches case and spacing differences', () => {
      expect(isSameCompany('ACME  ', 'acme')).toBe(true);
    });
    it('never matches when either side is empty', () => {
      expect(isSameCompany('', '')).toBe(false);
      expect(isSameCompany(null, 'Acme')).toBe(false);
    });
    it('does not match a substring (exact after normalisation)', () => {
      expect(isSameCompany('Acme Labs', 'Acme')).toBe(false);
    });
  });

  describe('filterLinkCandidates', () => {
    it('keeps all when query is blank or whitespace', () => {
      expect(filterLinkCandidates(APPS, '').length).toBe(4);
      expect(filterLinkCandidates(APPS, '   ').length).toBe(4);
    });
    it('matches company or role, case-insensitively', () => {
      expect(filterLinkCandidates(APPS, 'ACME').map(a => a.id)).toEqual(['1', '3']);
      expect(filterLinkCandidates(APPS, 'frontend').map(a => a.id)).toEqual(['2']);
    });
    it('returns empty when nothing matches', () => {
      expect(filterLinkCandidates(APPS, 'zzz')).toEqual([]);
    });
    it('does not mutate the input', () => {
      const copy = [...APPS];
      filterLinkCandidates(APPS, 'acme');
      expect(APPS).toEqual(copy);
    });
  });

  describe('sortLinkCandidates', () => {
    it('puts same-company applications first and keeps the rest in input order', () => {
      expect(sortLinkCandidates(APPS, 'Acme').map(a => a.id)).toEqual(['1', '3', '2', '4']);
    });
    it('keeps input order when the entry has no company', () => {
      expect(sortLinkCandidates(APPS, '').map(a => a.id)).toEqual(['1', '2', '3', '4']);
    });
    it('does not mutate the input', () => {
      const before = APPS.map(a => a.id);
      sortLinkCandidates(APPS, 'Globex');
      expect(APPS.map(a => a.id)).toEqual(before);
    });
  });

  describe('linkCandidates', () => {
    it('filters first, then applies same-company-first ordering', () => {
      // 'engineer' 命中 1/2/4;同公司 Acme 的 1 排最前
      expect(linkCandidates(APPS, 'Acme', 'engineer').map(a => a.id)).toEqual(['1', '2', '4']);
    });
    it('returns an empty list when the filter removes everything', () => {
      expect(linkCandidates(APPS, 'Acme', 'nope')).toEqual([]);
    });
  });
});
