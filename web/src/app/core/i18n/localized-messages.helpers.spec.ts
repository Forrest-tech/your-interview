/**
 * localized-messages.helpers(FUN-07 / 票35)单测。
 * 口径源:源码注释 —— t 未命中返回 key 本身;维度名缺键时仅 zh 回退 nameZh;
 * 未知 Insight 码 → 三段空串;未知 parse 码跳过;stage/format 未知值原样显示。
 */
import { describe, expect, it } from '@jest/globals';
import {
  coverLetterMissingKey, dimensionLabel, FormatFn, localizeInsight, parseMessageText,
  roundFormatLabel, stageLabel, TranslateFn, weekDayHeaders
} from './localized-messages.helpers';

const dict: Record<string, string> = {
  'dim.Communication': 'Communication',
  'dim.Coding': '编码',
  'insight.Strong.headline': 'Strong in {dimension}',
  'insight.Strong.detail': 'Best {strongestDimension}, worst {weakestDimension}, n={n}',
  'insight.Strong.action': 'Do {dimension}',
  'insight.NoAction.headline': 'H',
  'insight.NoAction.detail': 'D',
  'parse.jdOk': 'JD ok.',
  'parse.inviteOk': 'Invite ok.',
  'tracker.rtScreen': 'Screen call',
  'pb.format.techRound1': 'Tech 1',
  'pb.format.final': 'Final round',
  'tracker.fmVideo': 'Video call'
};
const t: TranslateFn = (k) => dict[k] ?? k;
const tf: FormatFn = (k, params) =>
  t(k).replace(/\{(\w+)\}/g, (_, p: string) => String(params[p] ?? ''));
const tEmpty: TranslateFn = (k) => k;

describe('dimensionLabel', () => {
  it('空 dimension → 空串', () => {
    expect(dimensionLabel(null, 'x', 'zh', t)).toBe('');
    expect(dimensionLabel(undefined, 'x', 'en', t)).toBe('');
    expect(dimensionLabel('', 'x', 'en', t)).toBe('');
  });

  it('字典命中优先(任何语言)', () => {
    expect(dimensionLabel('Communication', '沟通', 'zh', t)).toBe('Communication');
    expect(dimensionLabel('Coding', null, 'fr', t)).toBe('编码');
  });

  it('缺键:zh 回退 nameZh,EN/FR 回退 dimension 原值', () => {
    expect(dimensionLabel('Leadership', '领导力', 'zh', t)).toBe('领导力');
    expect(dimensionLabel('Leadership', '领导力', 'en', t)).toBe('Leadership');
    expect(dimensionLabel('Leadership', '领导力', 'fr', t)).toBe('Leadership');
  });

  it('缺键且 nameZh 空 → dimension 原值', () => {
    expect(dimensionLabel('Leadership', '', 'zh', t)).toBe('Leadership');
    expect(dimensionLabel('Leadership', undefined, 'zh', t)).toBe('Leadership');
  });
});

describe('localizeInsight', () => {
  it('null / undefined / 空 code → null', () => {
    expect(localizeInsight(null, 'en', t, tf)).toBeNull();
    expect(localizeInsight(undefined, 'en', t, tf)).toBeNull();
    expect(localizeInsight({ code: '' }, 'en', t, tf)).toBeNull();
    expect(localizeInsight({ code: null }, 'en', t, tf)).toBeNull();
  });

  it('未知 code → 三段空串(不直出内部码)', () => {
    expect(localizeInsight({ code: 'Mystery' }, 'en', t, tf)).toEqual({ headline: '', detail: '', action: '' });
  });

  it('维度类参数先本地化,其他参数原样', () => {
    const r = localizeInsight({
      code: 'Strong',
      params: { dimension: 'Coding', strongestDimension: 'Communication', weakestDimension: 'Leadership', n: '3' }
    }, 'en', t, tf);
    expect(r).toEqual({
      headline: 'Strong in 编码',
      detail: 'Best Communication, worst Leadership, n=3',
      action: 'Do 编码'
    });
  });

  it('维度参数本地化不带 nameZh:zh 下缺键也回退 dimension 原值', () => {
    const r = localizeInsight({ code: 'Strong', params: { dimension: 'Leadership' } }, 'zh', t, tf)!;
    expect(r.headline).toBe('Strong in Leadership');
  });

  it('action 键缺失 → action 空串;params 为 null 也可用', () => {
    expect(localizeInsight({ code: 'NoAction', params: null }, 'en', t, tf)).toEqual({ headline: 'H', detail: 'D', action: '' });
  });
});

describe('parseMessageText', () => {
  it('null / 空数组 → 空串', () => {
    expect(parseMessageText(null, t, ' ')).toBe('');
    expect(parseMessageText(undefined, t, ' ')).toBe('');
    expect(parseMessageText([], t, ' ')).toBe('');
  });

  it('Parse.Xxx → parse.xxx,按码序以分隔符拼接', () => {
    expect(parseMessageText(['Parse.JdOk', 'Parse.InviteOk'], t, ' ')).toBe('JD ok. Invite ok.');
    expect(parseMessageText(['Parse.InviteOk', 'Parse.JdOk'], t, '')).toBe('Invite ok.JD ok.');
  });

  it('不带 Parse. 前缀的码同样映射首字母小写', () => {
    expect(parseMessageText(['JdOk'], t, ' ')).toBe('JD ok.');
  });

  it('未知码跳过,不直出;全未知 → 空串', () => {
    expect(parseMessageText(['Parse.Unknown', 'Parse.JdOk'], t, ' ')).toBe('JD ok.');
    expect(parseMessageText(['Parse.Unknown'], t, ' ')).toBe('');
  });
});

describe('coverLetterMissingKey', () => {
  it('三个已知码映射', () => {
    expect(coverLetterMissingKey('MissingResume')).toBe('tracker.dClMissingResume');
    expect(coverLetterMissingKey('MissingJd')).toBe('tracker.dClMissingJd');
    expect(coverLetterMissingKey('MissingCompanyProfile')).toBe('tracker.dClMissingProfile');
  });

  it('未知 / null / 大小写不符 → null', () => {
    expect(coverLetterMissingKey(null)).toBeNull();
    expect(coverLetterMissingKey(undefined)).toBeNull();
    expect(coverLetterMissingKey('')).toBeNull();
    expect(coverLetterMissingKey('missingjd')).toBeNull();
  });
});

describe('weekDayHeaders', () => {
  it('周一起始,三语', () => {
    expect(weekDayHeaders('zh')).toEqual(['一', '二', '三', '四', '五', '六', '日']);
    expect(weekDayHeaders('en')).toEqual(['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun']);
    expect(weekDayHeaders('fr')).toEqual(['lun.', 'mar.', 'mer.', 'jeu.', 'ven.', 'sam.', 'dim.']);
  });

  it('每次返回新数组,改动不串', () => {
    const a = weekDayHeaders('en');
    a[0] = 'X';
    expect(weekDayHeaders('en')[0]).toBe('Mon');
  });
});

describe('stageLabel', () => {
  it('空值 → 空串', () => {
    expect(stageLabel(null, t)).toBe('');
    expect(stageLabel(undefined, t)).toBe('');
    expect(stageLabel('', t)).toBe('');
  });

  it('已知值精确命中(英文码与中文存储值)', () => {
    expect(stageLabel('Screen', t)).toBe('Screen call');
    expect(stageLabel('技术一面', t)).toBe('Tech 1');
  });

  it('已知值但字典缺译文 → 原值', () => {
    expect(stageLabel('Technical', t)).toBe('Technical');
    expect(stageLabel('技术一面', tEmpty)).toBe('技术一面');
  });

  it('已知值作前缀:映射前缀、余文保留', () => {
    expect(stageLabel('终面(CEO)', t)).toBe('Final round(CEO)');
    expect(stageLabel('Screen with HR', t)).toBe('Screen call with HR');
  });

  it('前缀命中但缺译文 → 整串原样', () => {
    expect(stageLabel('Technical deep dive', t)).toBe('Technical deep dive');
  });

  it('未知自由文本原样显示', () => {
    expect(stageLabel('Coffee chat', t)).toBe('Coffee chat');
  });

  it('前缀按长度降序:Final 与 Final 前缀不歧义;长存储值优先', () => {
    // '技术一面' 与 '技术二面' 等长且互不为前缀;此处验证中文长值优先于其他短值
    expect(stageLabel('技术一面加试', t)).toBe('Tech 1加试');
  });
});

describe('roundFormatLabel', () => {
  it('空值 → 空串;未知 → 原样', () => {
    expect(roundFormatLabel(null, t)).toBe('');
    expect(roundFormatLabel('', t)).toBe('');
    expect(roundFormatLabel('Carrier pigeon', t)).toBe('Carrier pigeon');
  });

  it('已知码有译文 → 译文;缺译文 → 原值', () => {
    expect(roundFormatLabel('Video', t)).toBe('Video call');
    expect(roundFormatLabel('Phone', t)).toBe('Phone');
  });

  it('不做前缀匹配', () => {
    expect(roundFormatLabel('Video (Zoom)', t)).toBe('Video (Zoom)');
  });
});
