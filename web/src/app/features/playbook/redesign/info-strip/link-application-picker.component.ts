import { Component, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatSnackBar } from '@angular/material/snack-bar';
import { of, switchMap, map, firstValueFrom } from 'rxjs';
import { InterviewsApiService } from '../../../../core/api/interviews-api.service';
import { JobsApiService } from '../../../../core/api/jobs-api.service';
import { I18nService } from '../../../../core/i18n/i18n.service';
import { Application } from '../../../../core/models/api.models';
import { makeV2T } from '../v2.helpers';
import { isSameCompany, linkCandidates, normLinkName } from './link-picker.helpers';

export interface LinkPickerData {
  /** 待关联的 Playbook 条目 id。 */
  entryId: string;
  companyName: string;
  role: string;
}

export interface LinkPickerResult {
  applicationId: string;
}

/** 候选拉取上限(与 Playbook 自动匹配的 50 条口径相近,取 200 以覆盖搜索)。 */
const CANDIDATE_PAGE_SIZE = 200;

/**
 * S13:「关联投递」选择器。列出 Tracker 投递(与条目同公司排前、可搜索),
 * 点选即调用既有 link-application 关联;也可「从此条目新建投递」
 * (按公司名找/建公司 → 建投递 → 关联)。
 */
@Component({
  selector: 'app-link-application-picker',
  standalone: true,
  imports: [CommonModule, FormsModule, MatDialogModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>{{ t('pb.v2.strip.linkTitle') }}</h2>
    <mat-dialog-content class="lap-body">
      <input class="fld" data-testid="link-search" type="search"
             [placeholder]="t('pb.v2.strip.linkSearch')"
             [ngModel]="query()" (ngModelChange)="query.set($event)">
      @if (loading()) {
        <p class="lap-hint">{{ t('common.loading') }}</p>
      } @else if (candidates().length) {
        <ul class="lap-list" data-testid="link-candidates">
          @for (a of candidates(); track a.id) {
            <li>
              <button type="button" class="lap-row" data-testid="link-candidate" [disabled]="busy()" (click)="link(a)">
                <span class="lap-company">{{ a.companyName }}</span>
                <span class="lap-role">{{ a.role }}</span>
                @if (sameCompany(a)) { <span class="lap-tag">{{ t('pb.v2.strip.linkSameCompany') }}</span> }
              </button>
            </li>
          }
        </ul>
      } @else {
        <p class="lap-hint">{{ t('pb.v2.strip.linkEmpty') }}</p>
      }
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-button type="button" (click)="ref.close()">{{ t('common.cancel') }}</button>
      <button mat-stroked-button type="button" data-testid="link-create" [disabled]="busy()" (click)="createFromEntry()">
        {{ t('pb.v2.strip.linkCreate') }}
      </button>
    </mat-dialog-actions>
  `,
  styles: [`
    .lap-body { display: flex; flex-direction: column; gap: 10px; min-width: min(520px, 80vw); }
    .lap-list { list-style: none; margin: 0; padding: 0; max-height: 50vh; overflow-y: auto; display: flex; flex-direction: column; gap: 4px; }
    .lap-row { width: 100%; display: flex; gap: 8px; align-items: baseline; text-align: left; padding: 8px 10px; border: 1px solid rgba(127,127,127,.25); border-radius: 6px; background: transparent; cursor: pointer; font: inherit; }
    .lap-row:hover:not(:disabled) { background: rgba(127,127,127,.08); }
    .lap-company { font-weight: 600; }
    .lap-role { opacity: .8; flex: 1; }
    .lap-tag { font-size: 11px; opacity: .7; }
    .lap-hint { margin: 0; font-size: 13px; opacity: .7; }
  `],
})
export class LinkApplicationPickerComponent {
  readonly ref = inject(MatDialogRef<LinkApplicationPickerComponent, LinkPickerResult>);
  readonly data = inject<LinkPickerData>(MAT_DIALOG_DATA);
  private readonly interviewsApi = inject(InterviewsApiService);
  private readonly jobsApi = inject(JobsApiService);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(I18nService);
  readonly t = makeV2T(this.i18n);

  readonly query = signal('');
  readonly loading = signal(true);
  readonly busy = signal(false);
  private readonly all = signal<Application[]>([]);

  readonly candidates = computed(() =>
    linkCandidates(this.all(), this.data.companyName, this.query()));

  constructor() {
    this.jobsApi.getApplications<Application>({ page: 1, pageSize: CANDIDATE_PAGE_SIZE }).subscribe({
      next: (p) => { this.all.set(p?.items ?? []); this.loading.set(false); },
      error: () => { this.loading.set(false); }
    });
  }

  sameCompany(a: Application): boolean {
    return isSameCompany(a.companyName, this.data.companyName);
  }

  link(a: Application): void {
    this.busy.set(true);
    this.interviewsApi.linkApplication(this.data.entryId, a.id).subscribe({
      next: () => { this.busy.set(false); this.ref.close({ applicationId: a.id }); },
      error: () => {
        this.busy.set(false);
        this.snack.open(this.t('pb.v2.strip.linkFailed'), this.t('common.close'), { duration: 3500 });
      }
    });
  }

  /** 从条目新建投递:同名公司优先复用,否则新建;再建投递并关联回本条目。 */
  createFromEntry(): void {
    const company = (this.data.companyName ?? '').trim();
    const role = (this.data.role ?? '').trim();
    if (!company || !role) {
      this.snack.open(this.t('pb.v2.strip.linkNeedCompanyRole'), this.t('common.close'), { duration: 3500 });
      return;
    }
    this.busy.set(true);
    const flow$ = this.jobsApi.listCompanies(company).pipe(
      switchMap(list => {
        const hit = (list ?? []).find(c => normLinkName(c.name) === normLinkName(company));
        return hit ? of(hit.id) : this.jobsApi.createCompany({ name: company }).pipe(map(r => r.id));
      }),
      switchMap(companyId => this.jobsApi.createApplication<{ id: string }>({ companyId, role }).pipe(map(r => r.id))),
      switchMap(appId => this.interviewsApi.linkApplication(this.data.entryId, appId).pipe(map(() => appId)))
    );
    firstValueFrom(flow$).then(
      appId => { this.busy.set(false); this.ref.close({ applicationId: appId }); },
      () => {
        this.busy.set(false);
        this.snack.open(this.t('pb.v2.strip.linkCreateFailed'), this.t('common.close'), { duration: 3500 });
      }
    );
  }
}
