// S25：Wikimedia 真人录音署名——许可证 deed 映射与署名视图。
import { describe, expect, it } from '@jest/globals';
import { audioCreditOf, isPublicDomainLicense, licenseDeedUrl } from './dictionary.helpers';

describe('S25 licenseDeedUrl', () => {
  it('maps CC BY-SA 4.0 to its official deed', () => {
    expect(licenseDeedUrl('CC BY-SA 4.0')).toBe('https://creativecommons.org/licenses/by-sa/4.0/');
  });

  it('normalises case and whitespace before matching', () => {
    expect(licenseDeedUrl('  cc   by  4.0 ')).toBe('https://creativecommons.org/licenses/by/4.0/');
  });

  it('maps CC0 to the public-domain zero deed', () => {
    expect(licenseDeedUrl('CC0')).toBe('https://creativecommons.org/publicdomain/zero/1.0/');
  });

  it('returns null for unknown or empty licences instead of inventing a link', () => {
    expect(licenseDeedUrl('Some custom licence')).toBeNull();
    expect(licenseDeedUrl('')).toBeNull();
    expect(licenseDeedUrl(null)).toBeNull();
    expect(licenseDeedUrl(undefined)).toBeNull();
  });
});

describe('S25 isPublicDomainLicense', () => {
  it('recognises the public-domain label regardless of case', () => {
    expect(isPublicDomainLicense('Public domain')).toBe(true);
    expect(isPublicDomainLicense('  public DOMAIN ')).toBe(true);
  });

  it('does not treat CC licences as public domain', () => {
    expect(isPublicDomainLicense('CC BY-SA 4.0')).toBe(false);
  });
});

describe('S25 audioCreditOf', () => {
  it('returns null for synthetic or oxford options that carry no credit', () => {
    expect(audioCreditOf({ kind: 'synthetic', key: 'k', available: true })).toBeNull();
    expect(audioCreditOf({ kind: 'oxford', key: 'k', available: true })).toBeNull();
    expect(audioCreditOf(null)).toBeNull();
    expect(audioCreditOf(undefined)).toBeNull();
  });

  it('builds the credit view for a CC BY-SA clip with its page link', () => {
    const view = audioCreditOf({
      kind: 'commons',
      key: 'x.ogg',
      available: true,
      artist: 'Speaker: X',
      license: 'CC BY-SA 4.0',
      sourcePageUrl: 'https://commons.wikimedia.org/wiki/File:x.ogg',
    });
    expect(view).toEqual({
      artist: 'Speaker: X',
      licenseLabel: 'CC BY-SA 4.0',
      isPublicDomain: false,
      licenseHref: 'https://creativecommons.org/licenses/by-sa/4.0/',
      pageHref: 'https://commons.wikimedia.org/wiki/File:x.ogg',
      sourceName: null,
    });
  });

  it('labels public-domain clips without a licence label or deed link', () => {
    const view = audioCreditOf({ kind: 'commons', key: 'y.ogg', available: true, artist: 'A', license: 'Public domain' });
    expect(view?.isPublicDomain).toBe(true);
    expect(view?.licenseLabel).toBeNull();
    expect(view?.licenseHref).toBeNull();
  });

  it('returns null when neither artist nor licence is present', () => {
    expect(audioCreditOf({ kind: 'commons', key: 'z', available: true, artist: '  ', license: null })).toBeNull();
  });
});

describe('Oxford source line', () => {
  it('shows only the source name for an Oxford clip, with no licence or artist', () => {
    const view = audioCreditOf({ kind: 'oxford', key: 'k', available: true, source: 'Oxford' });
    expect(view).not.toBeNull();
    expect(view!.sourceName).toBe('Oxford');
    expect(view!.artist).toBeNull();
    expect(view!.licenseLabel).toBeNull();
    expect(view!.pageHref).toBeNull();
  });

  it('returns null when neither source nor credit is present', () => {
    expect(audioCreditOf({ kind: 'oxford', key: 'k', available: true, source: '  ' })).toBeNull();
  });
});
