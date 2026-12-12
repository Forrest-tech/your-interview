import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from './api-client';
import { ActionCenter, AnswerTemplate, Application, Communication, Company, JdSection, Paged } from '../models/api.models';
import { ApplicationStatus } from '../models/api.models';
import type { JobsBackup } from '../../features/tracker/tracker-backup.helpers';

/** S30:备份恢复对账(新建行 / 实际改动行;重复恢复同一份文件两者为 0)。 */
export interface BackupRestoreResultDto {
  created: number;
  updated: number;
}

/** 后端 ParsedJdDto。Status: Ok / Partial / Failed。 */
export interface ParsedJd {
  sourceKind: 'Url' | 'Text' | 'Image' | string;
  status: 'Ok' | 'Partial' | 'Failed' | string;
  /** FUN-07(票35):结构化码列表(原 message 中文句已移除),前端 parseMessageText 本地化。 */
  messageCodes: string[];
  company: string | null;
  role: string | null;
  location: string | null;
  salary: string | null;
  workMode: string | null;
  jobType: string | null;
  jdSummary: string | null;
  matchKeywords: string | null;
  priority: string | null;
  link: string | null;
  jdText: string | null;
  companyDescription: string | null;
  requirements: string | null;
  benefits: string | null;
  /** 票 154：解析出的动态小节（原标题原顺序；LinkedIn 抓取路径不返回，走 legacy）。 */
  sections?: JdSection[] | null;
  workAuthorization: string | null;
  deadline: string | null;
  detectedSource: string | null;
  confidence: Record<string, number>;
  usedAi: boolean;
  needsManualReview: boolean;
}

/** 后端 ParsedInviteDto。 */
export interface ParsedInvite {
  status: 'Ok' | 'Partial' | 'Failed' | string;
  /** FUN-07(票35):结构化码列表(原 message 中文句已移除),前端 parseMessageText 本地化。 */
  messageCodes: string[];
  company: string | null;
  role: string | null;
  roundNo: number | null;
  stage: string | null;
  scheduledAt: string | null;
  location: string | null;
  format: string | null;
  interviewer: string | null;
  rawLink: string | null;
  confidence: Record<string, number>;
  usedAi: boolean;
  needsManualReview: boolean;
}

/** 后端 FavoriteDto(COD-10a/票14):收藏 = (applicationId + createdAt)。 */
export interface FavoriteDto {
  applicationId: string;
  createdAt: string;
}

/** 后端 ApplicationQuestionDto(COD-10a/票14):按投递自备问题。 */
export interface ApplicationQuestionDto {
  id: string;
  applicationId: string;
  text: string;
  sortOrder: number;
  createdAt: string;
  updatedAt: string | null;
}

/** S24:模拟面试的投递上下文(GET applications/{id}/interview-context)。 */
export interface InterviewContext {
  company: { name: string; profile: string | null };
  role: string;
  jdText: string | null;
  jdSourceUrl: string | null;
  resumeText: string | null;
  resumeKind: string;
  links: { url: string; title: string | null; text: string | null; status: string; fetchedAt: string }[];
  linksFetchedAt: string | null;
}

/** 一次性导入(localStorage → 后端)的对账结果。 */
export interface ImportResultDto {
  imported: number;
  total: number;
}

/** 票73 / S16:账号级 Tracker 偏好(停滞阈值、每周目标)。version = 读时 xmin,保存时回传。 */
export interface TrackerPreferencesDto {
  staleDays: number;
  weeklyGoal: number;
  version: number;
}

/** 票73 / S16:一次性本地导入的结果。 */
export interface TrackerPreferencesImportResultDto {
  weeklyGoalImported: boolean;
  ghostingDismissalsImported: number;
}

/** 建档结果。 */
export interface SmartAddResult {
  applicationId: string;
  companyId: string;
  companyName: string;
  companyCreated: boolean;
  status: string;
}

/** 邀请关联结果。 */
export interface LinkInviteResult {
  applicationId: string;
  roundNo: number;
  status: string;
}

/** 后端 InterviewStatsDto 的子集 —— 顶部只放最该看的几个数。 */
export interface InterviewStats {
  totalEntries: number;
  analyzed: number;
  pendingAnalysis: number;
  gotStuckQuestions: number;
  averageOverallScore?: number;
}

/** 票 150:单家 logo 刷新结果(Status ∈ Updated / Cleaned / Unchanged / NoLogoFound)。 */
export interface RefreshLogoResult {
  companyId: string;
  status: string;
  logoUrl?: string | null;
}

/** 票 150:批量回填结果(成功 / 跳过 / 失败三数 + 清洗数 + 失败公司名清单)。 */
export interface BackfillLogosResult {
  success: number;
  skipped: number;
  failed: number;
  cleaned: number;
  failedCompanies: string[];
  /** 票 249 C3-reporting:跳过公司名(本轮未找到可用 logo)与待消歧公司名(Wikidata 平局)。 */
  skippedCompanies?: string[];
  ambiguousCompanies?: string[];
}

/** 后端 CompanySummaryDto。 */
export interface CompanySummary {
  companyId: string;
  companyName: string;
  entryCount: number;
  analyzedCount: number;
  averageScore?: number;
  latestInterviewDate?: string;
  latestResult?: string;
}

/** 后端 CoverageCategoryDto。 */
export interface CoverageRow {
  category: string;
  askedCount: number;
  stuckCount: number;
  masteredCount: number;
  interviews: string[];
}

@Injectable({ providedIn: 'root' })
export class JobsApiService {
  private readonly api = inject(ApiClient);

  private static readonly BASE = '/api/jobs';

  getStats(): Observable<InterviewStats> {
    return this.api.get<InterviewStats>(`${JobsApiService.BASE}/stats`);
  }

  getActionCenter(): Observable<ActionCenter> {
    return this.api.get<ActionCenter>(`${JobsApiService.BASE}/action-center`);
  }

  getApplications<T = unknown>(params?: Record<string, unknown>): Observable<Paged<T>> {
    return this.api.get<Paged<T>>(`${JobsApiService.BASE}/applications`, params);
  }

  /** S24:投递上下文。refresh=true 绕过 24 小时外链缓存;links=false 不抓外链。 */
  getInterviewContext(id: string, opts: { refresh?: boolean; links?: boolean } = {}): Observable<InterviewContext> {
    const params: Record<string, unknown> = {};
    if (opts.refresh) params['refresh'] = true;
    if (opts.links === false) params['links'] = false;
    return this.api.get<InterviewContext>(`${JobsApiService.BASE}/applications/${id}/interview-context`, params);
  }

  getApplication(id: string): Observable<Application> {
    return this.api.get<Application>(`${JobsApiService.BASE}/applications/${id}`);
  }

  createApplication<T = { id: string }>(body: unknown): Observable<T> {
    return this.api.post<T>(`${JobsApiService.BASE}/applications`, body);
  }

  updateApplication<T = void>(id: string, body: unknown): Observable<T> {
    return this.api.put<T>(`${JobsApiService.BASE}/applications/${id}`, body);
  }

  deleteApplication<T = void>(id: string, version?: number | null): Observable<T> {
    return this.api.delete<T>(`${JobsApiService.BASE}/applications/${id}`, ApiClient.ifMatch(version));
  }

  changeStatus<T = void>(id: string, status: ApplicationStatus, note?: string | null): Observable<T> {
    return this.api.post<T>(`${JobsApiService.BASE}/applications/${id}/status`, { status, note });
  }

  archive<T = void>(id: string): Observable<T> {
    return this.api.post<T>(`${JobsApiService.BASE}/applications/${id}/archive`, {});
  }

  unarchive<T = void>(id: string): Observable<T> {
    return this.api.post<T>(`${JobsApiService.BASE}/applications/${id}/unarchive`, {});
  }

  updateOutreach<T = void>(id: string, body: {
    posterName?: string | null;
    needsConnectFirst: boolean;
    message: string | null;
  }): Observable<T> {
    return this.api.put<T>(`${JobsApiService.BASE}/applications/${id}/outreach`, body);
  }

  // ---------- 智能粘贴(需求 6.2.2 / 6.2.3) ----------

  /** 解析粘贴的 JD 链接 / 文本 / 图片,返回可编辑草稿(S28:唯一 parseJd,原未用副本已删)。 */
  parseJd(raw: string, useAi = true): Observable<ParsedJd> {
    return this.api.post<ParsedJd>(`${JobsApiService.BASE}/parse-jd`, { raw, useAi });
  }

  /** 按公司名解析或创建公司,返回其 id(已存在直接返回,不重复创建)。 */
  resolveCompany(name: string): Observable<{ id: string }> {
    return this.api.post<{ id: string }>(`${JobsApiService.BASE}/companies`, { name });
  }

  /** 2026-10-19:LinkedIn 职位页自动抓取（后端用登录态）。 */
  fetchLinkedIn(url: string): Observable<any> {
    return this.api.post<any>(`${JobsApiService.BASE}/fetch-linkedin`, { url });
  }

  /** 把(用户改过的)草稿落成公司与投递记录。 */
  smartAdd(body: {
    company: string; role: string; location?: string | null; salary?: string | null;
    workMode?: string | null; jobType?: string | null; jdSummary?: string | null; matchKeywords?: string | null;
    priority?: string | null; link?: string | null; jdText?: string | null;
    source?: string | null; status?: string | null; deadline?: string | null;
    companyDescription?: string | null; workAuthorization?: string | null;
    requirements?: string | null; benefits?: string | null;
    // 票 150:解析到的真实 logo(li-logo),后端 SmartAdd 全链路透传落库。
    logoUrl?: string | null;
    // 票 154：对话框编辑后的小节 JSON（非 null 时后端以此为准并重算投影）。
    sectionsJson?: string | null;
  }): Observable<SmartAddResult> {
    return this.api.post<SmartAddResult>(`${JobsApiService.BASE}/applications/smart-add`, body);
  }

  /** 解析面试邀请邮件/消息。 */
  parseInvite(raw: string, useAi = true): Observable<ParsedInvite> {
    return this.api.post<ParsedInvite>(`${JobsApiService.BASE}/parse-invite`, { raw, useAi });
  }

  /**
   * 一键关联邀请:登记轮次并推进状态。
   * 后端会顺带发出"邀请已登记"事件去建机经草稿,所以这里只调一次即可。
   */
  linkInvite(applicationId: string, body: {
    stage: string | null; scheduledDate: string | null; interviewer: string | null;
    format: string | null; notes: string | null;
  }): Observable<LinkInviteResult> {
    return this.api.post<LinkInviteResult>(
      `${JobsApiService.BASE}/applications/${applicationId}/invite`, body);
  }

  // ---------- 申请问答库(用户级) ----------

  listAnswerTemplates(category?: string): Observable<AnswerTemplate[]> {
    return this.api.get<AnswerTemplate[]>(
      `${JobsApiService.BASE}/answer-templates`, category ? { category } : {});
  }

  createAnswerTemplate(body: { category: string; question: string; answer: string }):
    Observable<{ id: string }> {
    return this.api.post<{ id: string }>(`${JobsApiService.BASE}/answer-templates`, body);
  }

  updateAnswerTemplate(id: string, body: { category: string; question: string; answer: string; version?: number | null }):
    Observable<void> {
    return this.api.put<void>(`${JobsApiService.BASE}/answer-templates/${id}`, body);
  }

  deleteAnswerTemplate(id: string): Observable<void> {
    return this.api.delete<void>(`${JobsApiService.BASE}/answer-templates/${id}`);
  }

  // ---------- 沟通记录(投递级;Tracker 与 Playbook 共用同一套端点) ----------

  listCommunications(applicationId: string): Observable<Communication[]> {
    return this.api.get<Communication[]>(
      `${JobsApiService.BASE}/applications/${applicationId}/communications`);
  }

  createCommunication(applicationId: string, body: {
    type: string; subject?: string | null; content: string;
    contactName?: string | null; contactEmail?: string | null; occurredAt: string;
    metaJson?: string | null; handlingStatus?: string | null;
  }): Observable<{ id: string }> {
    return this.api.post<{ id: string }>(
      `${JobsApiService.BASE}/applications/${applicationId}/communications`, body);
  }

  updateCommunication(applicationId: string, commId: string, body: {
    type: string; subject: string | null; content: string;
    contactName: string | null; contactEmail: string | null; occurredAt: string;
    version?: number | null;
  }): Observable<void> {
    return this.api.put<void>(
      `${JobsApiService.BASE}/applications/${applicationId}/communications/${commId}`, body);
  }

  /** 沟通记录的处理元数据(提取安排 / 处理状态),与正文分开保存。 */
  setCommunicationMeta(applicationId: string, commId: string, body: {
    metaJson?: string | null;
    handlingStatus?: string | null;
  }): Observable<void> {
    return this.api.put<void>(
      `${JobsApiService.BASE}/applications/${applicationId}/communications/${commId}/meta`, body);
  }

  deleteCommunication(applicationId: string, commId: string): Observable<void> {
    return this.api.delete<void>(
      `${JobsApiService.BASE}/applications/${applicationId}/communications/${commId}`);
  }

  // ---------- S30:Tracker 备份(后端为准) ----------

  /** 当前用户的 Tracker 备份(公司、投递含历史、收藏、自备问题、问答库、沟通记录、偏好)。 */
  getBackup(): Observable<JobsBackup> {
    return this.api.get<JobsBackup>(`${JobsApiService.BASE}/backup`);
  }

  /** 从备份恢复:按 id 幂等 upsert;含他人账号 id → 409(整份拒绝)。 */
  restoreBackup(backup: JobsBackup): Observable<BackupRestoreResultDto> {
    return this.api.post<BackupRestoreResultDto>(`${JobsApiService.BASE}/backup/restore`, backup);
  }

  // ---------- Tracker 收藏(COD-10a/票14,原 localStorage yi-tracker-favorites) ----------

  listFavorites(): Observable<FavoriteDto[]> {
    return this.api.get<FavoriteDto[]>(`${JobsApiService.BASE}/favorites`);
  }

  addFavorite(applicationId: string): Observable<void> {
    return this.api.put<void>(`${JobsApiService.BASE}/favorites/${applicationId}`, {});
  }

  removeFavorite(applicationId: string): Observable<void> {
    return this.api.delete<void>(`${JobsApiService.BASE}/favorites/${applicationId}`);
  }

  /** 一次性导入本地收藏(幂等,后端按归属+去重处理,返回对账)。 */
  importFavorites(applicationIds: string[]): Observable<ImportResultDto> {
    return this.api.post<ImportResultDto>(`${JobsApiService.BASE}/favorites/import`, { applicationIds });
  }

  // ---------- 按投递自备问题(COD-10a/票14,原 localStorage yi-tracker-questions-{id}) ----------

  listQuestions(applicationId: string): Observable<ApplicationQuestionDto[]> {
    return this.api.get<ApplicationQuestionDto[]>(
      `${JobsApiService.BASE}/applications/${applicationId}/questions`);
  }

  addQuestion(applicationId: string, text: string): Observable<{ id: string }> {
    return this.api.post<{ id: string }>(
      `${JobsApiService.BASE}/applications/${applicationId}/questions`, { text });
  }

  deleteQuestion(applicationId: string, questionId: string): Observable<void> {
    return this.api.delete<void>(
      `${JobsApiService.BASE}/applications/${applicationId}/questions/${questionId}`);
  }

  /** 一次性导入某条投递的本地自备问题(幂等,后端按正文去重,返回对账)。 */
  importQuestions(applicationId: string, questions: string[]): Observable<ImportResultDto> {
    return this.api.post<ImportResultDto>(
      `${JobsApiService.BASE}/applications/${applicationId}/questions/import`, { questions });
  }

  // ---------- 票73 / S16:账号级偏好、停滞阈值、「不再提示」(按投递) ----------

  getPreferences(): Observable<TrackerPreferencesDto> {
    return this.api.get<TrackerPreferencesDto>(`${JobsApiService.BASE}/preferences`);
  }

  /** 整体保存(后端校验区间;version 回传用于乐观并发)。 */
  putPreferences(body: { staleDays: number; weeklyGoal: number; version?: number }): Observable<TrackerPreferencesDto> {
    return this.api.put<TrackerPreferencesDto>(`${JobsApiService.BASE}/preferences`, body);
  }

  /** 一次性导入 localStorage 旧数据:只填补缺失值,幂等。 */
  importPreferences(body: { weeklyGoal?: number | null; ghostingDismissed: string[] }): Observable<TrackerPreferencesImportResultDto> {
    return this.api.post<TrackerPreferencesImportResultDto>(`${JobsApiService.BASE}/preferences/import`, body);
  }

  listGhostingDismissals(): Observable<string[]> {
    return this.api.get<string[]>(`${JobsApiService.BASE}/ghosting-dismissals`);
  }

  addGhostingDismissal(applicationId: string): Observable<void> {
    return this.api.put<void>(`${JobsApiService.BASE}/ghosting-dismissals/${applicationId}`, {});
  }

  removeGhostingDismissal(applicationId: string): Observable<void> {
    return this.api.delete<void>(`${JobsApiService.BASE}/ghosting-dismissals/${applicationId}`);
  }

  saveApplicationJd<T = void>(id: string, body: { jdText: string | null; jdSourceUrl?: string | null; version?: number | null }): Observable<T> {
    return this.api.put<T>(`${JobsApiService.BASE}/applications/${id}/jd`, body);
  }

  // ---------- 简历 ----------

  getResumeText(): Observable<{ resumeText: string | null; version?: number; rowVersion?: number }> {
    return this.api.get<{ resumeText: string | null }>(`${JobsApiService.BASE}/resume-text`);
  }

  saveResumeText(body: unknown): Observable<unknown> {
    return this.api.put(`${JobsApiService.BASE}/resume-text`, body);
  }

  /** 清空服务端简历正文（回到未设置状态）。 */
  deleteResumeText(): Observable<unknown> {
    return this.api.delete(`${JobsApiService.BASE}/resume-text`);
  }

  uploadResumeFile(file: File, version?: number | null): Observable<unknown> {
    return this.api.upload(`${JobsApiService.BASE}/resume-file`, file, undefined, ApiClient.ifMatch(version));
  }

  getResumeFileMeta(): Observable<{ fileName: string }> {
    return this.api.get<{ fileName: string }>(`${JobsApiService.BASE}/resume-file/meta`);
  }

  uploadResumeFileForm(fd: FormData, version?: number | null): Observable<unknown> {
    return this.api.postForm(`${JobsApiService.BASE}/resume-file`, fd, ApiClient.ifMatch(version));
  }

  getResumeFile(): Observable<Blob> {
    return this.api.getBlob(`${JobsApiService.BASE}/resume-file`);
  }

  deleteResumeFile(): Observable<unknown> {
    return this.api.delete(`${JobsApiService.BASE}/resume-file`);
  }

  getApplicationResume(appId: string): Observable<{ kind?: string; fileName?: string | null; textContent?: string | null }> {
    return this.api.get<{ kind?: string; fileName?: string | null; textContent?: string | null }>(
      `${JobsApiService.BASE}/applications/${appId}/resume`);
  }

  uploadApplicationResume<T = unknown>(appId: string, fd: FormData, version?: number | null): Observable<T> {
    return this.api.postForm<T>(`${JobsApiService.BASE}/applications/${appId}/resume`, fd, ApiClient.ifMatch(version));
  }

  /** S13:粘贴定制简历文本(无 PDF)→ 该投递的 tailored 简历。 */
  saveApplicationResumeText<T = unknown>(appId: string, textContent: string): Observable<T> {
    return this.api.post<T>(`${JobsApiService.BASE}/applications/${appId}/resume-text`, { textContent });
  }

  deleteApplicationResume<T = unknown>(appId: string): Observable<T> {
    return this.api.delete<T>(`${JobsApiService.BASE}/applications/${appId}/resume`);
  }

  getApplicationResumeFile(appId: string): Observable<Blob> {
    return this.api.getBlob(`${JobsApiService.BASE}/applications/${appId}/resume-file`);
  }

  /** S13:按名称查公司(Playbook 关联/新建投递时用于定位 companyId)。 */
  listCompanies(search?: string): Observable<Company[]> {
    return this.api.get<Company[]>(`${JobsApiService.BASE}/companies`, search ? { search } : undefined);
  }

  /** S13:新建公司(Playbook「从条目新建投递」在无同名公司时调用)。 */
  createCompany(body: { name: string }): Observable<{ id: string }> {
    return this.api.post<{ id: string }>(`${JobsApiService.BASE}/companies`, body);
  }

  getCompany(id: string): Observable<Company> {
    return this.api.get<Company>(`${JobsApiService.BASE}/companies/${id}`);
  }

  /** 票142 R-142-3:写公司情报长文本(走现有 PUT companies/{id}/profile)。 */
  setCompanyProfile<T = void>(id: string, body: {
    profile: string | null; profileSourcesJson?: string | null; version?: number | null;
  }): Observable<T> {
    return this.api.put<T>(`${JobsApiService.BASE}/companies/${id}/profile`, body);
  }

  /** 票142 R-142-11:抓取公司简介(只取数、不写库)。 */
  fetchCompanyProfile(id: string): Observable<{
    candidateText?: string | null; sourceUrl?: string | null; notFound?: boolean; tried?: string[];
  }> {
    return this.api.post<{
      candidateText?: string | null; sourceUrl?: string | null; notFound?: boolean; tried?: string[];
    }>(`${JobsApiService.BASE}/companies/${id}/fetch-profile`, {});
  }

  /** 票 150:更新公司基本资料(手动补 Logo URL 走此端点,无需新端点)。 */
  updateCompany(id: string, body: unknown): Observable<void> {
    return this.api.put(`${JobsApiService.BASE}/companies/${id}`, body);
  }

  /** 票 150:按公司显式触发 logo 刷新(LinkedIn 重提 → Website 派生)。 */
  refreshLogo(companyId: string): Observable<RefreshLogoResult> {
    return this.api.post<RefreshLogoResult>(`${JobsApiService.BASE}/companies/${companyId}/refresh-logo`, {});
  }

  /** 票 150:批量回填全部空 logo 公司(管理员权限;执行规模待 U-150-5 盘点后确认)。 */
  backfillLogos(): Observable<BackfillLogosResult> {
    return this.api.post<BackfillLogosResult>(`${JobsApiService.BASE}/companies/backfill-logos`, {});
  }

  // ---------- 求职信 ----------

  getCoverLetter<T = unknown>(appId: string): Observable<T> {
    return this.api.get<T>(`${JobsApiService.BASE}/applications/${appId}/cover-letter`);
  }

  getCoverLetterReadiness<T = unknown>(appId: string): Observable<T> {
    return this.api.get<T>(`${JobsApiService.BASE}/applications/${appId}/cover-letter/readiness`);
  }

  generateCoverLetter<T = unknown>(appId: string, body: {
    extraInstructions?: string | null;
    overwrite?: boolean;
  }): Observable<T> {
    return this.api.post<T>(`${JobsApiService.BASE}/applications/${appId}/cover-letter/generate`, body);
  }

  saveCoverLetter<T = unknown>(appId: string, content: string, version?: number | null): Observable<T> {
    // 票101:回传读时 xmin(过期后端 409);不传 = 旧行为不钉版
    return this.api.put<T>(`${JobsApiService.BASE}/applications/${appId}/cover-letter`, { content, version: version ?? null });
  }

  finalizeCoverLetter<T = unknown>(appId: string): Observable<T> {
    return this.api.post<T>(`${JobsApiService.BASE}/applications/${appId}/cover-letter/final`, {});
  }

  deleteCoverLetter<T = unknown>(appId: string): Observable<T> {
    return this.api.delete<T>(`${JobsApiService.BASE}/applications/${appId}/cover-letter`);
  }
}
