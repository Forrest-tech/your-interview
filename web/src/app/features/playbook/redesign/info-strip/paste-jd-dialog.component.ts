import { Component, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatSnackBar } from '@angular/material/snack-bar';
import { JobsApiService } from '../../../../core/api/jobs-api.service';
import { TrackerApi } from '../../../../core/api/tracker-api.service';
import { I18nService } from '../../../../core/i18n/i18n.service';
import { makeV2T } from '../v2.helpers';
import { catchError, of, switchMap } from 'rxjs';

export interface PasteJdDialogData {
  /** 写入目标:Tracker 投递 id(Playbook 与 Tracker 同源,写一处两边都见)。 */
  applicationId: string;
}

export interface PasteJdDialogResult {
  saved: true;
}

/** JD 全文上限,与后端 JdTextLimits.MaxLength(200_000) 对齐。 */
export const PASTE_JD_MAX_LENGTH = 200_000;

/**
 * S13:Playbook 信息条「粘贴 JD」弹窗。
 * 保存走既有 PUT applications/{id}/jd(写 Tracker 投递);可选 URL 字段复用
 * Tracker 智能解析 parse-jd(只取 jdText,不落库),用户确认后再保存。
 */
@Component({
  selector: 'app-paste-jd-dialog',
  standalone: true,
  imports: [CommonModule, MatDialogModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>{{ t('pb.v2.strip.jdTitle') }}</h2>
    <mat-dialog-content class="pjd-body">
      <label class="pjd-label">
        {{ t('pb.v2.strip.jdUrl') }}
        <span class="pjd-row">
          <input class="fld" data-testid="paste-jd-url" type="url"
                 [placeholder]="t('pb.v2.strip.jdUrlPh')"
                 [value]="url()" (input)="url.set($any($event.target).value)">
          <button mat-stroked-button type="button" data-testid="paste-jd-fetch"
                  [disabled]="!url().trim() || fetching()" (click)="fetchFromUrl()">
            {{ t('pb.v2.strip.jdFetch') }}
          </button>
        </span>
      </label>
      <label class="pjd-label">
        {{ t('pb.v2.strip.jdText') }}
        <textarea class="fld pjd-area" data-testid="paste-jd-text" rows="12"
                  [placeholder]="t('pb.v2.strip.jdTextPh')"
                  [value]="text()" (input)="text.set($any($event.target).value)"></textarea>
      </label>
      <p class="pjd-hint">{{ t('pb.v2.strip.jdHint') }}</p>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-button type="button" (click)="ref.close()">{{ t('common.cancel') }}</button>
      <button mat-raised-button color="primary" type="button" data-testid="paste-jd-save"
              [disabled]="!text().trim() || saving()" (click)="save()">
        {{ t('pb.v2.strip.jdSave') }}
      </button>
    </mat-dialog-actions>
  `,
  styles: [`
    .pjd-body { display: flex; flex-direction: column; gap: 12px; min-width: min(560px, 80vw); }
    .pjd-label { display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
    .pjd-row { display: flex; gap: 8px; align-items: center; }
    .pjd-row .fld { flex: 1; }
    .pjd-area { width: 100%; resize: vertical; font: inherit; }
    .pjd-hint { margin: 0; font-size: 12px; opacity: 0.7; }
  `],
})
export class PasteJdDialogComponent {
  readonly ref = inject(MatDialogRef<PasteJdDialogComponent, PasteJdDialogResult>);
  readonly data = inject<PasteJdDialogData>(MAT_DIALOG_DATA);
  private readonly jobsApi = inject(JobsApiService);
  private readonly trackerApi = inject(TrackerApi);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(I18nService);
  readonly t = makeV2T(this.i18n);

  readonly url = signal('');
  readonly text = signal('');
  readonly fetching = signal(false);
  readonly saving = signal(false);

  /** 可选:用 URL 走 Tracker 智能解析抓取 JD 文本,结果回填到文本框供用户确认。 */
  fetchFromUrl(): void {
    const url = this.url().trim();
    if (!url) return;
    this.fetching.set(true);
    this.trackerApi.parseJd(url, false).subscribe({
      next: (p) => {
        this.fetching.set(false);
        const jd = (p?.jdText ?? '').trim();
        if (jd) {
          this.text.set(jd);
          this.snack.open(this.t('pb.v2.strip.jdFetched'), this.t('common.close'), { duration: 2500 });
        } else {
          this.snack.open(this.t('pb.v2.strip.jdFetchEmpty'), this.t('common.close'), { duration: 3500 });
        }
      },
      error: () => {
        this.fetching.set(false);
        this.snack.open(this.t('pb.v2.strip.jdFetchEmpty'), this.t('common.close'), { duration: 3500 });
      }
    });
  }

  save(): void {
    const jd = this.text().trim();
    if (!jd) return;
    if (jd.length > PASTE_JD_MAX_LENGTH) {
      this.snack.open(this.t('pb.v2.strip.jdTooLong'), this.t('common.close'), { duration: 4000 });
      return;
    }
    this.saving.set(true);
    const src = this.url().trim();
    const appId = this.data.applicationId;
    // 1) 写全文(jdText,Playbook 与 Tracker 同一字段);2) 同 Tracker 重解析只回写 jdSummary,
    //    使 Tracker 抽屉的「Job Description」卡片显示粘贴的 JD。第 2 步失败不影响第 1 步的保存。
    this.jobsApi.saveApplicationJd(appId, { jdText: jd, jdSourceUrl: src || null }).pipe(
      switchMap(() => this.trackerApi.parseJd(jd, false).pipe(
        switchMap(p => p?.jdSummary
          // 后端 UpdateApplicationBody 的 Role 为必填,故带上现有岗位名;其余未给出的字段保持原值。
          ? this.jobsApi.getApplication(appId).pipe(
              switchMap(app => this.jobsApi.updateApplication(appId, {
                role: app.role, version: null, jdSummary: p.jdSummary
              })))
          : of(null)),
        catchError(() => of(null))
      ))
    ).subscribe({
      next: () => {
        this.saving.set(false);
        this.snack.open(this.t('pb.v2.strip.jdSaved'), this.t('common.close'), { duration: 2500 });
        this.ref.close({ saved: true });
      },
      error: () => {
        this.saving.set(false);
        this.snack.open(this.t('pb.v2.d.saveFailed'), this.t('common.close'), { duration: 3500 });
      }
    });
  }
}
