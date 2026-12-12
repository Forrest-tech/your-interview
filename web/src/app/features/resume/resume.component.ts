import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSnackBar } from '@angular/material/snack-bar';
import { I18nService } from '../../core/i18n/i18n.service';
import { JobsApiService } from '../../core/api/jobs-api.service';
import { extractPdfPageTexts, renderPdfPagesToPng } from '../../core/utils/pdf-text';
import { OcrApiService } from '../../core/api/ocr-api.service';
import { PracticeApiService } from '../../core/api/practice-api.service';
import { AiApiService } from '../../core/api/ai-api.service';
import { OcrEngine, OCR_PDF_RENDER_SCALE, ocrImages, pdfNeedsOcr } from '../../core/utils/ocr-image';
import { buildOcrDeps } from '../../core/utils/ocr-runner';
import { PdfContentViewerComponent } from '../../shared/pdf-viewer/pdf-content-viewer.component';
import { resumeSaveBlock } from './resume.helpers';
import {
  RESUME_DRAFT_KEY, RESUME_LEGACY_KEY, ResumeDraft, ServerResume, decideInitialState,
} from './resume-draft.helpers';

/**
 * 简历配置页(独立页面,不再放在 profile/account 里)。
 *
 * 简历正文的真源是 Jobs API(/api/jobs/resume-text);localStorage 仅作本机草稿缓存,
 * 备战材料生成、求职信生成时从真源读入自动带入。
 * 支持 txt/md 直接读取、PDF 自动提取文字(pdf.js)、Word 复制粘贴。
 *
 * 数据键与旧版 profile 页完全一致(yi-my-resume / yi-my-resume-meta),
 * 老用户已存的简历无缝沿用,不丢数据。
 */
@Component({
  selector: 'app-resume',
  standalone: true,
  imports: [
    CommonModule, FormsModule, MatCardModule, MatIconModule,
    MatButtonModule, MatFormFieldModule, MatInputModule, PdfContentViewerComponent
  ],
  templateUrl: './resume.component.html',
  styleUrl: './resume.component.scss'
})
export class ResumeComponent implements OnInit {
  private readonly i18n = inject(I18nService);
  private readonly snack = inject(MatSnackBar);
  private readonly jobsApi = inject(JobsApiService);
  private readonly ocrApi = inject(OcrApiService);
  private readonly practiceApi = inject(PracticeApiService);
  private readonly aiApi = inject(AiApiService);

  readonly t = (key: string): string => this.i18n.t(key);
  readonly tf = (key: string, params: Record<string, string | number>): string => this.i18n.tf(key, params);

  /** 简历草稿(文本域绑定)。 */
  resumeDraft = '';
  resumeFileName = signal('');
  /** 待上传的 PDF 文件(选完文件、点保存后才真正上传)。 */
  private pendingPdf: File | null = null;
  /** 票101:后端简历行读时 xmin(拉取时记下,保存回传钉版;本地优先流程未拉取时为 null = 不钉版)。 */
  private backendRowVersion: number | null = null;
  /** PDF 预览 URL(blob)。null = 后端没有存 PDF。 */
  readonly resumePdfUrl = signal<SafeResourceUrl | null>(null);
  readonly resumePdfRawUrl = signal<string | null>(null);
  /** S27:文字来自 OCR 时的来源标注(null = 无 OCR 文字;vision = 视觉兜底,单独标注)。 */
  readonly ocrNotice = signal<OcrEngine | null>(null);
  /** S27:OCR 识别进行中(上传区显示进度)。 */
  readonly ocrBusy = signal(false);
  /** 有已存简历时默认展示,点 Edit 才进入上传/替换;无简历时默认编辑。 */
  readonly editing = signal(true);

  /** 是否有已存简历(PDF 或文本)。 */
  private hasSavedResume(): boolean {
    return !!this.resumePdfRawUrl() || !!this.savedResumePreview().trim();
  }

  /** 用户是否主动进入过编辑态(点了"编辑")。为真时,异步加载不再覆盖编辑态。 */
  private editRequested = false;

  /** 用户点"编辑":进入编辑态并记下主动意图。 */
  startEdit(): void {
    this.editRequested = true;
    this.editing.set(true);
  }

  /** 用户点"取消"或保存成功:回到只读,清除主动意图。 */
  endEdit(): void {
    this.editRequested = false;
    this.editing.set(false);
  }

  /** 根据是否有已存简历同步编辑态。 */
  private syncEditing(): void {
    // 用户已主动点"编辑"后,异步到达的数据(如 PDF 预览)不得把编辑态重置回只读
    if (this.editRequested) return;
    this.editing.set(!this.hasSavedResume());
  }
  savedResumePreview = signal('');
  savedResumeDate = signal('');
  /** S17：有未保存草稿时展示的横幅数据（非 null 即显示）。 */
  restoreDraft = signal<ResumeDraft | null>(null);
  /** S17：服务端已保存的正文与更新时间（真源）。 */
  private serverText = '';
  private serverUpdatedAt: string | null = null;
  private readonly resumeMetaKey = 'yi-my-resume-meta';
  private readonly sanitizer = inject(DomSanitizer);

  ngOnInit(): void {
    this.loadServerState();
    this.loadPdfPreview();
  }

  /** S17：服务端优先 —— 总是先 GET，草稿只用于恢复。 */
  private loadServerState(): void {
    this.jobsApi.getResumeText().subscribe({
      next: (r) => {
        this.serverStateKnown = true;
        this.applyServerState(
          { text: r.resumeText ?? null, rowVersion: r.rowVersion ?? null },
          (r as { updatedAt?: string | null }).updatedAt ?? null);
      },
      // 读取失败：服务端状态未知。此时保存会因没有版本令牌而覆盖别处的简历，因此禁止保存直到重新加载成功。
      error: () => {
        this.serverStateKnown = false;
        this.applyServerState({ text: null, rowVersion: null }, null);
      },
    });
  }

  /** 服务端正文是否已成功读到（读取失败时为 false，保存被挡住）。 */
  private serverStateKnown = false;

  /** 旧版键只在仍作为"恢复草稿"候选时保留；其余情况（已恢复/丢弃/已保存）即删除。 */
  private dropLegacyKey(): void {
    try { localStorage.removeItem(RESUME_LEGACY_KEY); } catch { /* 忽略 */ }
  }

  private applyServerState(server: ServerResume, updatedAt: string | null): void {
    let draft: ResumeDraft | null = null;
    let legacy: string | null = null;
    try {
      const raw = localStorage.getItem(RESUME_DRAFT_KEY);
      draft = raw ? (JSON.parse(raw) as ResumeDraft) : null;
      legacy = localStorage.getItem(RESUME_LEGACY_KEY);
    } catch { draft = null; legacy = null; }

    const state = decideInitialState(server, draft, legacy);
    this.serverText = state.editorText;
    this.serverUpdatedAt = updatedAt;
    this.backendRowVersion = state.rowVersion;
    this.resumeDraft = state.editorText;
    this.restoreDraft.set(state.restoreDraft);
    // 迁移：旧版键仍是横幅候选时保留（用户忽略横幅、下次还能恢复）；否则删除。
    if (state.reason !== 'legacy-key') this.dropLegacyKey();
    this.refreshResumePreview();
    this.syncEditing();
  }

  /** 编辑框变化：只把未保存修改写进草稿（与服务端一致时清除草稿）。 */
  onDraftChange(text: string): void {
    this.resumeDraft = text;
    if (text === this.serverText) { this.clearDraft(); return; }
    try {
      const d: ResumeDraft = { text, basedOnVersion: this.backendRowVersion, savedAt: new Date().toISOString() };
      localStorage.setItem(RESUME_DRAFT_KEY, JSON.stringify(d));
    } catch { /* 忽略：草稿写不进去不阻断编辑 */ }
  }

  restoreLocalDraft(): void {
    const d = this.restoreDraft();
    if (!d) return;
    this.restoreDraft.set(null);
    this.dropLegacyKey();
    this.startEdit();
    this.onDraftChange(d.text);
  }

  discardDraft(): void {
    this.clearDraft();
    this.dropLegacyKey();
    this.restoreDraft.set(null);
    this.resumeDraft = this.serverText;
  }

  draftTime(d: ResumeDraft): string {
    return d.savedAt ? new Date(d.savedAt).toLocaleString() : '';
  }

  private clearDraft(): void {
    try { localStorage.removeItem(RESUME_DRAFT_KEY); } catch { /* 忽略 */ }
  }

  /** 从后端拉 PDF 预览(有才显示)。 */
  private loadPdfPreview(): void {
    // 元信息:后端是文件名真源(换浏览器/清缓存后 localStorage 没了,这里还能显示)
    this.jobsApi.getResumeFileMeta().subscribe({
      next: (m) => { if (m.fileName) this.resumeFileName.set(m.fileName); },
      error: () => { /* 没有 PDF 就不显示 */ }
    });
    this.jobsApi.getResumeFile().subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        this.resumePdfRawUrl.set(url);
        this.resumePdfUrl.set(this.sanitizer.bypassSecurityTrustResourceUrl(url));
        this.syncEditing();
      },
      error: () => { this.resumePdfRawUrl.set(null); this.resumePdfUrl.set(null); /* 没有 PDF 就不显示,不阻断 */ }
    });
  }

  saveResume(): void {
    // 空存前端拦截:后端对空文本必回 400(Resume.Empty),先用人话拦下,
    // 不发注定失败的请求;有待上传 PDF 时放行(文件路径不靠文本守卫)。
    if (resumeSaveBlock(this.resumeDraft, !!this.pendingPdf) === 'empty-text') {
      this.snack.open(this.t('profile.resumeEmptyHint'), this.t('common.close'), { duration: 4000 });
      return;
    }
    // 服务端状态未知（读取失败）：不带版本令牌保存会覆盖别处的简历，先重新加载。
    if (!this.serverStateKnown) {
      this.snack.open(this.t('resume.draft.notSaved'), this.t('resume.draft.reload'), { duration: 6000 })
        .onAction().subscribe(() => this.loadServerState());
      return;
    }
    const text = this.resumeDraft;
    // 只有 PDF、没有正文：跳过正文保存（后端对空文本必回 400），直接上传 PDF。
    if (!text.trim() && this.pendingPdf) {
      this.uploadPendingPdf(text);
      return;
    }
    this.jobsApi.saveResumeText({ resumeText: text, rowVersion: this.backendRowVersion }).subscribe({
      next: (res) => {
        const r = res as { rowVersion?: number | null; updatedAt?: string | null };
        this.serverText = text;
        this.backendRowVersion = r.rowVersion ?? this.backendRowVersion;
        this.serverUpdatedAt = r.updatedAt ?? new Date().toISOString();
        this.dropLegacyKey();
        this.restoreDraft.set(null);
        this.ocrNotice.set(null);
        this.refreshResumePreview();
        // 保存期间用户若又改了文字：只保留这份新草稿，不能把它当作已保存而丢掉。
        if (this.resumeDraft === text) {
          this.clearDraft();
          this.endEdit();
        } else {
          this.onDraftChange(this.resumeDraft);
        }
        this.snack.open(this.t('profile.resumeSaved'), this.t('common.close'), { duration: 2500 });
        // 有待上传的 PDF：必须在正文保存成功之后再传，两者共用同一版本令牌，并行会互相 409。
        if (this.pendingPdf) this.uploadPendingPdf(text);
      },
      error: (err: { status?: number } | null) => {
        if (err?.status === 409) {
          // 服务端已被别处修改：保留草稿，提供"重新加载"（会丢弃本地未保存修改，须用户主动点）
          this.snack.open(this.t('resume.draft.conflict'), this.t('resume.draft.reload'), { duration: 10000 })
            .onAction().subscribe(() => this.loadServerState());
        } else {
          // 网络或其他错误：草稿已在本地保留
          this.snack.open(this.t('resume.draft.notSaved'), this.t('common.close'), { duration: 4000 });
        }
      }
    });
  }

  /** 上传待传 PDF（用 text 作为正文副本）；成功后刷新版本令牌，避免下一次保存 409。 */
  private uploadPendingPdf(text: string): void {
    if (!this.pendingPdf) return;
    const fd = new FormData();
    fd.append('file', this.pendingPdf, this.pendingPdf.name);
    fd.append('textContent', text);
    this.jobsApi.uploadResumeFileForm(fd, this.backendRowVersion).subscribe({
      next: () => {
        this.pendingPdf = null;
        this.loadPdfPreview();
        // 上传会改写正文行的版本；只刷新版本令牌，不覆盖编辑框里的内容。
        this.jobsApi.getResumeText().subscribe({
          next: (r) => { if (r.rowVersion != null) this.backendRowVersion = r.rowVersion; },
        });
      },
      error: () => {
        this.snack.open(this.t('profile.resumePdfSaveFailed'), this.t('common.close'), { duration: 4000 });
      }
    });
  }

  clearResume(): void {
    try {
      localStorage.removeItem(RESUME_DRAFT_KEY);
      localStorage.removeItem(RESUME_LEGACY_KEY);
      localStorage.removeItem(this.resumeMetaKey);
    } catch { /* 忽略 */ }
    this.serverText = '';
    this.serverUpdatedAt = null;
    this.restoreDraft.set(null);
    this.resumeDraft = '';
    this.resumeFileName.set('');
    this.pendingPdf = null;
    this.ocrNotice.set(null);
    this.resumePdfRawUrl.set(null);
    this.resumePdfUrl.set(null);
    this.refreshResumePreview();
    // 同步清空后端（用专门的 DELETE；空文本 PUT 会被后端以 400 拒绝）。
    // 成功或失败都重新加载服务端状态：界面只反映服务器真实保存的内容。
    this.jobsApi.deleteResumeText().subscribe({
      next: () => {
        this.snack.open(this.t('profile.resumeCleared'), this.t('common.close'), { duration: 2000 });
        this.loadServerState();
      },
      error: () => {
        this.snack.open(this.t('profile.resumeClearFailed'), this.t('common.close'), { duration: 5000 });
        this.loadServerState();
      }
    });
    // 后端 PDF 一起删
    this.jobsApi.deleteResumeFile().subscribe({ error: () => { /* 忽略 */ } });
  }

  private refreshResumePreview(): void {
    // S17：预览来自服务端正文（真源），localStorage 不再参与展示。
    this.savedResumePreview.set(this.serverText);
    this.savedResumeDate.set(this.serverUpdatedAt ? new Date(this.serverUpdatedAt).toLocaleDateString() : '');
    try {
      const metaRaw = localStorage.getItem(this.resumeMetaKey);
      const meta = metaRaw ? JSON.parse(metaRaw) : {};
      if (meta.fileName) this.resumeFileName.set(meta.fileName);
    } catch { /* 忽略 */ }
  }

  /**
   * 上传简历文件:
   * - txt/md 直接读;
   * - PDF:逐页提取文字,若是扫描件(每页不足 50 字符)则逐页渲染成图片走 OCR;
   *   PDF 本身照常随保存上传存储(存储口径不变);
   * - PNG/JPG:只做 OCR,不存文件(pendingPdf 置空);
   * - docx 等:提示复制粘贴。
   * OCR 文字落在可编辑文本框里,并标注来源,需用户核对后再保存。
   */
  async onResumeFile(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file) return;
    this.resumeFileName.set(file.name);
    // PDF 留到点保存时一起上传(和文本保持一致)
    this.pendingPdf = file.name.toLowerCase().endsWith('.pdf') ? file : null;
    this.ocrNotice.set(null);

    try {
      const name = file.name.toLowerCase();
      if (name.endsWith('.txt') || name.endsWith('.md')) {
        this.resumeDraft = await file.text();
        this.snack.open(this.t('profile.resumeExtracted'), this.t('common.close'), { duration: 2500 });
      } else if (name.endsWith('.pdf')) {
        this.snack.open(this.t('profile.resumeExtracting'), this.t('common.close'), { duration: 2000 });
        const pages = await extractPdfPageTexts(file);
        if (pdfNeedsOcr(pages)) {
          // 扫描件:逐页渲染 → OCR(只把文字放进编辑框,PDF 仍按原口径存储)
          const pageImages = await renderPdfPagesToPng(file, OCR_PDF_RENDER_SCALE);
          await this.ocrResumeImages(pageImages);
        } else {
          const text = pages.join('\n');
          if (text.trim()) {
            this.resumeDraft = text;
            this.snack.open(this.t('profile.resumeExtracted'), this.t('common.close'), { duration: 2500 });
          } else {
            this.snack.open(this.t('profile.resumeExtractFailed'), this.t('common.close'), { duration: 4000 });
          }
        }
      } else if (/\.(png|jpe?g)$/.test(name)) {
        // 图片:只做 OCR,文件不存储
        this.pendingPdf = null;
        await this.ocrResumeImages([file]);
      } else {
        // docx 等:提示复制粘贴
        this.snack.open(this.t('profile.resumeDocxHint'), this.t('common.close'), { duration: 5000 });
      }
    } catch {
      this.snack.open(this.t('profile.resumeExtractFailed'), this.t('common.close'), { duration: 4000 });
    }
    input.value = '';
  }

  /** OCR 一组图片(PDF 页或单张图),结果写入编辑框并标注来源;全部失败则如实提示。 */
  private async ocrResumeImages(images: Blob[]): Promise<void> {
    this.ocrBusy.set(true);
    try {
      const r = await ocrImages(images, buildOcrDeps(this.ocrApi, this.practiceApi, this.aiApi));
      if (!r.text.trim()) {
        this.snack.open(this.t('ocr.failed'), this.t('common.close'), { duration: 5000 });
        return;
      }
      this.resumeDraft = r.text;
      this.ocrNotice.set(r.engine);
      if (r.failedPages > 0) {
        this.snack.open(this.tf('ocr.partial', { n: r.failedPages }), this.t('common.close'), { duration: 6000 });
      } else {
        this.snack.open(this.t('profile.resumeExtracted'), this.t('common.close'), { duration: 2500 });
      }
    } finally {
      this.ocrBusy.set(false);
    }
  }
}
