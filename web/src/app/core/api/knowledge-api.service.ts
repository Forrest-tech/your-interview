import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';
import { ApiClient } from './api-client';
import {
  KnowledgeCategoryOption, KnowledgeDuplicateGroup, KnowledgeItem, KnowledgeSourceCompany, KnowledgeStats,
  KnowledgeSuggestionList, KnowledgeTopic, Paged
} from '../models/api.models';

/** 后端 ReviewOutcomeDto(POST /api/knowledge/{id}/review)。 */
export interface ReviewOutcome {
  nextReviewAt: string | null;
  intervalDays: number;
  easinessFactor: number;
  mastery: string;
  repetitionStreak: number;
}

@Injectable({ providedIn: 'root' })
export class KnowledgeApiService {
  private readonly api = inject(ApiClient);

  private static readonly BASE = '/api/knowledge';

  getItems(params?: Record<string, unknown>): Observable<Paged<KnowledgeItem>> {
    return this.api.get<Paged<KnowledgeItem>>(KnowledgeApiService.BASE, params);
  }

  getItemsByTopic(topic: string, pageSize = 100): Observable<Paged<KnowledgeItem>> {
    return this.api.get<Paged<KnowledgeItem>>(KnowledgeApiService.BASE, { topic, pageSize });
  }

  getItem<T = KnowledgeItem>(id: string): Observable<T> {
    return this.api.get<T>(`${KnowledgeApiService.BASE}/${id}`);
  }

  createItem(body: unknown): Observable<unknown> {
    return this.api.post(KnowledgeApiService.BASE, body);
  }

  updateItem<T = unknown>(id: string, body: unknown): Observable<T> {
    return this.api.put<T>(`${KnowledgeApiService.BASE}/${id}`, body);
  }

  deleteItem<T = void>(id: string, version?: number | null): Observable<T> {
    return this.api.delete<T>(`${KnowledgeApiService.BASE}/${id}`, ApiClient.ifMatch(version));
  }

  restoreItem<T = void>(id: string): Observable<T> {
    return this.api.post<T>(`${KnowledgeApiService.BASE}/${id}/restore`, {});
  }

  updateMastery<T = KnowledgeItem>(id: string, body: unknown): Observable<T> {
    return this.api.post<T>(`${KnowledgeApiService.BASE}/${id}/mastery`, body);
  }

  review(id: string, body: unknown): Observable<ReviewOutcome> {
    return this.api.post<ReviewOutcome>(`${KnowledgeApiService.BASE}/${id}/review`, body);
  }

  updateFromTech<T = void>(id: string, body: unknown): Observable<T> {
    return this.api.put<T>(`${KnowledgeApiService.BASE}/${id}/from-tech`, body);
  }

  updateBetterAnswer<T = void>(id: string, body: unknown): Observable<T> {
    return this.api.put<T>(`${KnowledgeApiService.BASE}/${id}/better-answer`, body);
  }

  getTopics(): Observable<KnowledgeTopic[]> {
    return this.api.get<KnowledgeTopic[]>(`${KnowledgeApiService.BASE}/topics`);
  }

  renameTopic<T = number>(oldName: string, newName: string): Observable<T> {
    return this.api.put<T>(`${KnowledgeApiService.BASE}/topics/rename`, { oldName, newName });
  }

  deleteTopic<T = number>(name: string): Observable<T> {
    return this.api.delete<T>(`${KnowledgeApiService.BASE}/topics/${encodeURIComponent(name)}`);
  }

  /** 导入契约与后端 InterviewCandidateRow 对齐:title/topic 必填,答案进 betterAnswer。 */
  importCandidates(body: {
    entryId?: string;
    company?: string;
    date?: string;
    roundNo?: number;
    roundStage?: string;
    applicationId?: string;
    items: {
      question: string; answer?: string; category: string;
      difficulty?: number; importance?: number; clientKey?: string;
    }[];
  }): Observable<{ created: number; skipped: number; total: number; ids: string[] }> {
    return this.api.post(`${KnowledgeApiService.BASE}/import-candidates`, {
      entryId: body.entryId ?? null,
      company: body.company ?? null,
      date: body.date ?? null,
      roundNo: body.roundNo ?? null,
      roundStage: body.roundStage ?? null,
      applicationId: body.applicationId ?? null,
      items: body.items.map(i => ({
        title: i.question.slice(0, 80),
        topic: i.category,
        question: i.question,
        difficulty: i.difficulty ?? 3,
        importance: i.importance ?? 3,
        betterAnswer: i.answer ?? null,
        clientKey: i.clientKey ?? null
      }))
    });
  }

  /** 按来源条目过滤的知识点列表(Playbook 机经面板用);分页信封取 items。 */
  listForEntry(entryId?: string): Observable<KnowledgeItem[]> {
    const params: Record<string, unknown> = { pageSize: 100 };
    if (entryId) params['entryId'] = entryId;
    return this.api.get<Paged<KnowledgeItem>>(KnowledgeApiService.BASE, params)
      .pipe(map(r => r.items ?? []));
  }

  /** 后端是两个端点:/answer 只写 myAnswer,/better-answer 只写 betterAnswer。 */
  updateAnswer(id: string, body: {
    answer?: string; betterAnswer?: string;
  }): Observable<unknown> {
    if (body.betterAnswer !== undefined) {
      return this.api.put(`${KnowledgeApiService.BASE}/${id}/better-answer`,
        { betterAnswer: body.betterAnswer });
    }
    return this.api.put(`${KnowledgeApiService.BASE}/${id}/answer`, { myAnswer: body.answer ?? null });
  }

  getStats(): Observable<KnowledgeStats> {
    return this.api.get<KnowledgeStats>(`${KnowledgeApiService.BASE}/stats`);
  }

  getDuplicates(): Observable<KnowledgeDuplicateGroup[]> {
    return this.api.get<KnowledgeDuplicateGroup[]>(`${KnowledgeApiService.BASE}/duplicates`);
  }

  getSources(): Observable<KnowledgeSourceCompany[]> {
    return this.api.get<KnowledgeSourceCompany[]>(`${KnowledgeApiService.BASE}/sources`);
  }

  merge(body: unknown): Observable<unknown> {
    return this.api.post(`${KnowledgeApiService.BASE}/merge`, body);
  }

  /** 分类列表(含空分类与卡片计数;分类管理与卡片编辑下拉共用)。 */
  getCategories(): Observable<KnowledgeCategoryOption[]> {
    return this.api.get<KnowledgeCategoryOption[]>(`${KnowledgeApiService.BASE}/categories`);
  }

  /** 新建分类;同名(大小写不敏感)后端 409 category.exists。 */
  createCategory(name: string): Observable<{ id: string }> {
    return this.api.post<{ id: string }>(`${KnowledgeApiService.BASE}/categories`, { name });
  }

  /** 改名(允许仅改大小写);占用他人名字后端 409 category.exists,提示用合并。 */
  renameCategory(id: string, name: string): Observable<{ moved: number }> {
    return this.api.put<{ moved: number }>(`${KnowledgeApiService.BASE}/categories/${id}`, { name });
  }

  /** 删除分类:卡片回落 Uncategorized;Uncategorized 本身后端 409 不可删。 */
  deleteCategory(id: string): Observable<{ moved: number }> {
    return this.api.delete<{ moved: number }>(`${KnowledgeApiService.BASE}/categories/${id}`);
  }

  /** 合并分类:源分类卡片迁入目标,源分类软删。 */
  mergeCategories(sourceId: string, targetId: string): Observable<{ moved: number }> {
    return this.api.post<{ moved: number }>(`${KnowledgeApiService.BASE}/categories/merge`,
      { sourceId, targetId });
  }

  // ---------- 知识点建议(S20) ----------

  /** 建议列表;status 默认 pending。 */
  getSuggestions(status: 'pending' | 'accepted' | 'dismissed' | 'all' = 'pending'): Observable<KnowledgeSuggestionList> {
    return this.api.get<KnowledgeSuggestionList>(`${KnowledgeApiService.BASE}/suggestions`, { status });
  }

  /** 接受一条建议。categoryId 为空走建议默认分类;answer 为空用 AI 标准答案。 */
  acceptSuggestion(id: string, body: { categoryId?: string | null; answer?: string | null } = {}):
    Observable<{ itemId: string; merged: boolean }> {
    return this.api.post<{ itemId: string; merged: boolean }>(
      `${KnowledgeApiService.BASE}/suggestions/${id}/accept`, {
        categoryId: body.categoryId ?? null,
        answer: body.answer ?? null
      });
  }

  dismissSuggestion(id: string): Observable<void> {
    return this.api.post<void>(`${KnowledgeApiService.BASE}/suggestions/${id}/dismiss`, {});
  }

  acceptAllSuggestions(): Observable<{ accepted: number }> {
    return this.api.post<{ accepted: number }>(`${KnowledgeApiService.BASE}/suggestions/accept-all`, {});
  }
}
