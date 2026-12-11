import {
  Component, EventEmitter, Output, computed, inject, input, signal
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatSnackBar } from '@angular/material/snack-bar';
import {
  InterviewDetail, InterviewQuestion, InterviewRound, KnowledgeItem
} from '../../../../core/models/api.models';
import { InterviewsApiService } from '../../../../core/api/interviews-api.service';
import { KnowledgeApiService } from '../../../../core/api/knowledge-api.service';
import { serverFieldErrorSummary } from '../../../../core/api/validation-errors.helpers';
import { parseQuestionReview } from '../v2.models';
import { I18nService } from '../../../../core/i18n/i18n.service';
import { makeV2Fmt, makeV2T } from '../v2.helpers';

interface Candidate {
  question: InterviewQuestion;
  checked: boolean;
  category: string;
  alreadyIn: boolean;
}

const BEHAVIORAL_HINTS = [
  'tell me about', 'describe a time', 'conflict', 'challenge you faced',
  'why do you', 'why should we', 'strength', 'weakness', 'yourself',
  '介绍一下你自己', '为什么', '冲突', '困难', '优点', '缺点', '团队合作'
];

/**
 * 问答入库(2026-10-20 定稿):本轮抽取出的问答对 → 勾选入 Tech Stack。
 * 技术题默认勾选、行为题默认不勾(可改);逐条可选分类;已入库的按
 * 来源+题面判重标记,不重复导入。导入自动带来源标签(公司 · Round · 日期)。
 */
@Component({
  selector: 'app-qa-import',
  standalone: true,
  imports: [CommonModule, FormsModule, MatButtonModule, MatIconModule, MatCheckboxModule],
  template: `
    <div class="qa-import">
      <div class="qi-head">
        <div>
          <div class="qi-title">{{ t('pb.v2.q.title') }}</div>
        </div>
        <span class="spacer"></span>
        <!-- 票191：Extract Q&A 直接去掉（先隐藏不删除：开关 + @if，extract() 与 i18n 键保留；解析完成自动进候选，不再需要手动按钮）。 -->
        @if (!hideExtractQa) {
          <button mat-stroked-button (click)="extract()" [disabled]="busy()">{{ t('pb.v2.rec.extractQa') }}</button>
        }
        <!-- 票212：Import selected 改 36×36 图标方框（196/205 基准），不再是蓝色文字按钮；计数以角标 + tooltip（含计数文案）保留，禁用态不变。 -->
        <span class="qi-import-wrap">
          <button type="button" class="qi-icon-btn" (click)="importSelected()"
                  [disabled]="busy() || !selectedCount()"
                  [title]="fmt('pb.v2.q.importSelected', { n: selectedCount() })"
                  [attr.aria-label]="fmt('pb.v2.q.importSelected', { n: selectedCount() })"><mat-icon>library_add</mat-icon></button>
          <span class="qi-count">{{ selectedCount() }}</span>
        </span>
      </div>
      @if (notice()) { <p class="notice">{{ notice() }}</p> }

      @if (!candidates().length) {
        <p class="empty">{{ t('pb.v2.q.empty') }}</p>
      }
      @for (c of candidates(); track c.question.id) {
        <div class="cand" data-testid="qa-candidate">
          <mat-checkbox [checked]="c.checked" [disabled]="c.alreadyIn"
                        (change)="toggle(c, $event.checked)"></mat-checkbox>
          <div class="cand-main">
            <div class="cand-q">{{ c.question.questionText }}
              @if (scoreOf(c.question) != null) { <span class="cand-score">{{ fmt('pb.v2.rec.qScore', { n: scoreOf(c.question)! }) }}</span> }
              @if (c.alreadyIn) { <span class="in-tag">{{ t('pb.v2.p.inStack') }}</span> }
            </div>
            @if (c.question.askedBy) { <div class="cand-by">{{ fmt('pb.v2.rec.askedBy', { name: c.question.askedBy }) }}</div> }
            @if (c.question.myAnswerText) {
              <div class="cand-a">{{ c.question.myAnswerText }}</div>
            }
            <label class="cand-cat">{{ t('pb.v2.p.category') }}
              <input class="fld sm" list="qa-topics" [ngModel]="c.category"
                     (ngModelChange)="c.category = $event" [disabled]="c.alreadyIn">
            </label>
          </div>
        </div>
      }
      <datalist id="qa-topics">
        @for (tp of topics(); track tp) { <option [value]="tp"></option> }
      </datalist>
    </div>
  `,
  styles: [`
    .qa-import { padding: 4px 2px; }
    .qi-head { display: flex; align-items: flex-start; gap: 10px; flex-wrap: wrap; }
    .qi-title { font-size: 16px; font-weight: 600; }
    .spacer { flex: 1; }
    /* 票212：Import selected 图标方框，照 .rc-icon-btn（196 基准）/ .ph-actions（205 基准）同款：36×36、1px 边框、圆角 10px、白底、19px 图标、悬停同款加深；角标只承载计数，不改按钮尺寸。 */
    .qi-import-wrap { position: relative; display: inline-flex; flex: 0 0 auto; }
    .qi-icon-btn { flex: 0 0 auto; display: inline-flex; align-items: center; justify-content: center;
                   width: 36px; height: 36px; padding: 0; border: 1px solid var(--yi-border, #e2e8f0); border-radius: 10px;
                   background: #ffffff; color: var(--yi-text-muted, #475569); cursor: pointer;
                   transition: background .15s ease, border-color .15s ease, color .15s ease; }
    .qi-icon-btn:hover { background: #f6f8fb; border-color: var(--yi-border, #e2e8f0); color: var(--yi-text, #0f172a); }
    .qi-icon-btn:disabled { opacity: .45; cursor: default; }
    .qi-icon-btn mat-icon { font-size: 19px; width: 19px; height: 19px; }
    .qi-count { position: absolute; top: -7px; right: -7px; min-width: 17px; height: 17px; padding: 0 4px;
                display: inline-flex; align-items: center; justify-content: center;
                font-size: 11px; font-weight: 700; line-height: 1; color: #ffffff;
                background: var(--yi-accent, #2563eb); border-radius: 999px; pointer-events: none; }
    .notice { font-size: 13px; color: var(--yi-text-muted, #475569); }
    .empty { font-size: 14px; color: var(--yi-text-muted, #475569); padding: 12px 0; }
    .cand { display: flex; gap: 6px; border: 1px solid var(--yi-border, #e2e8f0);
            border-radius: 10px; padding: 10px 12px; margin: 9px 0; }
    .cand-main { flex: 1; }
    .cand-q { font-size: 14px; font-weight: 600; }
    .cand-score { font-size: 12px; font-weight: 700; color: var(--yi-accent, #2563eb); margin-left: 8px; }
    .in-tag { font-size: 12px; font-weight: 700; color: #16a34a; border: 1px solid #f0fdf4;
              border-radius: 999px; padding: 1px 7px; margin-left: 8px; }
    .cand-by { font-size: 13px; color: var(--yi-text-muted, #475569); margin-top: 2px; }
    .cand-a { font-size: 14px; line-height: 1.55; color: var(--yi-text-muted, #475569); margin-top: 4px;
              display: -webkit-box; -webkit-line-clamp: 3; -webkit-box-orient: vertical; overflow: hidden; }
    .cand-cat { display: inline-flex; align-items: center; gap: 6px; font-size: 13px;
                color: var(--yi-text-muted, #475569); margin-top: 7px; }
    .fld.sm { border: 1px solid var(--yi-border, #e2e8f0); border-radius: 6px; padding: 4px 8px;
              font-size: 14px; background: transparent; color: inherit; }
  `]
})
export class QaImportComponent {
  readonly entry = input.required<InterviewDetail>();
  readonly round = input.required<InterviewRound>();
  /** S12:展示编号(日期序位置),由轮次卡透传;缺省回落存储 order。 */
  readonly displayNo = input<number | null>(null);
  readonly shownNo = computed(() => this.displayNo() ?? this.round().order);
  @Output() readonly changed = new EventEmitter<void>();

  private readonly interviewsApi = inject(InterviewsApiService);
  private readonly knowledgeApi = inject(KnowledgeApiService);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(I18nService);
  readonly t = makeV2T(this.i18n);
  readonly fmt = makeV2Fmt(this.i18n);

  readonly busy = signal(false);
  /** 票191：Extract Q&A 按钮先隐藏不删除（恢复时改回 false 即一处恢复）。 */
  readonly hideExtractQa = true;
  readonly notice = signal<string | null>(null);
  readonly knowledgeItems = signal<KnowledgeItem[]>([]);

  readonly questions = computed(() =>
    (this.entry().questions ?? [])
      .filter(q => q.roundId === this.round().id)
      .sort((a, b) => a.sequence - b.sequence));

  readonly topics = computed(() =>
    [...new Set(this.knowledgeItems().map(k => k.topic).filter(Boolean))].sort());

  readonly candidates = computed<Candidate[]>(() => {
    const items = this.knowledgeItems();
    return this.questions().map(q => {
      const already = items.some(k =>
        (k.sourceInterviewEntryId === this.entry().id || !k.sourceInterviewEntryId) &&
        k.question?.trim().toLowerCase() === q.questionText.trim().toLowerCase() &&
        (k.sourceRoundNo == null || k.sourceRoundNo === this.shownNo()));
      return {
        question: q,
        checked: !already && !isBehavioral(q),
        category: q.category || guessCategory(q),
        alreadyIn: already
      };
    });
  });

  constructor() {
    this.knowledgeApi.listForEntry().subscribe({
      next: items => this.knowledgeItems.set(items),
      error: () => undefined
    });
  }

  scoreOf(q: InterviewQuestion): number | null {
    return parseQuestionReview(q.reviewJson)?.overall ?? null;
  }

  selectedCount(): number {
    return this.candidates().filter(c => c.checked && !c.alreadyIn).length;
  }

  toggle(c: Candidate, on: boolean): void { c.checked = on; }

  async extract(): Promise<void> {
    this.busy.set(true);
    try {
      const r = await this.interviewsApi.extractQuestions(this.entry().id, this.round().id).toPromise();
      this.notice.set(r && r.created > 0
        ? this.fmt('pb.v2.q.extracted', { n: r.created }) : this.t('pb.v2.q.extractNone'));
      this.changed.emit();
    } catch (e) {
      this.notice.set(this.fmt('pb.v2.rec.extractFailed', { msg: e instanceof Error ? e.message : this.t('pb.v2.rec.unknownError') }));
    } finally {
      this.busy.set(false);
    }
  }

  async importSelected(): Promise<void> {
    const sel = this.candidates().filter(c => c.checked && !c.alreadyIn);
    if (!sel.length) return;
    this.busy.set(true);
    try {
      const res = await this.knowledgeApi.importCandidates({
        entryId: this.entry().id,
        company: this.entry().companyName,
        date: this.round().scheduledDate ?? undefined,
        roundNo: this.shownNo(),
        roundStage: this.round().stage,
        applicationId: this.entry().jobApplicationId ?? undefined,
        items: sel.map(c => ({
          question: c.question.questionText,
          answer: bestAnswerOf(c.question),
          category: c.category || 'General',
          difficulty: c.question.difficulty ?? 3,
          clientKey: c.question.id
        }))
      }).toPromise();
      this.snack.open(
        this.fmt('pb.v2.q.imported', { n: res?.created ?? 0 })
          + (res?.skipped ? this.fmt('pb.v2.q.importedSkipped', { n: res.skipped }) : ''),
        this.t('common.close'), { duration: 3000 });
      const items = await this.knowledgeApi.listForEntry().toPromise();
      if (items) this.knowledgeItems.set(items);
      this.changed.emit();
    } catch (e) {
      // 票109:字段级校验错误(如分类超 100)透出后端具体文案,其余失败回落原通用提示。
      this.snack.open(serverFieldErrorSummary(e) ?? this.t('pb.v2.q.importFailed'),
        this.t('common.close'), { duration: 3000 });
    } finally {
      this.busy.set(false);
    }
  }
}

function isBehavioral(q: InterviewQuestion): boolean {
  if (q.category && /behavior|hr|行为/i.test(q.category)) return true;
  const t = q.questionText.toLowerCase();
  return BEHAVIORAL_HINTS.some(h => t.includes(h));
}

function guessCategory(q: InterviewQuestion): string {
  return q.category || 'General';
}

function bestAnswerOf(q: InterviewQuestion): string | undefined {
  const rv = parseQuestionReview(q.reviewJson);
  return rv?.stdTechnical?.user || rv?.stdTechnical?.ai
    || rv?.stdSpoken?.user || rv?.stdSpoken?.ai
    || q.recommendedAnswer || q.myAnswerText || undefined;
}
