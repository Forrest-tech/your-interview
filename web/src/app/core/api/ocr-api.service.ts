import { Injectable, inject } from '@angular/core';
import { Observable, timeout } from 'rxjs';
import { ApiClient } from './api-client';

/** 共享 OCR 单次结果(sync 响应体,或 job 完成后的 result)。 */
export interface OcrServiceResult {
  status: string;
  text: string | null;
  lines?: { text: string; confidence: number }[];
  droppedLines?: number;
}

/** 异步 job 状态:running / done(带 result)/ failed(带 error)。 */
export interface OcrJobStatus {
  jobId: string;
  status: 'running' | 'done' | 'failed' | string;
  result?: OcrServiceResult;
  error?: string;
}

@Injectable({ providedIn: 'root' })
export class OcrApiService {
  private readonly api = inject(ApiClient);

  /** 共享 OCR 服务基址；未配置时回落网关 /api/ocr。 */
  get baseUrl(): string {
    return (globalThis as { __SHARED_OCR_BASE_URL__?: string }).__SHARED_OCR_BASE_URL__ ?? '/api/ocr';
  }

  /** 同步识别一张图(网关要求登录,按用户限 30 次/分钟)。 */
  recognize(imageBase64: string, mimeType: string, timeoutMs: number): Observable<OcrServiceResult> {
    return this.api.post<OcrServiceResult>(`${this.baseUrl}/v1/ocr`, { imageBase64, mimeType })
      .pipe(timeout(timeoutMs));
  }

  /** 提交异步识别 job(多页 PDF 用);返回 jobId。 */
  submitJob(imageBase64: string, mimeType: string): Observable<{ jobId: string }> {
    return this.api.post<{ jobId: string }>(`${this.baseUrl}/v1/ocr/jobs`, { imageBase64, mimeType });
  }

  /** 查询异步 job 状态。 */
  jobStatus(jobId: string): Observable<OcrJobStatus> {
    return this.api.get<OcrJobStatus>(`${this.baseUrl}/v1/ocr/jobs/${encodeURIComponent(jobId)}`);
  }
}
