/**
 * S26 spec —— 法律页文案源结构与披露要点。
 * 覆盖:三种文档 × 三语齐全、章节结构对齐、草稿标记存在、
 * 隐私政策覆盖(存储位置/保留/删除宽限期/管理员只读审计/BYO 密钥/处理方)。
 * 注意:这些断言只校验"文案是否披露了规格要求的事实",不代表法律合规结论。
 */
import { describe, expect, it } from '@jest/globals';
import { LEGAL_CONTENT, LEGAL_KINDS, LegalKind } from './legal-content';

type Lang = 'zh' | 'en' | 'fr';
const LANGS: Lang[] = ['zh', 'en', 'fr'];

const allText = (kind: LegalKind, lang: Lang): string => {
  const doc = LEGAL_CONTENT[kind][lang];
  return [doc.title, doc.draftFlag, ...doc.sections.flatMap((s) => [s.heading, ...s.paragraphs])].join('\n');
};

describe('legal content source', () => {
  it('has every document in zh, en and fr', () => {
    for (const kind of LEGAL_KINDS) {
      for (const lang of LANGS) {
        const doc = LEGAL_CONTENT[kind][lang];
        expect(doc.title.length).toBeGreaterThan(0);
        expect(doc.sections.length).toBeGreaterThan(0);
      }
    }
  });

  it('keeps the same section count in every language (structure parity)', () => {
    for (const kind of LEGAL_KINDS) {
      const counts = LANGS.map((l) => LEGAL_CONTENT[kind][l].sections.length);
      expect(new Set(counts).size).toBe(1);
    }
  });

  it('marks every document as a draft pending legal review, visibly', () => {
    for (const kind of LEGAL_KINDS) {
      for (const lang of LANGS) {
        expect(LEGAL_CONTENT[kind][lang].draftFlag.length).toBeGreaterThan(0);
      }
    }
    expect(LEGAL_CONTENT.privacy.en.draftFlag).toMatch(/pending legal review/i);
    expect(LEGAL_CONTENT.privacy.zh.draftFlag).toContain('待法律审阅');
    expect(LEGAL_CONTENT.privacy.fr.draftFlag).toContain('révision juridique');
  });

  it('keeps every section non-empty', () => {
    for (const kind of LEGAL_KINDS) {
      for (const lang of LANGS) {
        for (const section of LEGAL_CONTENT[kind][lang].sections) {
          expect(section.heading.length).toBeGreaterThan(0);
          expect(section.paragraphs.length).toBeGreaterThan(0);
          for (const p of section.paragraphs) expect(p.trim().length).toBeGreaterThan(0);
        }
      }
    }
  });

  describe('privacy policy discloses the required facts', () => {
    const cases: Record<Lang, string[]> = {
      zh: ['PostgreSQL', '本地存储', '保留', '30 天', '永久清除', '只读', '审计', '密钥', 'AES-GCM', 'Amazon', 'Cloudflare', 'Google'],
      en: ['PostgreSQL', 'local file storage', 'Retention', '30-day', 'permanently purged', 'read-only', 'audit', 'keys', 'AES-GCM', 'Simple Email Service', 'Cloudflare Turnstile', 'Google'],
      fr: ['PostgreSQL', 'stockage local', 'Durée de conservation', '30 jours', 'définitivement supprimés', 'lecture seule', 'journal d’audit', 'clés', 'AES-GCM', 'Simple Email Service', 'Cloudflare Turnstile', 'Google']
    };
    for (const lang of LANGS) {
      it(`covers the required topics in ${lang}`, () => {
        const text = allText('privacy', lang);
        for (const needle of cases[lang]) {
          expect(text).toContain(needle);
        }
      });
    }
  });

  it('copyright page carries the dictionary audio credit section in every language', () => {
    expect(allText('copyright', 'zh')).toContain('词典音频署名');
    expect(allText('copyright', 'en')).toContain('Dictionary audio credits');
    expect(allText('copyright', 'fr')).toContain('Crédits des audios du dictionnaire');
  });
});
