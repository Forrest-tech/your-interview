import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from './api-client';
import { Paged } from '../models/api.models';

// ============================ Assessment(AI 模拟)DTO ============================
// 字段名与后端 Services.Assessment/Application/AssessmentHandlers.cs 的 record 逐字对齐。
// S28:原 api.models.ts 里的 MockSession / MockQuestion / DimensionIssue / MockSessionDetail
// 与后端不符(字段名、可空性),且 mock-session 组件另起一份 DTO —— 统一收敛到这里。

/** 后端 DimensionIssueDto。 */
export interface AssessmentIssue {
  id: string;
  dimension: string;
  title: string;
  detail?: string;
  evidence?: string;
  suggestion?: string;
  severity: number;
}

/** 后端 ScoresDto(六维 + 综合 + 最弱维度)。 */
export interface AssessmentScores {
  /** S23:口述三维在打字作答时为 null(未测量),界面显示"—",绝不当 0 处理。 */
  pronunciation: number | null;
  fluency: number | null;
  sentenceIntegrity: number | null;
  structure: number;
  technicalDepth: number;
  relevance: number;
  overall: number | null;
  weakestDimension: string | null;
}

/** 后端 QuestionDto。 */
export interface AssessmentQuestion {
  id: string;
  sequence: number;
  questionText: string;
  type: string;
  difficulty: number;
  state: string;
  expectedPointsJson?: string;
  answerText?: string;
  answerDurationSeconds?: number;
  comment?: string;
  recommendedAnswer?: string;
  betterStructure?: string;
  fillerWordsJson?: string;
  overall?: number;
  scores?: AssessmentScores;
  issues: AssessmentIssue[];
  topIssueTitle?: string;
  /** ★ 票108 A09:题目行读时版本 —— 作答回传钉版,过期得 409。 */
  version?: number | null;
}

/** 后端 WeaknessBucketDto(按维度聚合的薄弱项)。 */
export interface AssessmentWeakness {
  dimension: string;
  count: number;
  avgSeverity: number;
}

/** 后端 SessionListItemDto(列表行)。 */
export interface MockSession {
  id: string;
  title: string;
  mode: string;
  topic?: string;
  companyStyle?: string;
  status: string;
  questionCount: number;
  answeredCount: number;
  scoredCount: number;
  overallScore?: number;
  startedAt: string;
  completedAt?: string;
  weakestDimension?: string;
  /** ★ 票113:列表项读时 xmin;列表删会话时 If-Match 回传,过期后端 409。 */
  version?: number | null;
}

/** 后端 SessionDetailDto(会话详情)。 */
export interface AssessmentSessionDetail {
  id: string;
  title: string;
  mode: string;
  topic?: string;
  companyStyle?: string;
  status: string;
  targetQuestionCount: number;
  language: string;
  startedAt: string;
  completedAt?: string;
  overallSummary?: string;
  priorityAction?: string;
  overallScore?: number;
  averageScores?: AssessmentScores;
  questions: AssessmentQuestion[];
  weaknesses: AssessmentWeakness[];
  /** ★ 票111 段3:会话行读时 xmin —— DELETE 时 If-Match 回传钉版。 */
  version?: number | null;
}

/** 会话结束回包(POST .../complete)。 */
export interface AssessmentSessionComplete {
  overallScore?: number;
  scoredQuestions: number;
  weaknesses: AssessmentWeakness[];
  weakestDimension?: string;
}

/** Suggest 推荐(最弱维度)—— 列表页推荐卡。 */
export interface MockSuggestion {
  title: string;
  mode: string;
  topic?: string;
  targetQuestionCount: number;
  rationale: string;
}

/** S24:会话出题上下文快照(后端 MockSessionContextDto)。 */
export interface MockSessionContext {
  applicationId: string | null;
  mode: string;
  snapshot: {
    company?: string | null;
    role?: string | null;
    budget?: number;
    usedChars?: number;
    sources?: { name: string; status: string }[];
    truncated?: string[];
    links?: { url: string; title: string | null; status: string }[];
  } | null;
}

/**
 * AI 模拟(Assessment 服务)后端访问层。
 *
 * S28:原 MockApiService(同一组 /api/assessment/sessions 端点)已并入这里,
 * 整个 Assessment 区域只有这一个客户端。练习素材(PracticeApiService)另立。
 */
@Injectable({ providedIn: 'root' })
export class AssessmentApiService {
  private readonly api = inject(ApiClient);

  private static readonly BASE = '/api/assessment/sessions';

  getSessions(params?: { page?: number; pageSize?: number }): Observable<Paged<MockSession>> {
    return this.api.get<Paged<MockSession>>(AssessmentApiService.BASE, params);
  }

  getSession(id: string): Observable<AssessmentSessionDetail> {
    return this.api.get<AssessmentSessionDetail>(`${AssessmentApiService.BASE}/${id}`);
  }

  /** S24:会话的投递归属与出题上下文快照(用于"Based on"与上下文查看)。 */
  getSessionContext(id: string): Observable<MockSessionContext> {
    return this.api.get<MockSessionContext>(`${AssessmentApiService.BASE}/${id}/context`);
  }

  createSession(body: unknown): Observable<{ id: string }> {
    return this.api.post<{ id: string }>(AssessmentApiService.BASE, body);
  }

  deleteSession(id: string, version?: number | null): Observable<void> {
    return this.api.delete<void>(`${AssessmentApiService.BASE}/${id}`, ApiClient.ifMatch(version));
  }

  answerQuestion<T = void>(sessionId: string, questionId: string, body: unknown): Observable<T> {
    return this.api.post<T>(
      `${AssessmentApiService.BASE}/${sessionId}/questions/${questionId}/answer`, body);
  }

  /** S23:口述作答(语音文件 multipart,服务端转写 + 规则评分)。 */
  answerVoice(sessionId: string, questionId: string, audio: Blob, durationSeconds: number,
    version?: number | null): Observable<void> {
    const fd = new FormData();
    fd.append('audio', audio, 'answer.webm');
    fd.append('durationSeconds', String(durationSeconds));
    if (version != null) fd.append('version', String(version));
    return this.api.postForm<void>(
      `${AssessmentApiService.BASE}/${sessionId}/questions/${questionId}/answer`, fd);
  }

  /** 票95:后端编排 AI 出题(幂等补差额)。 */
  generateQuestions(sessionId: string): Observable<{ questionCount: number }> {
    return this.api.post<{ questionCount: number }>(`${AssessmentApiService.BASE}/${sessionId}/generate`, {});
  }

  /** 票95:后端编排 AI 评分(答后调用,已评分幂等)。 */
  scoreWithAi(sessionId: string, questionId: string): Observable<{ scored: boolean }> {
    return this.api.post<{ scored: boolean }>(
      `${AssessmentApiService.BASE}/${sessionId}/questions/${questionId}/score-ai`, {});
  }

  /** 票95:Suggest 推荐(最弱维度)。ML-FIX-UI(W-UI-9):带界面语言,后端按 lang 渲染文案。 */
  suggest(questionCount = 5, lang?: string): Observable<MockSuggestion> {
    return this.api.get<MockSuggestion>('/api/assessment/suggest',
      lang ? { questionCount, lang } : { questionCount });
  }

  completeSession<T = AssessmentSessionComplete>(sessionId: string, body: unknown): Observable<T> {
    return this.api.post<T>(`${AssessmentApiService.BASE}/${sessionId}/complete`, body);
  }
}
