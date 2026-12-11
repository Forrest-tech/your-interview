import { Component, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatDialogModule, MatDialogRef, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { I18nService } from '../../core/i18n/i18n.service';

export interface AdminContentReasonDialogData {
  /** 目标用户的展示名(标题里用)。 */
  targetLabel: string;
}

/** 与后端 AdminContentGrant.MinReasonLength / MaxReasonLength 保持一致。 */
export const CONTENT_REASON_MIN = 10;
export const CONTENT_REASON_MAX = 500;

/**
 * 管理员查看用户内容前的理由弹窗(S09)。理由必填 10–500 字,会写入审计。
 * 关闭时返回去首尾空白后的理由;取消返回 null。
 */
@Component({
  selector: 'app-admin-content-reason-dialog',
  standalone: true,
  imports: [CommonModule, FormsModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatButtonModule, MatIconModule],
  template: `
    <h2 mat-dialog-title>{{ t('admin.content.reasonTitle') }}: {{ data.targetLabel }}</h2>

    <mat-dialog-content class="crd-body">
      <p class="hint"><mat-icon>visibility</mat-icon> {{ t('admin.content.reasonHint') }}</p>

      <mat-form-field appearance="outline" class="full">
        <mat-label>{{ t('admin.content.reasonLabel') }}</mat-label>
        <textarea matInput name="contentReason" rows="4" data-testid="content-reason"
                  [maxlength]="max" [(ngModel)]="reason" (ngModelChange)="onChange()"></textarea>
        <mat-hint align="end">{{ length() }} / {{ max }}</mat-hint>
      </mat-form-field>
    </mat-dialog-content>

    <mat-dialog-actions align="end">
      <button mat-button type="button" mat-dialog-close>{{ t('common.cancel') }}</button>
      <button mat-raised-button color="primary" type="button" data-testid="content-reason-submit"
              [disabled]="!valid()" (click)="submit()">{{ t('admin.content.start') }}</button>
    </mat-dialog-actions>
  `,
  styles: [`
    .crd-body { display: flex; flex-direction: column; min-width: 420px; max-width: 560px; }
    .full { width: 100%; }
    .hint { display: flex; align-items: flex-start; gap: 6px; font-size: 12.5px; opacity: 0.7; margin: 0 0 8px; }
    .hint mat-icon { font-size: 16px; width: 16px; height: 16px; }
  `]
})
export class AdminContentReasonDialogComponent {
  private readonly ref = inject(MatDialogRef<AdminContentReasonDialogComponent, string | null>);
  readonly data = inject<AdminContentReasonDialogData>(MAT_DIALOG_DATA);
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);

  readonly min = CONTENT_REASON_MIN;
  readonly max = CONTENT_REASON_MAX;
  reason = '';
  private readonly typed = signal('');
  readonly length = computed(() => this.typed().trim().length);
  readonly valid = computed(() => this.length() >= CONTENT_REASON_MIN && this.length() <= CONTENT_REASON_MAX);

  onChange(): void {
    this.typed.set(this.reason);
  }

  submit(): void {
    if (!this.valid()) return;
    this.ref.close(this.reason.trim());
  }
}
