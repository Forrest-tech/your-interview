import { Component, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import {
  MatDialogModule, MatDialogRef, MAT_DIALOG_DATA
} from '@angular/material/dialog';
import { MatChipsModule } from '@angular/material/chips';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatExpansionModule } from '@angular/material/expansion';

import { ParsedJd, ParsedInvite, JobsApiService } from '../../core/api/jobs-api.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { parseMessageText } from '../../core/i18n/localized-messages.helpers';
import { Application } from '../../core/models/api.models';
import { normalizeSectionKey } from './jd-sections.helpers';
import { OcrApiService } from '../../core/api/ocr-api.service';
import { PracticeApiService } from '../../core/api/practice-api.service';
import { AiApiService } from '../../core/api/ai-api.service';
import { OcrEngine, ocrImages } from '../../core/utils/ocr-image';
import { buildOcrDeps } from '../../core/utils/ocr-runner';

/** 弹窗入参:邀请模式需要一份现有投递清单供选择归属。 */
export interface SmartAddDialogData {
  applications: Application[];
  /** 预选的投递(从某条卡片的详情里唤起时用)。 */
  applicationId?: string | null;
}

/** 弹窗回执:交给调用方决定提示语与是否刷新。 */
export interface SmartAddDialogResult {
  ok: boolean;
  message: string;
}

const WORK_MODES = ['Remote', 'Hybrid', 'Onsite'];
const JOB_TYPES = ['Full-time', 'Part-time', 'Permanent', 'Contract', 'Temporary', 'Freelance', 'Internship'];
const PRIORITIES = ['High', 'Medium', 'Low'];
const ROUND_STAGES = ['Screen', 'Technical', 'SystemDesign', 'Behavioral', 'Final'];

const INVITE_FORMATS = ['Phone', 'Video', 'Onsite'];


/**
 * 智能粘贴弹窗(需求 6.2.2 / 6.2.3)。
 *
 * 交互刻意做成"粘贴 → 看结果 → 改 → 存"四步,而不是"粘贴即入库":
 * 解析是概率行为,直接入库会让错字段以很低的成本污染看板,
 * 而让用户扫一眼再确认的成本几乎为零。解析失败时表单保持可手工填写 ——
 * 需求里的"解析失败可回退手动填"就是这个意思:入口可以失败,录入不能中断。
 */
@Component({
  selector: 'app-smart-add-dialog',
  standalone: true,
  imports: [
    CommonModule, FormsModule, MatDialogModule, MatButtonModule, MatIconModule,
    MatFormFieldModule, MatInputModule, MatSelectModule, MatProgressBarModule,
    MatChipsModule, MatTooltipModule, MatExpansionModule
  ],
  template: `
    <h2 mat-dialog-title>
      <mat-icon>auto_awesome</mat-icon>
      {{ t('tracker.smartAdd') }}
    </h2>

    <mat-dialog-content class="sad-body">
      <div class="mode-switch">
        <button type="button" class="mode-btn" [class.on]="mode() === 'jd'"
                (click)="mode.set('jd')">
          <mat-icon>work_outline</mat-icon>{{ t('tracker.saTabJd') }}
        </button>
        <button type="button" class="mode-btn" [class.on]="mode() === 'invite'"
                (click)="mode.set('invite')">
          <mat-icon>event_available</mat-icon>{{ t('tracker.saTabInvite') }}
        </button>
      </div>

      <!-- ============ 第一步:粘贴 ============ -->
      <mat-form-field appearance="outline" class="full">
        <mat-label>{{ mode() === 'jd' ? t('tracker.saPasteJd') : t('tracker.saPasteInvite') }}</mat-label>
        <textarea matInput rows="5" [(ngModel)]="raw" (paste)="onPaste($event)"
                  (dragover)="$event.preventDefault()" (drop)="onDrop($event)"
                  [placeholder]="t('tracker.saPastePh')"></textarea>
        <mat-icon matPrefix>content_paste</mat-icon>
      </mat-form-field>
      <p class="ocr-hint">{{ t('ocr.pasteHint') }}</p>

      <div class="paste-row">
        <label class="ai-toggle">
          <input type="checkbox" [(ngModel)]="useAi">
          {{ t('tracker.saAiFill') }}
        </label>
        <span class="spacer"></span>
        <!-- 2026-10-19:LinkedIn 链接自动抓取 -->
        @if (isLinkedInUrl()) {
          <button mat-stroked-button type="button" [disabled]="fetching()" (click)="fetchLinkedIn()">
            <mat-icon>{{ fetching() ? 'hourglass_empty' : 'cloud_download' }}</mat-icon>{{ t('tracker.saFetch') }}
          </button>
        }
        <button mat-stroked-button type="button" [disabled]="!canParse || busy() || fetching()" (click)="parse()">
          <mat-icon>auto_awesome</mat-icon>{{ parsed() ? t('tracker.saReparse') : t('tracker.saParse') }}
        </button>
      </div>

      @if (busy() || ocrBusy()) { <mat-progress-bar mode="indeterminate"></mat-progress-bar> }
      @if (ocrBusy()) { <p class="ocr-hint" role="status">{{ t('ocr.reading') }}</p> }
      @if (ocrNotice(); as engine) {
        <p class="ocr-notice" role="note" data-testid="smart-add-ocr-notice">
          <mat-icon>{{ engine === 'vision' ? 'auto_awesome' : 'document_scanner' }}</mat-icon>
          {{ t(engine === 'vision' ? 'ocr.labelledByVision' : 'ocr.reviewing') }}
        </p>
      }

      @if (msg()) {
        <div class="note" [class.warn]="status() !== 'Ok'">
          <mat-icon>{{ status() === 'Ok' ? 'check_circle' : 'info' }}</mat-icon>
          <span>{{ msg() }}</span>
        </div>
      }

      <!-- ============ 第二步:确认并修改结果 ============ -->
      @if (mode() === 'jd') {
        @if (parsed()) {
          <mat-accordion class="sad-sections" multi>
            <!-- 基本信息:常开展示 -->
            <mat-expansion-panel [expanded]="true">
              <mat-expansion-panel-header>
                <mat-panel-title>
                  <mat-icon>info_outline</mat-icon>{{ t('tracker.saSecBasic') }}
                </mat-panel-title>
              </mat-expansion-panel-header>
              <div class="grid">
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.saCompany') }}</mat-label>
                  <input matInput name="jdCompany" [(ngModel)]="jd.company"
                         [placeholder]="t('tracker.saRequired')">
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.saRole') }}</mat-label>
                  <input matInput name="jdRole" [(ngModel)]="jd.role"
                         [placeholder]="t('tracker.saRequired')">
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.saLocation') }}</mat-label>
                  <input matInput name="jdLocation" [(ngModel)]="jd.location"
                         [placeholder]="t('tracker.saNotFound')">
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.saSalary') }}</mat-label>
                  <input matInput name="jdSalary" [(ngModel)]="jd.salary"
                         [placeholder]="t('tracker.saNotFound')">
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.saWorkMode') }}</mat-label>
                  <mat-select name="jdWorkMode" [(ngModel)]="jd.workMode">
                    <mat-option [value]="null">{{ t('tracker.saUnrecognized') }}</mat-option>
                    @for (w of workModes; track w) { <mat-option [value]="w">{{ w }}</mat-option> }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.jobType') }}</mat-label>
                  <mat-select name="jdJobType" [(ngModel)]="jd.jobType">
                    <mat-option value="">{{ t('tracker.saUnrecognized') }}</mat-option>
                    @for (j of jobTypes; track j) { <mat-option [value]="j">{{ j }}</mat-option> }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.workAuthorization') }}</mat-label>
                  <input matInput name="jdWorkAuth" [(ngModel)]="jd.workAuthorization"
                         [placeholder]="t('tracker.saWorkAuthPh')">
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.saPriority') }}</mat-label>
                  <mat-select name="jdPriority" [(ngModel)]="jd.priority">
                    @for (p of priorities; track p) { <mat-option [value]="p">{{ p }}</mat-option> }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.saDeadline') }}</mat-label>
                  <input matInput type="date" name="jdDeadline" [(ngModel)]="jd.deadline">
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ t('tracker.saInitStatus') }}</mat-label>
                  <mat-select name="jdStatus" [(ngModel)]="jd.status">
                    @for (s of createStatuses; track s) {
                      <mat-option [value]="s">{{ s }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              </div>

              <mat-form-field appearance="outline" class="full">
                <mat-label>{{ t('tracker.saJobLink') }}</mat-label>
                <input matInput name="jdLink" [(ngModel)]="jd.link">
              </mat-form-field>
            </mat-expansion-panel>

            <!-- 职位详情:有内容时展开 -->
            <mat-expansion-panel [expanded]="hasJobDetails">
              <mat-expansion-panel-header>
                <mat-panel-title>
                  <mat-icon>description</mat-icon>{{ t('tracker.saSecDetails') }}
                </mat-panel-title>
                <mat-panel-description>{{ detailsSummary }}</mat-panel-description>
              </mat-expansion-panel-header>
              <mat-form-field appearance="outline" class="full">
                <mat-label>{{ t('tracker.saJdSummary') }}</mat-label>
                <textarea matInput rows="4" name="jdSummary" [(ngModel)]="jd.jdSummary"
                          [placeholder]="t('tracker.saNotFound')"></textarea>
              </mat-form-field>
              <!-- 票 154：解析出小节时渲染小节列表（原标题可改、正文可改、可删、可增）；
                   无小节时回退今日 requirements / benefits 两个文本框。 -->
              @if (sections.length > 0) {
                <div class="sa-sections-label">{{ t('tracker.saSections') }}</div>
                @for (s of sections; track s.id) {
                  <div class="sa-section">
                    <mat-form-field appearance="outline" class="full">
                      <mat-label>{{ t('tracker.saSectionTitle') }}</mat-label>
                      <input matInput [name]="'secTitle' + s.id" [(ngModel)]="s.title">
                    </mat-form-field>
                    <mat-form-field appearance="outline" class="full">
                      <mat-label>{{ t('tracker.saSectionBody') }}</mat-label>
                      <textarea matInput rows="4" [name]="'secBody' + s.id" [(ngModel)]="s.body"></textarea>
                    </mat-form-field>
                    <button mat-button type="button" (click)="removeSection(s.id)">{{ t('tracker.saSectionDelete') }}</button>
                  </div>
                }
                <button mat-stroked-button type="button" (click)="addSection()">{{ t('tracker.saSectionAdd') }}</button>
              } @else {
                <mat-form-field appearance="outline" class="full">
                  <mat-label>{{ t('tracker.saRequirements') }}</mat-label>
                  <textarea matInput rows="4" name="jdRequirements" [(ngModel)]="jd.requirements"
                            [placeholder]="t('tracker.saNotFound')"></textarea>
                </mat-form-field>
                <mat-form-field appearance="outline" class="full">
                  <mat-label>{{ t('tracker.saBenefits') }}</mat-label>
                  <textarea matInput rows="3" name="jdBenefits" [(ngModel)]="jd.benefits"
                            [placeholder]="t('tracker.saNotFound')"></textarea>
                </mat-form-field>
              }
            </mat-expansion-panel>

            <!-- 公司介绍:有内容时展开 -->
            <mat-expansion-panel [expanded]="hasCompanyDesc">
              <mat-expansion-panel-header>
                <mat-panel-title>
                  <mat-icon>business</mat-icon>{{ t('tracker.saSecCompany') }}
                </mat-panel-title>
                <mat-panel-description>
                  {{ jd.companyDescription ? t('tracker.saSecHasContent') : t('tracker.saSecEmpty') }}
                </mat-panel-description>
              </mat-expansion-panel-header>
              <mat-form-field appearance="outline" class="full">
                <mat-label>{{ t('tracker.saCompanyDesc') }}</mat-label>
                <textarea matInput rows="4" name="jdCompanyDesc" [(ngModel)]="jd.companyDescription"
                          [placeholder]="t('tracker.saNotFound')"></textarea>
              </mat-form-field>
            </mat-expansion-panel>
          </mat-accordion>

          <mat-form-field appearance="outline" class="full kw-field">
            <mat-label>{{ t('tracker.saKeywords') }}</mat-label>
            <input matInput name="jdKeywords" [(ngModel)]="jd.matchKeywords"
                   [placeholder]="t('tracker.saNotFound')">
          </mat-form-field>
        }
      } @else {
        @if (invite()) {
          <div class="grid">
            <mat-form-field appearance="outline" class="full">
              <mat-label>{{ t('tracker.saLinkApp') }}</mat-label>
              <mat-select name="invApp" [(ngModel)]="inviteApplicationId">
                <mat-option [value]="null">{{ t('tracker.saSelectApp') }}</mat-option>
                @for (a of applications; track a.id) {
                  <mat-option [value]="a.id">{{ a.companyName }} — {{ a.role }}</mat-option>
                }
              </mat-select>
            </mat-form-field>

            <mat-form-field appearance="outline">
              <mat-label>{{ t('tracker.saRound') }}</mat-label>
              <input matInput type="number" min="1" name="invRound" [(ngModel)]="inv.roundNo">
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ t('tracker.saRoundType') }}</mat-label>
              <mat-select name="invStage" [(ngModel)]="inv.stage">
                <mat-option [value]="null">{{ t('tracker.saUnrecognized') }}</mat-option>
                @for (s of stages; track s) {
                  <mat-option [value]="s">{{ stageLabel(s) }}</mat-option>
                }
              </mat-select>
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ t('tracker.saFormat') }}</mat-label>
              <mat-select name="invFormat" [(ngModel)]="inv.format">
                <mat-option [value]="null">{{ t('tracker.saUnrecognized') }}</mat-option>
                @for (f of formats; track f) {
                  <mat-option [value]="f">{{ formatLabel(f) }}</mat-option>
                }
              </mat-select>
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ t('tracker.saInterviewDate') }}</mat-label>
              <input matInput type="date" name="invDate" [(ngModel)]="inv.date">
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ t('tracker.saTime') }}</mat-label>
              <input matInput type="time" name="invTime" [(ngModel)]="inv.time">
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ t('tracker.saInterviewers') }}</mat-label>
              <input matInput name="invInterviewer" [(ngModel)]="inv.interviewer">
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ t('tracker.saMeetLink') }}</mat-label>
              <input matInput name="invLocation" [(ngModel)]="inv.location">
            </mat-form-field>
          </div>

          <p class="hint">
            {{ t('tracker.saLinkHint') }}
          </p>
        }
      }
    </mat-dialog-content>

    <mat-dialog-actions align="end">
      <button mat-button mat-dialog-close>{{ t('common.cancel') }}</button>
      @if (mode() === 'jd') {
        <button mat-raised-button color="primary" [disabled]="!canSaveJd || busy()" (click)="saveJd()">
          {{ t('tracker.saSaveApp') }}
        </button>
      } @else {
        <button mat-raised-button color="primary" [disabled]="!canLinkInvite() || busy()" (click)="linkInvite()">
          {{ t('tracker.saLinkOnce') }}
        </button>
      }
    </mat-dialog-actions>
  `,
  styles: [`
    .sad-body { width: min(760px, 90vw); }
    .mode-switch { display: flex; gap: 8px; margin-bottom: 12px; }
    .mode-btn {
      display: inline-flex; align-items: center; gap: 6px;
      padding: 6px 14px; border-radius: 999px; cursor: pointer;
      border: 1px solid rgba(15, 23, 42, 0.14); background: transparent; font-size: 13px;
    }
    .mode-btn mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .mode-btn.on { background: rgba(37, 99, 235,0.12); border-color: rgba(37, 99, 235,0.5); color: var(--brand); font-weight: 600; }
    .full { width: 100%; }
    mat-form-field { width: 100%; }
    .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
    @media (max-width: 640px) { .grid { grid-template-columns: 1fr; } }
    .paste-row { display: flex; align-items: center; gap: 10px; margin: 6px 0 10px; }
    .spacer { flex: 1; }
    .ai-toggle { display: inline-flex; align-items: center; gap: 6px; font-size: 12.5px; opacity: .85; }
    .note {
      display: flex; align-items: flex-start; gap: 6px; margin: 10px 0;
      padding: 8px 12px; border-radius: 6px; font-size: 13px;
      background: var(--go-tint); color: var(--go);
    }
    .note.warn { background: var(--attention-tint); color: var(--attention); }
    .note mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .hint { font-size: 12.5px; opacity: .7; margin: 8px 0 0; }
    /* S27:截图 OCR 提示与来源标注 */
    .ocr-hint { font-size: 12px; opacity: .65; margin: -6px 0 8px; }
    .ocr-notice {
      display: flex; align-items: flex-start; gap: 6px; margin: 4px 0 10px;
      padding: 8px 12px; border-radius: 6px; font-size: 13px;
      background: rgba(37, 99, 235, 0.06); border: 1px solid rgba(37, 99, 235, 0.16);
    }
    .ocr-notice mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .sad-sections { margin-top: 4px; }
    .sad-sections mat-expansion-panel { margin-bottom: 8px; }
    /* 票 154：小节列表 —— 标题与分隔，仅布局，不引入新色板。 */
    .sa-sections-label { font-size: 13px; font-weight: 600; margin: 4px 0 8px; }
    .sa-section { border-top: 1px solid rgba(15, 23, 42, 0.10); padding-top: 8px; margin-bottom: 4px; }
    .sa-section > button { margin: -4px 0 8px auto; display: block; }
    .sad-sections mat-panel-title { display: inline-flex; align-items: center; gap: 6px; font-weight: 600; font-size: 14px; }
    .sad-sections mat-panel-title mat-icon { font-size: 18px; width: 18px; height: 18px; opacity: .7; }
    .sad-sections mat-panel-description { font-size: 12.5px; }
    .kw-field { margin-top: 8px; }
  `]
})
export class SmartAddDialogComponent {
  readonly dialogRef =
    inject(MatDialogRef<SmartAddDialogComponent, SmartAddDialogResult | null>);
  readonly data = inject<SmartAddDialogData>(MAT_DIALOG_DATA);
  private readonly jobsApi = inject(JobsApiService);
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);
  tf = (key: string, params: Record<string, string | number | null | undefined>): string => this.i18n.tf(key, params);

  readonly applications = this.data?.applications ?? [];

  readonly mode = signal<'jd' | 'invite'>('jd');
  readonly busy = signal(false);
  readonly msg = signal<string | null>(null);
  readonly status = signal<string>('');
  readonly parsed = signal<ParsedJd | null>(null);
  readonly invite = signal<ParsedInvite | null>(null);
  /** 2026-10-19:LinkedIn 自动抓取中 */
  readonly fetching = signal(false);
  /** S27:截图 OCR 进行中 / 文字来源标注(null = 非 OCR 文字)。 */
  readonly ocrBusy = signal(false);
  readonly ocrNotice = signal<OcrEngine | null>(null);
  private readonly ocrApi = inject(OcrApiService);
  private readonly practiceApi = inject(PracticeApiService);
  private readonly aiApi = inject(AiApiService);

  raw = '';
  useAi = true;

  /** 2026-10-19:输入是否为 LinkedIn 职位链接 */
  /** 2026-10-19:记录上次抓取的 URL，即使 raw 被替换也能重新抓取 */
  private lastFetchedUrl: string | null = null;

  isLinkedInUrl(): boolean {
    const raw = this.raw.trim();
    return /linkedin\.com\/jobs\/view\//i.test(raw) || this.lastFetchedUrl !== null;
  }

  /** 2026-10-19:调用后端用登录态抓取 LinkedIn 职位页 */
  fetchLinkedIn(): void {
    const url = this.lastFetchedUrl
      ?? this.raw.trim().match(/https?:\/\/[^\s)】」"',。]+/)?.[0]
      ?? this.raw.trim();
    if (!url) return;
    this.lastFetchedUrl = url;
    this.fetching.set(true);
    this.msg.set(null);
    this.jobsApi.fetchLinkedIn(url).subscribe({
      next: (r: any) => {
        this.fetching.set(false);
        // 票47(COD-20):失败已改为非 200 ProblemDetails,不再走 next 的 ok:false 分支;
        // 失败分流见下方 error 回调(按 ProblemDetails 的 code 扩展)。
        // 用抓取结果填充表单（复用 parsed 结构）
        // 2026-10-19:保留原 URL 在 link 字段，raw 保留 JD 文本用于保存
        const fetchedUrl = url;
        const parsedData = {
          company: r.company ?? '', role: r.role ?? '', location: r.location ?? '',
          salary: r.salary ?? '', workMode: r.workMode ?? '', jobType: r.jobType ?? '',
          jdSummary: r.jdSummary ?? '', requirements: r.requirements ?? '',
          benefits: r.benefits ?? '', companyDescription: r.companyDescription ?? '',
          link: fetchedUrl, jdText: r.jdText ?? '', sourceKind: 'LinkedIn', status: r.status ?? '',
          logoUrl: r.logoUrl ?? '',
          message: '', confidence: {}
        } as any;
        this.parsed.set(parsedData);
        // 票 154：LinkedIn 抓取路径不返回小节 → 空列表，走 legacy 文本框。
        this.initSections(parsedData);
        // 2026-10-19:同步 jd 表单（模板绑的是 jd，不是 parsed），实现自动填充
        this.jd = {
          company: parsedData.company, role: parsedData.role, location: parsedData.location,
          salary: parsedData.salary, workMode: parsedData.workMode, priority: 'Medium',
          link: parsedData.link, jdSummary: parsedData.jdSummary, matchKeywords: '',
          logoUrl: parsedData.logoUrl ?? '',
          deadline: null, status: 'Applied', jdText: parsedData.jdText,
          companyDescription: parsedData.companyDescription,
          requirements: parsedData.requirements,
          benefits: parsedData.benefits,
          workAuthorization: '', jobType: parsedData.jobType ?? ''
        };
        this.status.set(parsedData.status || 'OK');
        // 同步 raw 为 jdText，保存时落库；保留 URL 供 Re-parse 用
        if (r.jdText) {
          this.raw = r.jdText;
        }
        // 2026-10-19:即使 jdText 为空也保留 URL，避免按钮消失
        if (!r.jdText && fetchedUrl) {
          this.raw = fetchedUrl;
        }
      },
      error: (e: unknown) => {
        this.fetching.set(false);
        // 票47(COD-20):ApiClient.rethrow 把 ProblemDetails 的 code 扩展透传到 error.code
        // (COD-05 同型读法)—— linkedin_needs_login 显示登录提示,其余一律抓取失败。
        const code = (e as { code?: string } | null)?.code;
        this.msg.set(this.t(code === 'linkedin_needs_login'
          ? 'tracker.saNeedLogin' : 'tracker.saFetchFail'));
      }
    });
  }

  get canParse(): boolean {
    return this.raw.trim().length > 0 && !this.busy();
  }

  readonly workModes = WORK_MODES;
  readonly jobTypes = JOB_TYPES;
  readonly priorities = PRIORITIES;
  readonly stages = ROUND_STAGES;
  readonly formats = INVITE_FORMATS;
  readonly createStatuses = ['Saved', 'Applied'];

  /** JD 解析结果的可编辑副本 —— 解析只填初始值,用户改什么算什么。 */
  jd: {
    company: string; role: string; location: string; salary: string;
    workMode: string | null; jobType: string; priority: string; link: string; jdSummary: string;
    matchKeywords: string; deadline: string | null; status: string; jdText: string | null;
    companyDescription: string; requirements: string; benefits: string;
    workAuthorization: string; logoUrl: string;
  } = {
    company: '', role: '', location: '', salary: '', workMode: null, jobType: '',
    priority: 'Medium', link: '', jdSummary: '', matchKeywords: '',
    deadline: null, status: 'Applied', jdText: null,
    companyDescription: '', requirements: '', benefits: '', workAuthorization: '',
    logoUrl: ''
  };

  /**
   * 票 154：对话框小节编辑态（解析快照 + 编辑副本）。
   * parsedTitle/parsedBody 是解析时的快照（手动新增节为空），保存时据此判定 edited；
   * id 与快照字段只活在对话框内，保存时剥离 —— 后端按标题重算 key。
   */
  sections: {
    id: number; title: string; body: string; origin: 'auto' | 'manual';
    parsedTitle: string; parsedBody: string;
  }[] = [];
  private nextSectionId = 1;

  /** 从解析结果初始化小节编辑态（LinkedIn 抓取路径无小节 → 空列表，走 legacy 文本框）。 */
  private initSections(parsed: { sections?: { title: string; body: string; origin: string }[] | null }): void {
    this.nextSectionId = 1;
    this.sections = (parsed.sections ?? []).map((s) => ({
      id: this.nextSectionId++,
      title: s.title, body: s.body,
      origin: s.origin === 'manual' ? 'manual' as const : 'auto' as const,
      parsedTitle: s.title, parsedBody: s.body,
    }));
  }

  addSection(): void {
    this.sections.push({
      id: this.nextSectionId++, title: '', body: '',
      origin: 'manual', parsedTitle: '', parsedBody: '',
    });
  }

  removeSection(id: number): void {
    this.sections = this.sections.filter((s) => s.id !== id);
  }

  /** 邀请解析结果的可编辑副本。日期与时间拆开存 —— 表单控件就是两个。 */
  inv: {
    roundNo: number | null; stage: string | null; format: string | null;
    date: string | null; time: string | null; interviewer: string; location: string;
  } = { roundNo: null, stage: null, format: null, date: null, time: null, interviewer: '', location: '' };

  inviteApplicationId: string | null = this.data?.applicationId ?? null;
  get canSaveJd(): boolean { return this.jd.company.trim().length > 0 && this.jd.role.trim().length > 0; }
  canLinkInvite = computed(() => !!this.inviteApplicationId);

  /** 职位详情区是否有解析出的内容 —— 有则默认展开,无则收起。 */
  get hasJobDetails(): boolean {
    return !!(this.jd.jdSummary?.trim()
      || this.sections.some((s) => s.title.trim() || s.body.trim())
      || this.jd.requirements?.trim() || this.jd.benefits?.trim());
  }
  /** 公司介绍区是否有解析出的内容 —— 有则默认展开,无则收起。 */
  get hasCompanyDesc(): boolean { return !!this.jd.companyDescription?.trim(); }
  /** 职位详情区的摘要提示:已填几项 / 空（有小节时计摘要 + 非空小节数）。 */
  get detailsSummary(): string {
    const n = this.sections.length > 0
      ? (this.jd.jdSummary?.trim() ? 1 : 0)
        + this.sections.filter((s) => s.title.trim() || s.body.trim()).length
      : [this.jd.jdSummary, this.jd.requirements, this.jd.benefits]
        .filter(v => v?.trim()).length;
    return n > 0 ? this.tf('tracker.saSecFilled', { n }) : this.t('tracker.saSecEmpty');
  }

  stageLabel(s: string): string { return this.i18n.t('tracker.rt' + s); }
  formatLabel(f: string): string { return this.i18n.t('tracker.fm' + f); }

  /**
   * S27:截图粘贴/拖入 → 共享 OCR(视觉兜底仅在有 key 时)→ 文字填入文本框 → 解析。
   * 没有图片时走原有粘贴逻辑。
   */
  onPaste(e: ClipboardEvent): void {
    const images = this.imageFiles(e.clipboardData?.files);
    if (images.length) {
      e.preventDefault();
      void this.ocrScreenshots(images);
      return;
    }
    const html = e.clipboardData?.getData('text/html');
    if (html && /<(li|ul|ol|p|div)[\s>]/i.test(html)) {
      e.preventDefault();
      // 存 HTML，后端 HtmlToText 会保留 bullet
      this.raw = html;
    }
    // 无 HTML 时走默认粘贴(纯文本)
  }

  onDrop(e: DragEvent): void {
    const images = this.imageFiles(e.dataTransfer?.files);
    if (!images.length) return;
    e.preventDefault();
    void this.ocrScreenshots(images);
  }

  private imageFiles(list: FileList | null | undefined): File[] {
    return Array.from(list ?? []).filter((f) => f.type.startsWith('image/'));
  }

  /** 截图 → OCR 文字 → 原文本框 → 原 parse 管线。失败如实提示,文本框保持可手填。 */
  private async ocrScreenshots(files: File[]): Promise<void> {
    this.ocrBusy.set(true);
    this.ocrNotice.set(null);
    this.msg.set(null);
    let text = '';
    try {
      const r = await ocrImages(files, buildOcrDeps(this.ocrApi, this.practiceApi, this.aiApi));
      text = r.text;
      if (text.trim()) {
        this.ocrNotice.set(r.engine);
        this.raw = text;
      } else {
        this.status.set('Failed');
        this.msg.set(this.t('ocr.failed'));
      }
    } catch {
      this.status.set('Failed');
      this.msg.set(this.t('ocr.failed'));
    } finally {
      this.ocrBusy.set(false);
    }
    if (text.trim()) this.parse();
  }

  parse(): void {
    this.busy.set(true);
    this.msg.set(null);

    const done = <T>(apply: (v: T) => void) => ({
      next: (v: T) => { this.busy.set(false); apply(v); },
      error: (e: Error) => { this.busy.set(false); this.status.set('Failed'); this.msg.set(e.message); }
    });

    if (this.mode() === 'jd') {
      this.jobsApi.parseJd(this.raw, this.useAi).subscribe(done<ParsedJd>((r) => {
        this.parsed.set(r);
        this.status.set(r.status);
        this.msg.set(parseMessageText(r.messageCodes, (k) => this.i18n.t(k), this.mode() === 'jd' ? ' ' : ''));
        // 图片/完全解析不出时保留空白表单 —— 用户可以直接手工填,入口不中断
        this.jd = {
          company: r.company ?? '', role: r.role ?? '', location: r.location ?? '',
          salary: r.salary ?? '', workMode: r.workMode, priority: r.priority ?? 'Medium',
          link: r.link ?? '', jdSummary: r.jdSummary ?? '', matchKeywords: r.matchKeywords ?? '',
          deadline: r.deadline ? r.deadline.slice(0, 10) : null,
          status: 'Applied', jdText: r.jdText,
          companyDescription: r.companyDescription ?? '',
          requirements: r.requirements ?? '',
          benefits: r.benefits ?? '',
          workAuthorization: r.workAuthorization ?? '',
          jobType: r.jobType ?? '',
          logoUrl: (r as any).logoUrl ?? ''
        };
        this.initSections(r);
      }));
    } else {
      this.jobsApi.parseInvite(this.raw, this.useAi).subscribe(done<ParsedInvite>((r) => {
        this.invite.set(r);
        this.status.set(r.status);
        this.msg.set(parseMessageText(r.messageCodes, (k) => this.i18n.t(k), this.mode() === 'jd' ? ' ' : ''));
        const at = r.scheduledAt ? new Date(r.scheduledAt) : null;
        this.inv = {
          roundNo: r.roundNo,
          stage: r.stage,
          format: r.format,
          date: at ? this.isoDate(at) : null,
          time: at ? `${`${at.getHours()}`.padStart(2, '0')}:${`${at.getMinutes()}`.padStart(2, '0')}` : null,
          interviewer: r.interviewer ?? '',
          location: r.location ?? r.rawLink ?? ''
        };
        this.inviteApplicationId ??= this.guessApplication(r.company);
      }));
    }
  }

  saveJd(): void {
    if (!this.canSaveJd) return;
    // 票 154：小节保存校验（首步定法 ③：存储闸门为整 JSON ≤ JdText 上限，后端校验；
    // 对话框层另做两项阻断提示；全空节静默丢弃，不阻断）。
    const keptSections = this.sections.filter((s) => s.title.trim() || s.body.trim());
    for (const s of keptSections) {
      if (s.title.trim().length > 60) {
        this.msg.set(this.t('tracker.saSectionTitleTooLong'));
        return;
      }
      if (!s.title.trim() && s.body.trim()) {
        this.msg.set(this.t('tracker.saSectionTitleRequired'));
        return;
      }
    }
    // 小节 JSON：剥离对话框本地 id 与解析快照；edited = 自动节标题/正文改过快照；
    // 手动节 edited=false（origin 已区分）。无小节时传 null，走 legacy 三字段。
    const sectionsJson = keptSections.length > 0 ? JSON.stringify(keptSections.map((s) => ({
      title: s.title.trim(),
      key: normalizeSectionKey(s.title.trim()),
      body: s.body.trim(),
      origin: s.origin,
      edited: s.origin === 'auto'
        && (s.title.trim() !== s.parsedTitle || s.body.trim() !== s.parsedBody),
    }))) : null;
    this.busy.set(true);
    this.jobsApi.smartAdd({
      company: this.jd.company.trim(),
      role: this.jd.role.trim(),
      location: this.jd.location || null,
      salary: this.jd.salary || null,
      workMode: this.jd.workMode,
      jobType: this.jd.jobType || null,
      jdSummary: this.jd.jdSummary || null,
      matchKeywords: this.jd.matchKeywords || null,
      priority: this.jd.priority || null,
      link: this.jd.link || null,
      jdText: this.jd.jdText,
      source: this.parsed()?.detectedSource ?? null,
      status: this.jd.status,
      deadline: this.jd.deadline,
      companyDescription: this.jd.companyDescription || null,
      workAuthorization: this.jd.workAuthorization || null,
      requirements: this.jd.requirements || null,
      benefits: this.jd.benefits || null,
      // 票 150:解析到的真实 logo(li-logo)随 Smart-add 落库;此前草稿带 logoUrl
      // 但提交体没传,后端 Body/Command 无此字段,真实 logo 在边界静默丢失。
      logoUrl: this.jd.logoUrl || null,
      // 票 154：有小节时以后端重算为准（requirements/benefits 仍随体发送作兼容，
      // 后端 SectionsJson 非空时忽略二者、改从小节列表投影）。
      sectionsJson
    }).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.dialogRef.close({ ok: true, message: this.tf('tracker.saCreated', { a: `${r.companyName} — ${this.jd.role}` }) });
      },
      error: (e: Error) => { this.busy.set(false); this.status.set('Failed'); this.msg.set(e.message); }
    });
  }

  linkInvite(): void {
    if (!this.inviteApplicationId) return;
    this.busy.set(true);
    this.jobsApi.linkInvite(this.inviteApplicationId, {
      stage: this.inv.stage,
      scheduledDate: this.inv.date,
      interviewer: this.inv.interviewer || null,
      format: this.inv.format,
      notes: this.inv.location ? `${this.t('tracker.saLocNote')}${this.inv.location}` : null
    }).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.dialogRef.close({ ok: true, message: this.i18n.tn('tracker.saRoundLogged', r.roundNo) });
      },
      error: (e: Error) => { this.busy.set(false); this.status.set('Failed'); this.msg.set(e.message); }
    });
  }

  private isoDate(d: Date): string {
    const m = `${d.getMonth() + 1}`.padStart(2, '0');
    const day = `${d.getDate()}`.padStart(2, '0');
    return `${d.getFullYear()}-${m}-${day}`;
  }

  /** 按解析出的公司名猜一条最可能的投递 —— 只是省一次选择,猜错用户仍可改。 */
  private guessApplication(company: string | null): string | null {
    if (!company) return null;
    const hit = this.applications.find(
      (a) => (a.companyName ?? '').toLowerCase() === company.toLowerCase());
    return hit?.id ?? null;
  }
}
