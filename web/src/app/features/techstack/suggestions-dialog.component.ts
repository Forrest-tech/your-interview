import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { catchError, of } from 'rxjs';

import { KnowledgeApiService } from '../../core/api/knowledge-api.service';
import { AiApiService } from '../../core/api/ai-api.service';
import { I18nService } from '../../core/i18n/i18n.service';
import type { KnowledgeCategoryOption, KnowledgeSuggestion } from '../../core/models/api.models';
import { defaultCategoryIdFor, isWeakScore, withoutSuggestion } from './suggestions.helpers';

/**
 * Tech Stack「建议」抽屉(S20):逐题复盘判为弱的技术题,用户逐条确认。
 *
 * 为什么是确认而不是自动入库:建议来自 AI 判分,「这题要不要进我的知识库、放哪个分类」只有用户能定。
 * 接受 = 建卡(或并入已有同题卡片的来源);忽略 = 不再提示。错误统一经 ApiClient.rethrow 转可读文案。
 * 关闭时若有变更,返回 true,由 Tech Stack 刷新列表与角标。
 */
@Component({
  selector: 'app-suggestions-dialog',
  standalone: true,
  imports: [
    CommonModule, FormsModule, MatButtonModule, MatIconModule, MatDialogModule,
    MatFormFieldModule, MatSelectModule, MatTooltipModule, MatSnackBarModule,
  ],
  template: `
    <header class="sg-head">
      <div>
        <h2>{{ t('ts.suggestions.title') }} ({{ items().length }})</h2>
        <p class="sg-sub">{{ t('ts.suggestions.sub') }}</p>
      </div>
      <button mat-icon-button (click)="close()" [attr.aria-label]="t('common.close')">
        <mat-icon>close</mat-icon>
      </button>
    </header>

    @if (!hasAiKey()) {
      <p class="sg-nokey" data-testid="suggestions-nokey">
        <mat-icon>key</mat-icon> {{ t('ts.suggestions.noKeyHint') }}
      </p>
    }

    @if (loading()) {
      <p class="sg-empty">{{ t('common.loading') }}</p>
    } @else if (items().length === 0) {
      <p class="sg-empty" data-testid="suggestions-empty">{{ t('ts.suggestions.empty') }}</p>
    } @else {
      <ul class="sg-list">
        @for (s of items(); track s.id) {
          <li class="sg-item" data-testid="suggestion-item">
            <p class="sg-q">{{ s.questionText }}</p>
            @if (s.sourceTag) {
              <p class="sg-src">{{ s.sourceTag }}</p>
            }
            <div class="sg-scores">
              <span class="sg-chip" [class.weak]="isWeak(s.scores.relevance) || isWeak(s.scores.depth) || isWeak(s.scores.expression)">
                {{ scoresText(s) }}
              </span>
            </div>
            @if (s.suggestedAnswer) {
              <details class="sg-answer">
                <summary>{{ t('ts.suggestions.showAnswer') }}</summary>
                <p>{{ s.suggestedAnswer }}</p>
              </details>
            }
            <div class="sg-controls">
              <mat-form-field appearance="outline" class="sg-cat">
                <mat-label>{{ t('ts.suggestions.category') }}</mat-label>
                <mat-select [ngModel]="choice(s)" (ngModelChange)="setChoice(s.id, $event)"
                            [attr.aria-label]="t('ts.suggestions.category')">
                  <mat-option [value]="null">{{ t('ts.suggestions.defaultCategory') }} ({{ s.categoryName }})</mat-option>
                  @for (c of categories(); track c.id) {
                    <mat-option [value]="c.id">{{ c.name }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              <div class="sg-actions">
                <button mat-stroked-button (click)="dismiss(s)" [disabled]="busy()"
                        data-testid="suggestion-dismiss">{{ t('ts.suggestions.dismiss') }}</button>
                <button mat-flat-button color="primary" (click)="accept(s)" [disabled]="busy()"
                        data-testid="suggestion-accept">{{ t('ts.suggestions.accept') }}</button>
              </div>
            </div>
          </li>
        }
      </ul>
    }

    <footer class="sg-foot">
      @if (items().length > 1) {
        <button mat-stroked-button (click)="acceptAll()" [disabled]="busy()" data-testid="suggestions-accept-all">
          {{ t('ts.suggestions.acceptAll') }}
        </button>
      }
      <button mat-button (click)="close()">{{ t('common.close') }}</button>
    </footer>
  `,
  styles: [`
    :host { display: flex; flex-direction: column; height: 100%; padding: 16px; box-sizing: border-box; }
    .sg-head { display: flex; justify-content: space-between; align-items: flex-start; gap: 8px; }
    .sg-head h2 { margin: 0; font-size: 18px; }
    .sg-sub { margin: 4px 0 0; color: var(--text-muted, #666); font-size: 13px; }
    .sg-nokey { display: flex; gap: 8px; align-items: center; background: var(--surface-alt, #f5f5f5);
      padding: 10px; border-radius: 8px; font-size: 13px; }
    .sg-empty { color: var(--text-muted, #666); padding: 24px 0; text-align: center; }
    .sg-list { list-style: none; margin: 12px 0; padding: 0; overflow: auto; flex: 1; }
    .sg-item { border-bottom: 1px solid var(--border, #e5e5e5); padding: 12px 0; }
    .sg-q { margin: 0; font-weight: 600; }
    .sg-src { margin: 2px 0 6px; font-size: 12px; color: var(--text-muted, #666); }
    .sg-scores { display: flex; gap: 6px; flex-wrap: wrap; }
    .sg-chip { font-size: 12px; padding: 2px 8px; border-radius: 12px; background: var(--surface-alt, #f0f0f0); }
    .sg-chip.weak { background: #fde8e8; color: #9b1c1c; }
    .sg-answer { margin-top: 6px; font-size: 13px; }
    .sg-answer p { white-space: pre-wrap; margin: 6px 0 0; }
    .sg-controls { display: flex; flex-direction: column; gap: 4px; margin-top: 8px; }
    .sg-cat { width: 100%; }
    .sg-actions { display: flex; gap: 8px; justify-content: flex-end; }
    .sg-foot { display: flex; gap: 8px; justify-content: flex-end; padding-top: 8px; }
  `],
})
export class SuggestionsDialogComponent implements OnInit {
  private readonly ref = inject<MatDialogRef<SuggestionsDialogComponent, boolean>>(MatDialogRef);
  private readonly knowledgeApi = inject(KnowledgeApiService);
  private readonly aiApi = inject(AiApiService);
  private readonly i18n = inject(I18nService);
  private readonly snack = inject(MatSnackBar);

  t = (key: string): string => this.i18n.t(key);

  readonly items = signal<KnowledgeSuggestion[]>([]);
  readonly categories = signal<KnowledgeCategoryOption[]>([]);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly hasAiKey = signal(true);
  /** 用户为某条建议选的分类;未选 = 沿用默认(匹配分类或后端默认)。 */
  private readonly picks = new Map<string, string | null>();
  private changed = false;

  ngOnInit(): void {
    this.knowledgeApi.getCategories()
      .pipe(catchError(() => of([] as KnowledgeCategoryOption[])))
      .subscribe((cats) => this.categories.set(cats));

    this.aiApi.getAiSettings()
      .pipe(catchError(() => of(null)))
      .subscribe((st) => this.hasAiKey.set(st ? st.configured : true));

    this.load();
  }

  isWeak(score: number): boolean {
    return isWeakScore(score);
  }

  scoresText(s: KnowledgeSuggestion): string {
    return this.t('ts.suggestions.scores')
      .replace('{r}', String(s.scores.relevance))
      .replace('{d}', String(s.scores.depth))
      .replace('{x}', String(s.scores.expression));
  }

  /** 当前分类选择:用户选过则用用户的;否则按名匹配默认分类;都没有 null。 */
  choice(s: KnowledgeSuggestion): string | null {
    if (this.picks.has(s.id)) return this.picks.get(s.id) ?? null;
    return defaultCategoryIdFor(s, this.categories());
  }

  setChoice(id: string, value: string | null): void {
    this.picks.set(id, value ?? null);
  }

  close(): void {
    this.ref.close(this.changed);
  }

  accept(s: KnowledgeSuggestion): void {
    this.busy.set(true);
    this.knowledgeApi.acceptSuggestion(s.id, { categoryId: this.choice(s), answer: null }).subscribe({
      next: (r) => {
        this.changed = true;
        this.items.set(withoutSuggestion(this.items(), s.id));
        this.busy.set(false);
        this.notify(r.merged ? this.t('ts.suggestions.merged') : this.t('ts.suggestions.accepted'));
      },
      error: (e: Error) => this.fail(e),
    });
  }

  dismiss(s: KnowledgeSuggestion): void {
    this.busy.set(true);
    this.knowledgeApi.dismissSuggestion(s.id).subscribe({
      next: () => {
        this.changed = true;
        this.items.set(withoutSuggestion(this.items(), s.id));
        this.busy.set(false);
        this.notify(this.t('ts.suggestions.dismissed'));
      },
      error: (e: Error) => this.fail(e),
    });
  }

  acceptAll(): void {
    this.busy.set(true);
    this.knowledgeApi.acceptAllSuggestions().subscribe({
      next: (r) => {
        this.changed = true;
        this.busy.set(false);
        this.notify(this.t('ts.suggestions.acceptedAll').replace('{n}', String(r.accepted)));
        this.load();
      },
      error: (e: Error) => this.fail(e),
    });
  }

  private load(): void {
    this.loading.set(true);
    this.knowledgeApi.getSuggestions('pending').subscribe({
      next: (res) => {
        this.items.set(res.items);
        this.loading.set(false);
      },
      error: (e: Error) => {
        this.loading.set(false);
        this.notify(e?.message || this.t('ts.suggestions.loadFailed'), true);
      },
    });
  }

  private fail(e: Error): void {
    this.busy.set(false);
    this.notify(e?.message || this.t('ts.suggestions.actionFailed'), true);
  }

  private notify(msg: string, isError = false): void {
    this.snack.open(msg, this.t('common.close'), {
      duration: isError ? 5000 : 2500,
      horizontalPosition: 'center',
      verticalPosition: 'bottom',
    });
  }
}
