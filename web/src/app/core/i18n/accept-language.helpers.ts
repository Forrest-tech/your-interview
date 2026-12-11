import type { Lang } from './i18n.service';

/** 界面语言 → 后端 Accept-Language(与后端 RequestLanguage 支持的 en / zh-CN / fr 一致)。 */
export const ACCEPT_LANGUAGE_BY_LANG: Record<Lang, string> = {
  zh: 'zh-CN',
  en: 'en',
  fr: 'fr'
};

export function acceptLanguageFor(lang: Lang): string {
  return ACCEPT_LANGUAGE_BY_LANG[lang];
}
