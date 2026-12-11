import { firstValueFrom } from 'rxjs';
import { OcrApiService, OcrServiceResult } from '../api/ocr-api.service';
import { PracticeApiService } from '../api/practice-api.service';
import { AiApiService } from '../api/ai-api.service';
import { OcrDeps, SharedPageResult } from './ocr-image';

/** 单张图同步识别的超时(与共享 OCR 的最慢单图耗时同量级)。 */
export const OCR_REQUEST_TIMEOUT_MS = 180_000;
/** 异步 job 轮询间隔与总等待上限。 */
export const OCR_JOB_POLL_INTERVAL_MS = 1000;
export const OCR_JOB_MAX_WAIT_MS = 180_000;

/** Blob → 纯 base64(剥掉 data URL 前缀)。 */
export function blobToBase64(blob: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const rd = new FileReader();
    rd.onload = () => {
      const url = String(rd.result ?? '');
      const comma = url.indexOf(',');
      resolve(comma >= 0 ? url.slice(comma + 1) : url);
    };
    rd.onerror = () => reject(rd.error);
    rd.readAsDataURL(blob);
  });
}

function toPage(r: OcrServiceResult | null | undefined): SharedPageResult {
  const text = r?.text?.trim() ? r.text : '';
  const ok = r?.status === 'ok' && text.length > 0;
  const lines = (r?.lines ?? []).map((l) => ({ text: l.text, confidence: l.confidence }));
  return { ok, text: ok ? text : '', lines: ok ? lines : [] };
}

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * 生产实现的 OcrDeps:
 * - 共享 OCR:单页同步,或(viaJob)提交异步 job 后轮询;
 * - 视觉兜底:PracticeApiService.extractImageText(用户自己的 LLM key,AiGateway 视觉通道);
 * - hasLlmKey:读 AiGateway 设置的 configured 位(只读状态,不取 key)。
 */
export function buildOcrDeps(
  ocr: OcrApiService,
  practice: PracticeApiService,
  ai: AiApiService,
): OcrDeps {
  return {
    async recognizeShared(blob, { viaJob }) {
      const b64 = await blobToBase64(blob);
      const mime = blob.type || 'image/png';
      if (!viaJob) {
        const r = await firstValueFrom(ocr.recognize(b64, mime, OCR_REQUEST_TIMEOUT_MS));
        return toPage(r);
      }
      const { jobId } = await firstValueFrom(ocr.submitJob(b64, mime));
      const deadline = Date.now() + OCR_JOB_MAX_WAIT_MS;
      while (Date.now() < deadline) {
        await sleep(OCR_JOB_POLL_INTERVAL_MS);
        const s = await firstValueFrom(ocr.jobStatus(jobId));
        if (s.status === 'done') return toPage(s.result);
        if (s.status === 'failed') return { ok: false, text: '', lines: [] };
      }
      return { ok: false, text: '', lines: [] };
    },

    async recognizeVision(blob) {
      const b64 = await blobToBase64(blob);
      const r = await firstValueFrom(practice.extractImageText(b64, blob.type || 'image/png'));
      const text = r?.text?.trim() ? r.text : '';
      return { ok: r?.status === 'ok' && text.length > 0, text: r?.status === 'ok' ? text : '' };
    },

    async hasLlmKey() {
      const s = await firstValueFrom(ai.getAiSettings());
      return !!s?.configured;
    },
  };
}
