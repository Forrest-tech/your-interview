import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from './api-client';

// ============================================================================
//  AI 凭据与设置 API(module-review 2026-12 · S03)
//
//  所有密钥(LLM / 备考搜索 / Azure Speech)统一经本服务访问,全部由 AiGateway 保管与加密。
//  约定:密钥只入不出 —— 任何 GET 只回掩码;保存前后端真测,不通不入库。
// ============================================================================

/**
 * LLM 配置状态(AiGateway /api/ai/settings)。
 * configured = 用户在设置页保存过凭据;updatedAt = 最近一次保存时间。
 */
export interface AiSettingStatusDto {
  configured: boolean;
  protocol: string | null;
  displayName: string | null;
  baseUrl: string | null;
  model: string | null;
  endpoint: string | null;
  apiVersion: string | null;
  maskedKey: string | null;
  updatedAt: string | null;
}

/** 一个 provider 预设(静态数据,无密钥)。 */
export interface AiProviderPresetDto {
  /** 协议类型:openai-compatible / azure-openai / anthropic。决定后端用哪个客户端。 */
  protocol: string;
  /** 显示名,如 "DeepSeek" / "Qwen (DashScope)"。 */
  name: string;
  defaultBaseUrl: string;
  models: string[];
}

/** 提交给后端的 LLM 配置(保存与测试共用同一形状)。 */
export interface AiCredentialIn {
  protocol: string;
  apiKey: string;
  baseUrl: string | null;
  model: string;
  endpoint: string | null;
  apiVersion: string | null;
  /** 仅保存时带,用于界面回显"配置的是哪一家"。 */
  displayName?: string | null;
}

/**
 * 备考数据源配置(AiGateway 用户级)。
 * ⚠️ 搜索密钥同 LLM 口径:只回掩码,永不下发明文。
 */
export interface PrepSourceSettingsDto {
  questionBankEnabled: boolean;
  companyBackgroundEnabled: boolean;
  webExperiencesEnabled: boolean;
  glassdoorEnabled: boolean;
  /** tavily | serper | null(未配置) */
  searchProvider: string | null;
  hasSearchKey: boolean;
  maskedSearchKey: string | null;
  updatedAt: string | null;
}

/** Azure 语音凭据状态。只有掩码,永远不含明文。 */
export interface SpeechSettingStatusDto {
  hasKey: boolean;
  region: string | null;
  maskedKey: string | null;
  /** 'database' | 'none' —— 让界面能说清 key 是否已在服务端保存。 */
  source: string;
  endpoint: string | null;
}

/** 截图视觉 OCR 结果(AiGateway,2026-10-21):status ok 时 text 为识别全文。 */
export interface ImageTextDto {
  status: 'ok' | 'notConfigured' | 'unsupported' | 'failed' | string;
  text: string | null;
}

@Injectable({ providedIn: 'root' })
export class AiApiService {
  private readonly api = inject(ApiClient);

  /**
   * 把截图经用户配置的视觉模型转成文字(AiGateway 视觉通道)。status 如实返回:
   * ok / notConfigured / unsupported / failed —— 失败时 text 为 null,不编造。
   */
  extractImageText(imageBase64: string, mimeType: string): Observable<ImageTextDto> {
    return this.api.post<ImageTextDto>('/api/ai/vision/extract-text', { imageBase64, mimeType });
  }

  complete(body: unknown): Observable<{ text?: string; content?: string }> {
    return this.api.post<{ text?: string; content?: string }>('/api/ai/complete', body);
  }

  // ---------- LLM 设置 ----------

  /** 查 LLM 配置状态。只返回掩码,永远不下发明文 key。 */
  getAiSettings(): Observable<AiSettingStatusDto> {
    return this.api.get<AiSettingStatusDto>('/api/ai/settings');
  }

  /** 列出内置 provider 预设与常用模型(供下拉)。无密钥,可安全下发。 */
  listAiProviders(): Observable<AiProviderPresetDto[]> {
    return this.api.get<AiProviderPresetDto[]>('/api/ai/providers');
  }

  /** 测试一把尚未保存的候选凭据(不落库)。失败时后端返回 502(凭据错)或 400(没填全)。 */
  testAiCredential(body: AiCredentialIn):
    Observable<{ ok: boolean; message: string; sample?: string }> {
    return this.api.post<{ ok: boolean; message: string; sample?: string }>(
      '/api/ai/test-credential', body);
  }

  /** 保存 LLM 配置。后端保存前真测一次,不通不入库。 */
  saveAiSettings(body: AiCredentialIn): Observable<AiSettingStatusDto> {
    return this.api.put<AiSettingStatusDto>('/api/ai/settings', body);
  }

  /** 删除 LLM 配置(回到未配置状态)。 */
  deleteAiSettings(): Observable<void> {
    return this.api.delete<void>('/api/ai/settings');
  }

  // ---------- 备考数据源 ----------

  /** 读备考数据源配置(开关 + 搜索服务;密钥只回掩码)。 */
  getPrepSourceSettings(): Observable<PrepSourceSettingsDto> {
    return this.api.get<PrepSourceSettingsDto>('/api/ai/prep-sources/settings');
  }

  /** 保存备考数据源配置。searchApiKey 为空 = 不改原密钥。 */
  savePrepSourceSettings(body: {
    questionBankEnabled: boolean;
    companyBackgroundEnabled: boolean;
    webExperiencesEnabled: boolean;
    glassdoorEnabled: boolean;
    searchProvider: string | null;
    searchApiKey: string | null;
  }): Observable<PrepSourceSettingsDto> {
    return this.api.put<PrepSourceSettingsDto>('/api/ai/prep-sources/settings', body);
  }

  // ---------- Azure Speech 设置(S03:由 Assessment 迁入 AiGateway) ----------

  /** 查语音凭据状态。只返回掩码。 */
  getSpeechSettings(): Observable<SpeechSettingStatusDto> {
    return this.api.get<SpeechSettingStatusDto>('/api/ai/speech/settings');
  }

  /** 保存语音凭据。后端保存前真测 Azure 令牌端点,不通不入库(502)。 */
  saveSpeechSettings(key: string, region: string, endpoint?: string):
    Observable<SpeechSettingStatusDto> {
    return this.api.put<SpeechSettingStatusDto>(
      '/api/ai/speech/settings', { key, region, endpoint });
  }

  /** 删除语音凭据(回到未配置)。幂等。 */
  deleteSpeechSettings(): Observable<void> {
    return this.api.delete<void>('/api/ai/speech/settings');
  }

  /** 测试一把尚未保存的候选语音凭据(先测后存,不落库)。 */
  testSpeechCredential(key: string, region: string): Observable<{ ok: boolean; message: string }> {
    return this.api.post<{ ok: boolean; message: string }>(
      '/api/ai/speech/test-credential', { key, region });
  }
}
