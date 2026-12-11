import { Component, ElementRef, inject, input, output, viewChild } from '@angular/core';
import { CommonModule } from '@angular/common';
import { MatButtonModule } from '@angular/material/button';
import { MatMenuModule } from '@angular/material/menu';
import { MatSnackBar } from '@angular/material/snack-bar';
import { MatDialog } from '@angular/material/dialog';
import { PasteResumeTextDialogComponent, PasteResumeTextDialogData, PasteResumeTextDialogResult } from './paste-resume-text-dialog.component';
import { JobsApiService } from '../../../../core/api/jobs-api.service';
import { I18nService } from '../../../../core/i18n/i18n.service';
import { extractPdfText } from '../../../../core/utils/pdf-text';
import { makeV2T } from '../v2.helpers';

/**
 * S13:Playbook 简历格「添加简历」菜单(仅在条目已关联投递时出现)。
 * - 上传定制 PDF:与 Tracker 同法(pdf.js 抽文本 + 既有 POST applications/{id}/resume),
 *   写的是 Tracker 投递,两边同源。
 * - 使用主简历:不写任何数据,只做确认提示(有效简历本就回落到主简历)。
 */
@Component({
  selector: 'app-attach-resume-menu',
  standalone: true,
  imports: [CommonModule, MatButtonModule, MatMenuModule],
  template: `
    <button mat-stroked-button type="button" data-testid="attach-resume" [matMenuTriggerFor]="menu">
      {{ t('pb.v2.strip.attachResume') }}
    </button>
    <mat-menu #menu="matMenu">
      <button mat-menu-item type="button" data-testid="attach-upload" (click)="pick()">
        {{ t('pb.v2.strip.uploadTailored') }}
      </button>
      <button mat-menu-item type="button" data-testid="attach-paste-text" (click)="pasteText()">
        {{ t('pb.v2.strip.pasteResumeText') }}
      </button>
      <button mat-menu-item type="button" data-testid="attach-master" [disabled]="!hasMaster()" (click)="useMaster()">
        {{ t('pb.v2.strip.useMaster') }}
      </button>
    </mat-menu>
    <input #fileInput type="file" accept="application/pdf,.pdf" hidden (change)="onFile($event)">
  `,
})
export class AttachResumeMenuComponent {
  /** 目标 Tracker 投递 id。 */
  readonly applicationId = input.required<string>();
  /** 是否存在主简历(无则禁用「使用主简历」)。 */
  readonly hasMaster = input(false);
  /** 上传成功后通知宿主刷新简历格。 */
  readonly changed = output<void>();

  private readonly jobsApi = inject(JobsApiService);
  private readonly snack = inject(MatSnackBar);
  private readonly dialog = inject(MatDialog);
  private readonly i18n = inject(I18nService);
  readonly t = makeV2T(this.i18n);
  private readonly fileInput = viewChild.required<ElementRef<HTMLInputElement>>('fileInput');

  pick(): void {
    this.fileInput().nativeElement.click();
  }

  async onFile(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;
    if (!file.name.toLowerCase().endsWith('.pdf')) {
      this.snack.open(this.t('tracker.dResumeUploadFail'), this.t('common.close'), { duration: 3000 });
      return;
    }
    try {
      const text = await extractPdfText(file);
      const fd = new FormData();
      fd.append('file', file, file.name);
      fd.append('textContent', text);
      this.jobsApi.uploadApplicationResume(this.applicationId(), fd, null).subscribe({
        next: () => {
          this.snack.open(this.t('tracker.dResumeUploadOk'), this.t('common.close'), { duration: 2500 });
          this.changed.emit();
        },
        error: () => this.snack.open(this.t('tracker.dResumeUploadFail'), this.t('common.close'), { duration: 3500 })
      });
    } catch {
      this.snack.open(this.t('tracker.dResumeUploadFail'), this.t('common.close'), { duration: 3500 });
    }
  }

  /** S13:粘贴定制简历文本(无 PDF)→ 弹窗保存后通知宿主刷新简历格。 */
  pasteText(): void {
    const data: PasteResumeTextDialogData = { applicationId: this.applicationId() };
    this.dialog.open(PasteResumeTextDialogComponent, {
      data,
      width: 'min(640px, calc(100vw - 16px))',
      maxWidth: 'calc(100vw - 16px)',
      maxHeight: '92vh',
    }).afterClosed().subscribe((res?: PasteResumeTextDialogResult) => {
      if (res?.saved) this.changed.emit();
    });
  }

  useMaster(): void {
    this.snack.open(this.t('pb.v2.strip.masterConfirm'), this.t('common.close'), { duration: 3000 });
  }
}
