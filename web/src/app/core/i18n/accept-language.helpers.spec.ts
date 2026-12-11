import { describe, expect, it } from '@jest/globals';
import { acceptLanguageFor } from './accept-language.helpers';

describe('acceptLanguageFor (S29)', () => {
  it('maps the UI language to the backend Accept-Language tag', () => {
    expect(acceptLanguageFor('zh')).toBe('zh-CN');
    expect(acceptLanguageFor('en')).toBe('en');
    expect(acceptLanguageFor('fr')).toBe('fr');
  });
});
