// S27：OCR 纯逻辑(阈值、页序拼接、兜底判定、无 key 不调视觉)。
import { describe, expect, it } from '@jest/globals';
import {
  OCR_ASYNC_PAGE_THRESHOLD, OCR_MIN_CONFIDENCE, OCR_PDF_MIN_CHARS_PER_PAGE,
  OcrDeps, SharedPageResult, VisionPageResult,
  countTextLines, isOcrPageUsable, joinOcrPages, meanConfidence, ocrImages,
  pdfNeedsOcr, shouldFallbackToVision, splitScreenshotQuestion,
} from './ocr-image';

/** 测试用空白图(Node 18+ 自带 Blob;内容不重要,替身按调用序号返回结果)。 */
const blob = (tag: string) => new Blob([tag], { type: 'image/png' });

const okPage = (text: string, conf = 0.9): SharedPageResult => ({
  ok: true, text, lines: text.split('\n').map((t) => ({ text: t, confidence: conf })),
});
const failPage: SharedPageResult = { ok: false, text: '', lines: [] };

function makeDeps(opts: {
  shared: (b: Blob, i: number) => SharedPageResult | Promise<SharedPageResult>;
  vision?: (b: Blob) => VisionPageResult | Promise<VisionPageResult>;
  hasKey?: boolean;
}) {
  const calls = { shared: 0, vision: 0, key: 0 };
  const sharedBlobs: Blob[] = [];
  const deps: OcrDeps = {
    recognizeShared: async (b) => {
      const i = calls.shared++;
      sharedBlobs.push(b);
      return opts.shared(b, i);
    },
    recognizeVision: async (b) => {
      calls.vision++;
      return opts.vision ? opts.vision(b) : { ok: false, text: '' };
    },
    hasLlmKey: async () => {
      calls.key++;
      return opts.hasKey ?? false;
    },
  };
  return { deps, calls, sharedBlobs };
}

describe('pdfNeedsOcr (扫描件判定:非空白字符按页平均 < 50)', () => {
  it('阈值常量为 50', () => {
    expect(OCR_PDF_MIN_CHARS_PER_PAGE).toBe(50);
  });

  it('每页 49 字符 → 需要 OCR', () => {
    expect(pdfNeedsOcr(['a'.repeat(49)])).toBe(true);
  });

  it('每页恰好 50 字符 → 不需要 OCR(边界不触发)', () => {
    expect(pdfNeedsOcr(['a'.repeat(50)])).toBe(false);
  });

  it('空白不计入字符数', () => {
    expect(pdfNeedsOcr(['   \n\t  ' + 'a'.repeat(49)])).toBe(true);
    expect(pdfNeedsOcr(['   \n\t  ' + 'a'.repeat(50)])).toBe(false);
  });

  it('按页平均:一页很长、其余为空 → 平均够也不算扫描件', () => {
    // 2 页共 120 字符,平均 60 >= 50
    expect(pdfNeedsOcr(['a'.repeat(120), ''])).toBe(false);
    // 3 页共 120 字符,平均 40 < 50
    expect(pdfNeedsOcr(['a'.repeat(120), '', ''])).toBe(true);
  });

  it('没有页 → 不需要 OCR', () => {
    expect(pdfNeedsOcr([])).toBe(false);
  });
});

describe('joinOcrPages (按页序拼接)', () => {
  it('保持页序、去首尾空白、跳过空页', () => {
    expect(joinOcrPages(['  第一页 ', '', '第二页\n', '   '])).toBe('第一页\n\n第二页');
  });

  it('全部为空 → 空串', () => {
    expect(joinOcrPages(['', '  '])).toBe('');
  });
});

describe('兜底判定 shouldFallbackToVision', () => {
  it('OCR 可用 → 永不兜底(无论有没有 key)', () => {
    expect(shouldFallbackToVision({ ocrUsable: true, hasLlmKey: true })).toBe(false);
    expect(shouldFallbackToVision({ ocrUsable: true, hasLlmKey: false })).toBe(false);
  });

  it('OCR 不可用 + 有 key → 兜底', () => {
    expect(shouldFallbackToVision({ ocrUsable: false, hasLlmKey: true })).toBe(true);
  });

  it('OCR 不可用 + 没有 key → 不兜底(不得调用视觉通道)', () => {
    expect(shouldFallbackToVision({ ocrUsable: false, hasLlmKey: false })).toBe(false);
  });
});

describe('OCR 可用性 isOcrPageUsable', () => {
  it('阈值与服务端 OCR_MIN_CONFIDENCE 同为 0.5', () => {
    expect(OCR_MIN_CONFIDENCE).toBe(0.5);
  });

  it('平均置信度低于 0.5 → 不可用', () => {
    expect(isOcrPageUsable({ ok: true, text: 'x', lines: [{ text: 'x', confidence: 0.49 }] })).toBe(false);
  });

  it('平均置信度恰为 0.5 → 可用(边界)', () => {
    expect(isOcrPageUsable({ ok: true, text: 'x', lines: [{ text: 'x', confidence: 0.5 }] })).toBe(true);
  });

  it('服务失败或文本为空 → 不可用', () => {
    expect(isOcrPageUsable({ ok: false, text: 'x', lines: [] })).toBe(false);
    expect(isOcrPageUsable({ ok: true, text: '   ', lines: [] })).toBe(false);
  });

  it('没有行信息但文本非空 → 可用(无置信度可比)', () => {
    expect(isOcrPageUsable({ ok: true, text: 'x', lines: [] })).toBe(true);
  });
});

describe('meanConfidence / countTextLines', () => {
  it('平均值与空集', () => {
    expect(meanConfidence([])).toBeNull();
    expect(meanConfidence([{ text: 'a', confidence: 0.2 }, { text: 'b', confidence: 0.8 }])).toBeCloseTo(0.5);
  });

  it('只数非空行', () => {
    expect(countTextLines('a\n\n  \nb')).toBe(2);
  });
});

describe('ocrImages (逐页识别 + 兜底 + 标注)', () => {
  it('多页按输入顺序拼接,全部 OCR 成功 → engine=ocr、不调视觉、不问 key', async () => {
    const { deps, calls } = makeDeps({
      shared: (_b, i) => okPage(`page${i + 1}`),
    });
    const r = await ocrImages([blob('a'), blob('b'), blob('c')], deps);
    expect(r.text).toBe('page1\n\npage2\n\npage3');
    expect(r.engine).toBe('ocr');
    expect(r.failedPages).toBe(0);
    expect(r.lines).toBe(3);
    expect(r.confidence).toBeCloseTo(0.9);
    expect(calls.vision).toBe(0);
    expect(calls.key).toBe(0);
  });

  it('无 key 时 OCR 失败 → 不调视觉、engine=ocr、计入失败页', async () => {
    const { deps, calls } = makeDeps({ shared: () => failPage, hasKey: false });
    const r = await ocrImages([blob('a')], deps);
    expect(r.text).toBe('');
    expect(r.failedPages).toBe(1);
    expect(r.engine).toBe('ocr');
    expect(calls.vision).toBe(0);
    expect(calls.key).toBe(1);
  });

  it('有 key 时 OCR 失败 → 视觉兜底成功,engine=vision(必须标注)', async () => {
    const { deps, calls } = makeDeps({
      shared: () => failPage,
      vision: () => ({ ok: true, text: 'from vision' }),
      hasKey: true,
    });
    const r = await ocrImages([blob('a')], deps);
    expect(r.text).toBe('from vision');
    expect(r.engine).toBe('vision');
    expect(r.failedPages).toBe(0);
    expect(calls.vision).toBe(1);
  });

  it('有 key 但 OCR 置信度低 → 兜底;OCR 良好的页不兜底', async () => {
    const { deps, calls } = makeDeps({
      shared: (_b, i) => (i === 0
        ? { ok: true, text: 'weak', lines: [{ text: 'weak', confidence: 0.2 }] }
        : okPage('good')),
      vision: () => ({ ok: true, text: 'vision text' }),
      hasKey: true,
    });
    const r = await ocrImages([blob('a'), blob('b')], deps);
    expect(r.text).toBe('vision text\n\ngood');
    expect(r.engine).toBe('vision');
    expect(calls.vision).toBe(1);
  });

  it('hasLlmKey 只在需要兜底时询问,且一次批次内只问一次', async () => {
    const { deps, calls } = makeDeps({
      shared: (_b, i) => (i === 1 ? failPage : failPage),
      vision: () => ({ ok: false, text: '' }),
      hasKey: true,
    });
    await ocrImages([blob('a'), blob('b'), blob('c')], deps);
    expect(calls.key).toBe(1);
    expect(calls.vision).toBe(3);
  });

  it('单页网络异常不中断其余页,计为失败页', async () => {
    const { deps } = makeDeps({
      shared: (_b, i) => {
        if (i === 1) throw new Error('timeout');
        return okPage(`p${i + 1}`);
      },
    });
    const r = await ocrImages([blob('a'), blob('b'), blob('c')], deps);
    expect(r.text).toBe('p1\n\np3');
    expect(r.failedPages).toBe(1);
  });

  it('全部失败 → 空文本(由调用方决定报错文案)', async () => {
    const { deps } = makeDeps({ shared: () => failPage });
    const r = await ocrImages([blob('a'), blob('b')], deps);
    expect(r.text).toBe('');
    expect(r.lines).toBe(0);
    expect(r.failedPages).toBe(2);
    expect(r.confidence).toBeNull();
  });

  it('页数超过阈值 → 逐页走异步 job(viaJob=true);否则同步', async () => {
    const seen: boolean[] = [];
    const deps: OcrDeps = {
      recognizeShared: async (_b, o) => { seen.push(o.viaJob); return okPage('x'); },
      recognizeVision: async () => ({ ok: false, text: '' }),
      hasLlmKey: async () => false,
    };
    const few = Array.from({ length: OCR_ASYNC_PAGE_THRESHOLD }, (_, i) => blob(`s${i}`));
    await ocrImages(few, deps);
    expect(seen.every((v) => v === false)).toBe(true);

    seen.length = 0;
    const many = Array.from({ length: OCR_ASYNC_PAGE_THRESHOLD + 1 }, (_, i) => blob(`m${i}`));
    await ocrImages(many, deps);
    expect(seen.every((v) => v === true)).toBe(true);
    expect(seen.length).toBe(OCR_ASYNC_PAGE_THRESHOLD + 1);
  });
});

describe('splitScreenshotQuestion (截图 → 题干 + 备注)', () => {
  it('第一条非空行为题干,其余非空行为备注', () => {
    expect(splitScreenshotQuestion('\n  What is a closure?  \n\nIt captures scope.\nLexical env.\n'))
      .toEqual({ question: 'What is a closure?', notes: 'It captures scope.\nLexical env.' });
  });

  it('只有一行 → 备注为空', () => {
    expect(splitScreenshotQuestion('Only question')).toEqual({ question: 'Only question', notes: '' });
  });

  it('空文本 → 两者皆空', () => {
    expect(splitScreenshotQuestion('  \n \n')).toEqual({ question: '', notes: '' });
  });
});
