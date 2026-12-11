/**
 * 共享 OCR 的纯逻辑层(S27 · 简历 / 投递智能粘贴 / 技术栈截图共用)。
 *
 * 刻意**不引入** Angular 与 pdf.js:这里只放判定与拼接,Jest(node 环境)可直接加载。
 * 真实的网络调用经 `OcrDeps` 注入(见 ocr-runner.ts),便于单测替身。
 *
 * 口径(与既有截图管线一致,票 59 / intake-panel):
 * - 主通道 = 共享 OCR 服务(本地 RapidOCR,图片不出本地);
 * - 视觉兜底 = 用户自己配置的 LLM key(AiGateway 视觉通道),仅在 **有 key** 且
 *   OCR 不可用(失败 / 空文本 / 平均置信度低于阈值)时使用,结果标注为 'vision';
 * - 没有 key 时绝不调用视觉通道,OCR 不可用即如实失败。
 */

/** PDF 逐页可提取文字少于该字数(非空白字符,按页平均)即判为扫描件,走 OCR。 */
export const OCR_PDF_MIN_CHARS_PER_PAGE = 50;

/**
 * OCR 平均置信度下限。与服务端 `OCR_MIN_CONFIDENCE`(src/ocr-service/app.py,默认 0.5)
 * 同值:服务端按行过滤的阈值,在前端按页平均后再用于兜底判定。
 */
export const OCR_MIN_CONFIDENCE = 0.5;

/** 超过该页数的 PDF 逐页走异步 job 端点(提交 + 轮询),避免单次同步请求过长。 */
export const OCR_ASYNC_PAGE_THRESHOLD = 5;

/** PDF 渲染为图片时的缩放倍数(2× 提高小字识别率)。 */
export const OCR_PDF_RENDER_SCALE = 2;

export type OcrEngine = 'ocr' | 'vision';

export interface OcrLine {
  text: string;
  confidence: number;
}

/** 共享 OCR 对单页的结果。ok = 服务返回 ok 且文本非空。 */
export interface SharedPageResult {
  ok: boolean;
  text: string;
  lines: OcrLine[];
}

/** 视觉兜底对单页的结果。ok = 视觉通道返回 ok 且文本非空。 */
export interface VisionPageResult {
  ok: boolean;
  text: string;
}

/** 网络依赖注入点。生产实现见 ocr-runner.ts;单测用替身。 */
export interface OcrDeps {
  recognizeShared(blob: Blob, opts: { viaJob: boolean }): Promise<SharedPageResult>;
  recognizeVision(blob: Blob): Promise<VisionPageResult>;
  /** 用户是否已配置 LLM key。只在确实需要兜底时才被调用。 */
  hasLlmKey(): Promise<boolean>;
}

export interface OcrImagesResult {
  /** 各页文本按顺序拼接(空页跳过)。 */
  text: string;
  /** 非空文本行数。 */
  lines: number;
  /** 任一页走了视觉兜底即为 'vision'(界面必须标注),否则 'ocr'。 */
  engine: OcrEngine;
  /** 共享 OCR 行的平均置信度;没有任何 OCR 行时为 null(如全部走视觉)。 */
  confidence: number | null;
  /** 最终仍无文本的页数(用于如实报告部分失败)。 */
  failedPages: number;
}

/**
 * 判定 PDF 是否为扫描件:非空白字符按页平均 < 阈值即需要 OCR。
 * 没有页的 PDF 不需要 OCR(返回 false,由调用方按"无文本"处理)。
 */
export function pdfNeedsOcr(pageTexts: string[]): boolean {
  if (pageTexts.length === 0) return false;
  const chars = pageTexts.reduce((n, t) => n + t.replace(/\s+/g, '').length, 0);
  return chars / pageTexts.length < OCR_PDF_MIN_CHARS_PER_PAGE;
}

/** 按页序拼接文本:去掉首尾空白,跳过空页,页与页之间空一行。 */
export function joinOcrPages(pages: string[]): string {
  return pages.map((p) => p.trim()).filter((p) => p.length > 0).join('\n\n');
}

/** 行置信度平均值;没有行返回 null。 */
export function meanConfidence(lines: OcrLine[]): number | null {
  if (lines.length === 0) return null;
  const sum = lines.reduce((s, l) => s + l.confidence, 0);
  return sum / lines.length;
}

/**
 * 单页 OCR 是否"可用":服务成功、有文本,且(若有行信息)平均置信度不低于阈值。
 * 不可用的页才会考虑视觉兜底。
 */
export function isOcrPageUsable(page: { ok: boolean; text: string; lines: OcrLine[] }): boolean {
  if (!page.ok || page.text.trim().length === 0) return false;
  const conf = meanConfidence(page.lines);
  return conf === null || conf >= OCR_MIN_CONFIDENCE;
}

/** 兜底判定:OCR 不可用 **且** 用户有 LLM key 才回落视觉。 */
export function shouldFallbackToVision(input: { ocrUsable: boolean; hasLlmKey: boolean }): boolean {
  return !input.ocrUsable && input.hasLlmKey;
}

/** 文本的非空行数。 */
export function countTextLines(text: string): number {
  return text.split('\n').filter((l) => l.trim().length > 0).length;
}

/**
 * 截图文本 → 技术栈卡片的「题干 + 备注」。
 * 第一条非空行是题干,其余非空行合并为备注(按原顺序,换行保留)。
 */
export function splitScreenshotQuestion(text: string): { question: string; notes: string } {
  const lines = text.split('\n').map((l) => l.trim());
  const first = lines.findIndex((l) => l.length > 0);
  if (first < 0) return { question: '', notes: '' };
  const notes = lines.slice(first + 1).filter((l) => l.length > 0).join('\n');
  return { question: lines[first], notes };
}

/**
 * 多张图片(或 PDF 的多页)依次识别,按输入顺序拼接。
 *
 * 逐页规则:
 * 1. 先走共享 OCR;
 * 2. 若该页 OCR 不可用,且用户有 LLM key,则走视觉兜底并标注 vision;
 * 3. 没有 key 时不调用视觉通道(hasLlmKey 只在需要兜底时才被询问,且只问一次)。
 * 单页异常(网络/超时/服务错误)按"该页不可用"处理,不中断其余页。
 */
export async function ocrImages(blobs: Blob[], deps: OcrDeps): Promise<OcrImagesResult> {
  const asyncPages = blobs.length > OCR_ASYNC_PAGE_THRESHOLD;
  let keyPromise: Promise<boolean> | null = null;
  const hasKey = (): Promise<boolean> => (keyPromise ??= deps.hasLlmKey().catch(() => false));

  const pageTexts: string[] = [];
  const allLines: OcrLine[] = [];
  let usedVision = false;
  let failedPages = 0;

  for (const blob of blobs) {
    let shared: SharedPageResult = { ok: false, text: '', lines: [] };
    try {
      shared = await deps.recognizeShared(blob, { viaJob: asyncPages });
    } catch {
      shared = { ok: false, text: '', lines: [] };
    }

    const ocrUsable = isOcrPageUsable(shared);
    if (ocrUsable) {
      pageTexts.push(shared.text);
      allLines.push(...shared.lines);
      continue;
    }

    if (shouldFallbackToVision({ ocrUsable, hasLlmKey: await hasKey() })) {
      let vision: VisionPageResult = { ok: false, text: '' };
      try {
        vision = await deps.recognizeVision(blob);
      } catch {
        vision = { ok: false, text: '' };
      }
      if (vision.ok && vision.text.trim().length > 0) {
        usedVision = true;
        pageTexts.push(vision.text);
        continue;
      }
    }
    failedPages += 1;
  }

  const text = joinOcrPages(pageTexts);
  return {
    text,
    lines: countTextLines(text),
    engine: usedVision ? 'vision' : 'ocr',
    confidence: meanConfidence(allLines),
    failedPages,
  };
}
