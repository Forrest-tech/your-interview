import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { CONTENT_GRANT_TOKEN } from '../auth/content-grant';
import {
  Application, Dashboard, InterviewDetail, InterviewEntry, KnowledgeItem, Paged
} from '../models/api.models';
import { MockSession } from './assessment-api.service';
import { MaterialNodeDto, RecordingDto } from './practice-api.service';

/** 实战机经转写稿(与 InterviewsApiService.getTranscript 同口径,仅读)。 */
export interface ContentViewTranscript {
  transcriptText: string | null;
  segmentsJson: string | null;
}

/**
 * 管理员内容查看的只读数据通道(S09)。
 * 每个请求都经 CONTENT_GRANT_TOKEN 上下文携带授权令牌,不使用管理员自己的会话令牌。
 * 只提供 GET:写操作在服务端由 ContentGrantMiddleware 以 403 拒绝,前端也不暴露写入口。
 * 路径与各模块的 typed 服务保持一致(组件不拼 /api/ 路径)。
 */
@Injectable({ providedIn: 'root' })
export class ContentViewApiService {
  private readonly http = inject(HttpClient);
  private readonly base = environment.apiBaseUrl;

  private ctx(token: string): HttpContext {
    return new HttpContext().set(CONTENT_GRANT_TOKEN, token);
  }

  /** 求职跟踪:投递列表(jobs.read)。 */
  trackerApplications(token: string, pageSize = 50): Observable<Paged<Application>> {
    return this.http.get<Paged<Application>>(`${this.base}/api/jobs/applications`, {
      params: { pageSize },
      context: this.ctx(token)
    });
  }

  /** 实战机经:条目列表(interviews.read)。 */
  playbookEntries(token: string, pageSize = 50): Observable<Paged<InterviewEntry>> {
    return this.http.get<Paged<InterviewEntry>>(`${this.base}/api/interviews`, {
      params: { pageSize },
      context: this.ctx(token)
    });
  }

  /** 实战机经:单条详情,含录音材料(assets)。 */
  playbookEntry(token: string, entryId: string): Observable<InterviewDetail> {
    return this.http.get<InterviewDetail>(`${this.base}/api/interviews/${entryId}`, { context: this.ctx(token) });
  }

  /** 实战机经:某份材料的转写稿。 */
  playbookTranscript(token: string, entryId: string, assetId: string): Observable<ContentViewTranscript> {
    return this.http.get<ContentViewTranscript>(
      `${this.base}/api/interviews/${entryId}/assets/${assetId}/transcript`, { context: this.ctx(token) });
  }

  /** 实战机经:录音回放的音频字节(带授权头;调用方用 Blob URL 播放,用完即释放)。 */
  playbookAudio(token: string, entryId: string, assetId: string): Observable<Blob> {
    return this.http.get(`${this.base}/api/interviews/${entryId}/assets/${assetId}/audio`,
      { responseType: 'blob', context: this.ctx(token) });
  }

  /** 技术栈:知识条目列表(knowledge.read)。 */
  techStackItems(token: string, pageSize = 50): Observable<Paged<KnowledgeItem>> {
    return this.http.get<Paged<KnowledgeItem>>(`${this.base}/api/knowledge`, {
      params: { pageSize },
      context: this.ctx(token)
    });
  }

  /** 练习:素材树(mock.read)。 */
  practiceMaterials(token: string): Observable<MaterialNodeDto[]> {
    return this.http.get<MaterialNodeDto[]>(`${this.base}/api/assessment/materials`, { context: this.ctx(token) });
  }

  /** 练习:全部录音(mock.read)。 */
  practiceRecordings(token: string): Observable<RecordingDto[]> {
    return this.http.get<RecordingDto[]>(`${this.base}/api/assessment/recordings`, { context: this.ctx(token) });
  }

  /** 练习:录音回放的音频字节(带授权头;Blob URL 由调用方释放)。 */
  practiceRecordingAudio(token: string, recordingId: string): Observable<Blob> {
    return this.http.get(`${this.base}/api/assessment/recordings/${recordingId}/audio`,
      { responseType: 'blob', context: this.ctx(token) });
  }

  /** 模拟面试:会话列表(mock.read)。 */
  mockSessions(token: string, pageSize = 50): Observable<Paged<MockSession>> {
    return this.http.get<Paged<MockSession>>(`${this.base}/api/assessment/sessions`, {
      params: { pageSize },
      context: this.ctx(token)
    });
  }

  /** 数据分析:仪表盘读模型(analytics.read)。 */
  analyticsDashboard(token: string): Observable<Dashboard> {
    return this.http.get<Dashboard>(`${this.base}/api/analytics/dashboard`, { context: this.ctx(token) });
  }
}
