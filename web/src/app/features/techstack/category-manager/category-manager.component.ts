import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { MatTooltipModule } from '@angular/material/tooltip';
import { KnowledgeApiService } from '../../../core/api/knowledge-api.service';
import { TechStackLocalService } from '../../../core/api/techstack-local.service';
import {
  MAX_CATEGORY_NAME_LENGTH, shouldStartCategorySubmit,
} from '../../../core/api/techstack-local.helpers';
import { I18nService } from '../../../core/i18n/i18n.service';
import { ConfirmDialogComponent, ConfirmDialogData } from '../../../shared/confirm-dialog/confirm-dialog.component';
import {
  CategoryDraftProblem, CategoryRow, classifyCategoryWriteError, isDeletableCategory,
  mergeTargetsFor, validateCategoryDraft,
} from './category-manager.helpers';

/**
 * 分类管理弹窗(S19:直接读写分类实体,按 id 操作)。
 *
 * - 列表:分类名(点击改名,允许仅改大小写) + 卡片数 + 合并 + 删除
 * - 新增:顶部输入框,同名(忽略大小写)在前端即拦下
 * - 改名撞名:不做隐式合并,提示用「合并」(后端 409 category.exists 同口径)
 * - 合并:选目标分类 → 确认 → 源分类卡片迁入目标、源分类软删
 * - 删除:有卡片的二次确认,卡片回落「未分类」;未分类本身不可删
 *
 * 关闭弹窗时 dialogRef.close(changed);页面侧的本地呈现(Topic 筛选、卡片 topic)
 * 通过 TechStackLocalService 的 notify* 同步,不靠关弹窗重拉。
 */
@Component({
  selector: 'app-category-manager',
  standalone: true,
  imports: [CommonModule, FormsModule, MatButtonModule, MatDialogModule,
    MatIconModule, MatInputModule, MatFormFieldModule, MatSelectModule, MatTooltipModule],
  templateUrl: './category-manager.component.html',
  styleUrl: './category-manager.component.scss'
})
export class CategoryManagerComponent implements OnInit {
  private readonly knowledgeApi = inject(KnowledgeApiService);
  private readonly tsLocal = inject(TechStackLocalService);
  private readonly dialog = inject(MatDialog);
  private readonly dialogRef = inject(MatDialogRef<CategoryManagerComponent>);
  private readonly i18n = inject(I18nService);

  t = (k: string) => this.i18n.t(k);

  readonly categories = signal<CategoryRow[]>([]);
  readonly loading = signal(true);

  readonly newName = signal('');
  readonly editingId = signal<string | null>(null);
  readonly editDraft = signal('');
  readonly mergeSourceId = signal<string | null>(null);
  readonly mergeTargetId = signal<string | null>(null);
  readonly busy = signal(false);
  readonly error = signal('');

  /** 是否有改动(关闭后页面据此刷新)。 */
  changed = false;

  readonly sorted = computed(() =>
    [...this.categories()].sort((a, b) => b.count - a.count || a.name.localeCompare(b.name)));

  readonly newProblem = computed(() => validateCategoryDraft(this.newName(), this.categories()));
  readonly newNameBlocked = computed(() => {
    const p = this.newProblem();
    return p !== null && p !== 'unchanged';
  });

  readonly tooLongText = () => this.t('ts.cat.nameTooLong')
    .replace('{max}', String(MAX_CATEGORY_NAME_LENGTH));

  ngOnInit(): void {
    this.load();
  }

  /** 从后端真源拉取(含空分类与计数)。 */
  load(): void {
    this.loading.set(true);
    this.knowledgeApi.getCategories().subscribe({
      next: (list) => {
        this.categories.set((list ?? []).map(c => ({ id: c.id, name: c.name, count: c.count })));
        this.loading.set(false);
      },
      error: (e: unknown) => {
        this.error.set(this.describeError(e));
        this.loading.set(false);
      },
    });
  }

  private problemText(p: CategoryDraftProblem): string {
    switch (p) {
      case 'empty': return this.t('ts.category.nameEmpty');
      case 'tooLong': return this.tooLongText();
      case 'duplicate': return this.t('ts.category.existsUseMerge');
      default: return '';
    }
  }

  private describeError(e: unknown): string {
    switch (classifyCategoryWriteError(e)) {
      case 'exists': return this.t('ts.category.existsUseMerge');
      case 'protected': return this.t('ts.category.cannotDeleteUncategorized');
      case 'tooLong': return this.tooLongText();
      default: return this.t('ts.cat.genericError');
    }
  }

  /** 新增分类。同名在前端拦下,后端 409 仍走 describeError 兜底。 */
  addCategory(): void {
    if (!shouldStartCategorySubmit(this.busy())) return;
    const n = this.newName().trim();
    const p = validateCategoryDraft(n, this.categories());
    if (!n || p === 'unchanged') return;
    if (p !== null) { this.error.set(this.problemText(p)); return; }
    this.error.set('');
    this.busy.set(true);
    this.knowledgeApi.createCategory(n).subscribe({
      next: () => {
        this.newName.set('');
        this.changed = true;
        this.busy.set(false);
        this.load();
      },
      error: (e: unknown) => { this.error.set(this.describeError(e)); this.busy.set(false); },
    });
  }

  startRename(c: CategoryRow): void {
    this.editingId.set(c.id);
    this.editDraft.set(c.name);
    this.error.set('');
  }

  cancelRename(): void {
    this.editingId.set(null);
    this.error.set('');
  }

  /** 站内确认弹窗(全站 ConfirmDialog);true 才继续,取消/Esc/遮罩一律中止。 */
  private confirmDlg(body: string, danger: boolean): Promise<boolean> {
    const ref = this.dialog.open(ConfirmDialogComponent, {
      width: '360px', panelClass: 'app-confirm', autoFocus: false,
      data: {
        title: danger ? this.t('common.delete') : this.t('common.confirmTitle'),
        body,
        confirmText: danger ? this.t('common.delete') : this.t('common.confirm'),
        cancelText: this.t('common.cancel'),
        danger,
      } as ConfirmDialogData,
    });
    return new Promise((resolve) => ref.afterClosed().subscribe((v) => resolve(v === true)));
  }

  async confirmRename(c: CategoryRow): Promise<void> {
    if (!shouldStartCategorySubmit(this.busy())) return;
    const newName = this.editDraft().trim();
    const p = validateCategoryDraft(newName, this.categories(), c.id);
    if (p === 'unchanged') { this.cancelRename(); return; }
    if (p !== null) { this.error.set(this.problemText(p)); return; }
    if (c.count > 0) {
      this.busy.set(true);
      const msg = this.t('ts.cat.renameWarn')
        .replace('{n}', String(c.count)).replace('{from}', c.name).replace('{to}', newName);
      if (!(await this.confirmDlg(msg, false))) { this.busy.set(false); return; }
    }
    this.busy.set(true);
    this.knowledgeApi.renameCategory(c.id, newName).subscribe({
      next: () => {
        this.tsLocal.notifyCategoryRenamed(c.name, newName);
        this.editingId.set(null);
        this.changed = true;
        this.busy.set(false);
        this.load();
      },
      error: (e: unknown) => { this.error.set(this.describeError(e)); this.busy.set(false); },
    });
  }

  startMerge(c: CategoryRow): void {
    this.mergeSourceId.set(c.id);
    this.mergeTargetId.set(null);
    this.error.set('');
  }

  cancelMerge(): void {
    this.mergeSourceId.set(null);
    this.mergeTargetId.set(null);
    this.error.set('');
  }

  isDeletable(c: CategoryRow): boolean {
    return isDeletableCategory(c);
  }

  /** 候选目标(排除源自身),供合并下拉用。 */
  mergeTargets(sourceId: string): CategoryRow[] {
    return mergeTargetsFor(this.categories(), sourceId);
  }

  async confirmMerge(source: CategoryRow): Promise<void> {
    if (!shouldStartCategorySubmit(this.busy())) return;
    const target = this.categories().find(c => c.id === this.mergeTargetId());
    if (!target) { this.error.set(this.t('ts.category.mergeNeedTarget')); return; }
    this.busy.set(true);
    const msg = this.t('ts.category.mergeConfirm')
      .replace('{n}', String(source.count))
      .replace('{from}', source.name)
      .replace('{to}', target.name);
    if (!(await this.confirmDlg(msg, false))) { this.busy.set(false); return; }
    this.knowledgeApi.mergeCategories(source.id, target.id).subscribe({
      next: () => {
        this.tsLocal.notifyCategoryRenamed(source.name, target.name);
        this.mergeSourceId.set(null);
        this.mergeTargetId.set(null);
        this.changed = true;
        this.busy.set(false);
        this.load();
      },
      error: (e: unknown) => { this.error.set(this.describeError(e)); this.busy.set(false); },
    });
  }

  async deleteCategory(c: CategoryRow): Promise<void> {
    if (!isDeletableCategory(c)) {
      this.error.set(this.t('ts.category.cannotDeleteUncategorized'));
      return;
    }
    if (!shouldStartCategorySubmit(this.busy())) return;
    this.busy.set(true);
    if (c.count > 0) {
      const msg = this.t('ts.cat.deleteWarn')
        .replace('{n}', String(c.count))
        .replace('{name}', c.name);
      if (!(await this.confirmDlg(msg, true))) { this.busy.set(false); return; }
    }
    this.knowledgeApi.deleteCategory(c.id).subscribe({
      next: () => {
        this.tsLocal.notifyCategoryDeleted(c.name);
        this.changed = true;
        this.busy.set(false);
        this.load();
      },
      error: (e: unknown) => { this.error.set(this.describeError(e)); this.busy.set(false); },
    });
  }

  close(): void {
    this.dialogRef.close(this.changed);
  }
}
