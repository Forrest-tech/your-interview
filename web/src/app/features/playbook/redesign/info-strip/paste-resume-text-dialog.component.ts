import { Component, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatSnackBar } from '@angular/material/snack-bar';
import { JobsApiService } from '../../../../core/api/jobs-api.service';
import { I18nService } from '../../../../core/i18n/i18n.service';
import { makeV2T } from '../v2.helpers';

export interface PasteResumeTextDialogData {
  /** 目标 Tracker 投递 id(tailored 简历挂在它上面)。 */
  applicationId: string;
}

export interface PasteResumeTextDialogResult {
  saved: true;
}

/** 与后端 JdTextLimits.MaxLength(200_000) 对齐。 */
export const PASTE_RESUME_TEXT_MAX_LENGTH = 200_000;

/**
 * S13:「粘贴定制文本」弹窗。文本存为该投递的 tailored 简历(无 PDF),
 * 评分与「有效简历」回落规则不变;PDF 上传路径不受影响。
 */
@Component({
  selector: 'app-paste-resume-text-dialog',
  standalone: true,
  imports: [CommonModule, MatDialogModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>{{ t('pb.v2.strip.resumeTextTitle') }}</h2>
    <mat-dialog-content class="prt-body">
      <label class="prt-label">
        {{ t('pb.v2.strip.resumeTextLabel') }}
        <textarea class="fld prt-area" data-testid="paste-resume-text" rows="14"
                  [placeholder]="t('pb.v2.strip.resumeTextPh')"
                  [value]="text()" (input)="text.set($any($event.target).value)"></textarea>
      </label>
      <p class="prt-hint">{{ t('pb.v2.strip.resumeTextHint') }}</p>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-button type="button" (click)="ref.close()">{{ t('common.cancel') }}</button>
      <button mat-raised-button color="primary" type="button" data-testid="paste-resume-save"
              [disabled]="!text().trim() || saving()" (click)="save()">
        {{ t('pb.v2.strip.resumeTextSave') }}
      </button>
    </mat-dialog-actions>
  `,
  styles: [`
    .prt-body { display: flex; flex-direction: column; gap: 12px; min-width: min(560px, 80vw); }
    .prt-label { display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
    .prt-area { width: 100%; resize: vertical; font: inherit; }
    .prt-hint { margin: 0; font-size: 12px; opacity: 0.7; }
  `],
})
export class PasteResumeTextDialogComponent {
  readonly ref = inject(MatDialogRef<PasteResumeTextDialogComponent, PasteResumeTextDialogResult>);
  readonly data = inject<PasteResumeTextDialogData>(MAT_DIALOG_DATA);
  private readonly jobsApi = inject(JobsApiService);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(I18nService);
  readonly t = makeV2T(this.i18n);

  readonly text = signal('');
  readonly saving = signal(false);

  save(): void {
    const body = this.text().trim();
    if (!body) return;
    if (body.length > PASTE_RESUME_TEXT_MAX_LENGTH) {
      this.snack.open(this.t('pb.v2.strip.resumeTextTooLong'), this.t('common.close'), { duration: 4000 });
      return;
    }
    this.saving.set(true);
    this.jobsApi.saveApplicationResumeText(this.data.applicationId, body).subscribe({
      next: () => {
        this.saving.set(false);
        this.snack.open(this.t('pb.v2.strip.resumeTextSaved'), this.t('common.close'), { duration: 2500 });
        this.ref.close({ saved: true });
      },
      error: () => {
        this.saving.set(false);
        this.snack.open(this.t('tracker.dResumeUploadFail'), this.t('common.close'), { duration: 3500 });
      }
    });
  }
}
