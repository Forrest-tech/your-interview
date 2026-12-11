import { Component, EventEmitter, inject, Input, Output, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { CdkDragDrop, DragDropModule, moveItemInArray } from '@angular/cdk/drag-drop';
import { firstValueFrom } from 'rxjs';

import { PracticeApiService, PracticeCategoryDto } from '../../core/api/practice-api.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { MaterialNode } from '../../shared/material-tree/material-tree.component';

/** 模板定义:一个模板 = 若干类别,每类一棵素材树(全部走 i18n 取名)。 */
interface TemplateCategoryDef { nameKey: string; folders: { nameKey: string; files: string[] }[] }
interface TemplateDef { key: string; labelKey: string; descKey: string; categories: TemplateCategoryDef[] }

/**
 * 练习类别管理(★ 2026-09-25 Forrest;第九轮改为**可嵌入组件**)。
 *
 * ★ 第九轮:类别管理不再单独开弹窗,作为「素材管理」弹窗的
 *   「Categories」页签嵌入(material-transfer-dialog 宿主)。
 *   自己不再渲染弹窗外壳/标题/按钮,只输出内容,通过事件与宿主通信:
 *   · (changed)  类别列表发生任何增删改/排序 → 宿主同步自己的下拉数据源;
 *   · (imported) 模板导入产生的素材骨架 → 宿主合并进整树并关闭弹窗。
 *
 * UX 参考(业界成熟模式):
 *  · Anki 卡组 / Notion 数据库视图的"管理"面板:列表 + 底部新增,
 *    高频的"改个名、拖个序"就地完成,不打断;
 *  · 双击名称进入就地重命名(Enter / 失焦提交,Esc 取消),
 *    与 VS Code / Finder 的文件重命名交互一致;
 *  · 删除采用**两步确认**(点一下变红色确认态,再点才真删);
 *  · 拖拽排序用 CDK DragDrop,松手即持久化,无需"保存"按钮;
 *  · 「未分类」系统行常驻底部(参考 Gmail 系统标签:不可删改,固定在列表)。
 */
@Component({
  selector: 'app-category-manager',
  standalone: true,
  imports: [
    CommonModule, FormsModule, MatButtonModule, MatIconModule,
    MatTooltipModule, MatSnackBarModule, DragDropModule
  ],
  template: `
    <p class="cat-hint">{{ t('practice.categoryHint') }}</p>

    @if (items().length > 0) {
      <div class="cat-list" cdkDropList cdkDropListOrientation="vertical"
           (cdkDropListDropped)="drop($event)">
        @for (c of items(); track c.id) {
          <div class="cat-row" cdkDrag [class.confirming]="confirmDeleteId() === c.id">
            <mat-icon class="drag-handle" cdkDragHandle
                      [matTooltip]="t('practice.categoryDrag')">drag_indicator</mat-icon>

            @if (editingId() === c.id) {
              <!-- 票106(C4):后端类别名上限 100(Handler 校验),重命名输入此前独缺 maxlength,
                   与同弹窗新增输入(已有 maxlength=100)同口径补齐前端拦截 -->
              <input class="cat-edit" [(ngModel)]="editName" maxlength="100"
                     (keyup.enter)="commitRename(c)" (keyup.escape)="cancelRename()"
                     (blur)="commitRename(c)" />
            } @else {
              <span class="cat-name" (dblclick)="startRename(c)">{{ c.name }}</span>
            }

            <span class="spacer"></span>

            @if (editingId() === c.id) {
              <button mat-icon-button (mousedown)="commitRename(c)"
                      [matTooltip]="t('dialog.saveConfirm')">
                <mat-icon>check</mat-icon>
              </button>
            } @else {
              <button mat-icon-button (click)="startRename(c)"
                      [matTooltip]="t('practice.categoryRename')">
                <mat-icon>edit</mat-icon>
              </button>
            }

            @if (c.linkedSource !== 'techstack') {
              <button mat-icon-button (click)="toggleLink(c)"
                      [matTooltip]="t('practice.categoryLinkTs')">
                <mat-icon>link</mat-icon>
              </button>
            } @else {
              <button mat-icon-button (click)="toggleLink(c)" class="linked"
                      [matTooltip]="t('practice.categoryUnlinkTs')">
                <mat-icon>link_off</mat-icon>
              </button>
            }

            @if (confirmDeleteId() === c.id) {
              <span class="confirm-text">{{ t('practice.categoryDelConfirm') }}</span>
              <button mat-icon-button class="del-yes" (click)="doDelete(c)">
                <mat-icon>check</mat-icon>
              </button>
              <button mat-icon-button (click)="confirmDeleteId.set(null)">
                <mat-icon>close</mat-icon>
              </button>
            } @else if (editingId() !== c.id) {
              <button mat-icon-button (click)="askDelete(c)"
                      [matTooltip]="t('practice.categoryDelete')">
                <mat-icon>delete_outline</mat-icon>
              </button>
            }
          </div>
        }
      </div>
    } @else {
      <p class="cat-empty">{{ t('practice.categoryEmpty') }}</p>
    }

    <!-- 「未分类」系统行常驻底部:它不是用户数据,永远存在,
         锁图标 + 说明,与可拖拽/可删除的用户类别明显区分。 -->
    <div class="cat-row cat-system">
      <mat-icon class="sys-lock">lock_outline</mat-icon>
      <span class="cat-name">{{ t('practice.categoryUncategorized') }}</span>
      <span class="sys-note">{{ t('practice.categorySystemNote') }}</span>
    </div>

    <div class="cat-add">
      <input class="cat-new" [(ngModel)]="newName"
             [placeholder]="t('practice.categoryNewPlaceholder')"
             (keyup.enter)="add()" maxlength="100" />
      <button mat-stroked-button [disabled]="!newName.trim() || saving()" (click)="add()">
        <mat-icon>add</mat-icon>{{ t('practice.categoryAdd') }}
      </button>
    </div>

    <!-- 导入模板:一键生成"类别 + 素材骨架"。下拉选模板 → 说明预览 →
         显式点「导入」才执行,不搞一次点击就写库的隐式行为。 -->
    <div class="cat-import">
      <div class="cat-import-title">{{ t('practice.templateTitle') }}</div>
      <div class="cat-import-row">
        <select class="cat-tpl-select" [(ngModel)]="selectedTemplateKey">
          <option [value]="''" disabled>{{ t('practice.templatePlaceholder') }}</option>
          @for (tpl of templates; track tpl.key) {
            <option [value]="tpl.key">{{ t(tpl.labelKey) }}</option>
          }
        </select>
        <button mat-stroked-button
                [disabled]="!selectedTemplateKey || importing() || saving()"
                (click)="importTemplate()">
          <mat-icon>download</mat-icon>{{ t('practice.templateImport') }}
        </button>
      </div>
      @if (templateByKey(selectedTemplateKey); as tpl) {
        <p class="cat-tpl-desc">{{ t(tpl.descKey) }}</p>
      }
    </div>
  `,
  styles: [`
    .cat-hint { margin: 0 0 12px; font-size: 12.5px; color: #64748b; }

    .cat-list { display: flex; flex-direction: column; gap: 4px; }
    .cat-row {
      display: flex; align-items: center; gap: 4px;
      padding: 4px 6px;
      background: #ffffff;
      border: 1px solid #e2e8f0;
      border-radius: 8px;
    }
    .cat-row.confirming { border-color: #fef2f2; background: #fef2f2; }

    .drag-handle {
      cursor: grab; color: #e2e8f0;
      font-size: 18px; width: 18px; height: 18px;
    }
    .drag-handle:active { cursor: grabbing; }
    .cdk-drag-preview .drag-handle, .cdk-drag-dragging .drag-handle { cursor: grabbing; }

    .cat-name {
      flex: 1; min-width: 0;
      overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
      font-size: 13.5px; color: #0f172a;
      cursor: default;
    }
    .cat-edit {
      flex: 1; min-width: 0;
      height: 28px; padding: 0 8px;
      font-size: 13px;
      border: 1px solid #2563eb; border-radius: 6px;
      outline: none;
    }

    .spacer { flex: 1; }

    .confirm-text { font-size: 12px; color: #dc2626; white-space: nowrap; }
    .del-yes { color: #dc2626 !important; }

    .cat-empty { margin: 4px 0 10px; font-size: 13px; color: #64748b; }

    /* ★ 未分类系统行:锁图标 + 灰调,不可拖/不可删 */
    .cat-row.cat-system { margin-top: 8px; background: #eff6ff; border-style: dashed; }
    .sys-lock { color: #e2e8f0; font-size: 18px; width: 18px; height: 18px; }
    .sys-note { font-size: 11.5px; color: #64748b; white-space: nowrap; }

    /* ★ 导入模板区 */
    .cat-import {
      margin-top: 12px; padding-top: 12px;
      border-top: 1px solid #f1f5f9;
    }
    .cat-import-title {
      font-size: 12.5px; font-weight: 600; color: #475569;
      margin-bottom: 8px;
    }
    .cat-import-row { display: flex; align-items: center; gap: 8px; }
    .cat-tpl-select {
      flex: 1; min-width: 0;
      height: 32px; padding: 0 8px;
      font-size: 13px; font-family: inherit;
      border: 1px solid #e2e8f0; border-radius: 6px;
      outline: none; background: #ffffff; color: #0f172a;
      transition: border-color .15s ease, box-shadow .15s ease;
    }
    .cat-tpl-select:focus { border-color: #2563eb; box-shadow: 0 0 0 2px rgba(37, 99, 235, .14); }
    .cat-tpl-desc { margin: 6px 2px 0; font-size: 12px; color: #64748b; }

    .cat-add {
      display: flex; align-items: center; gap: 8px;
      margin-top: 14px; padding-top: 12px;
      border-top: 1px solid #f1f5f9;
    }
    .cat-new {
      flex: 1; min-width: 0;
      height: 32px; padding: 0 10px;
      font-size: 13px;
      border: 1px solid #e2e8f0; border-radius: 6px;
      outline: none;
      transition: border-color .15s ease, box-shadow .15s ease;
    }
    .cat-new:focus { border-color: #2563eb; box-shadow: 0 0 0 2px rgba(37, 99, 235, .14); }

    .cdk-drag-preview {
      box-shadow: 0 4px 14px rgba(15, 23, 42, .16);
      border-radius: 8px;
    }
    .cdk-drag-placeholder { opacity: .35; }
  `]
})
export class CategoryManagerDialogComponent {
  private readonly api = inject(PracticeApiService);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);

  /** 宿主传入的类别快照;组件内维护自己的工作副本。 */
  @Input() set categories(list: PracticeCategoryDto[] | null | undefined) {
    this.items.set([...(list ?? [])]);
  }

  /** 类别列表发生任何变化(增/删/改/排序)→ 宿主同步数据源。 */
  @Output() changed = new EventEmitter<PracticeCategoryDto[]>();
  /** 模板导入产生的素材骨架根节点 → 宿主合并进整树(并关闭弹窗)。 */
  @Output() imported = new EventEmitter<MaterialNode[]>();

  /** 工作副本(排序/增删都先改这里,动作本身直接持久化)。 */
  readonly items = signal<PracticeCategoryDto[]>([]);

  newName = '';
  saving = signal(false);
  editingId = signal<string | null>(null);
  editName = '';
  /** 两步删除:正在等待二次确认的类别 id。 */
  readonly confirmDeleteId = signal<string | null>(null);

  private emitChanged(): void {
    this.changed.emit(this.items());
  }

  private err(e: unknown): string {
    const msg = (e as { message?: string; error?: { detail?: string; title?: string } } | null);
    return msg?.error?.detail || msg?.error?.title || msg?.message || this.t('practice.errUnknown');
  }

  private notify(msg: string): void {
    this.snack.open(msg, this.t('common.close'), { duration: 3000 });
  }

  // ---------- 新增 ----------
  add(): void {
    const name = this.newName.trim();
    if (!name || this.saving()) return;
    this.saving.set(true);
    this.api.createCategory(name).subscribe({
      next: (created) => {
        this.items.update((list) => [...list, created]);
        this.newName = '';
        this.saving.set(false);
        this.emitChanged();
      },
      error: (e) => {
        this.saving.set(false);
        this.notify(this.err(e));
      }
    });
  }

  // ---------- 重命名(就地编辑,Enter/失焦提交,Esc 取消) ----------
  startRename(c: PracticeCategoryDto): void {
    this.confirmDeleteId.set(null);
    this.editingId.set(c.id);
    this.editName = c.name;
  }

  cancelRename(): void {
    this.editingId.set(null);
  }

  commitRename(c: PracticeCategoryDto): void {
    if (this.editingId() !== c.id) return;          // Enter 后紧跟的 blur 是空操作
    const name = this.editName.trim();
    this.editingId.set(null);
    if (!name || name === c.name) return;
    this.api.renameCategory(c.id, name).subscribe({
      next: () => { c.name = name; this.emitChanged(); },
      error: (e) => this.notify(this.err(e))
    });
  }

  // ---------- 删除(两步确认) ----------
  askDelete(c: PracticeCategoryDto): void {
    this.confirmDeleteId.set(c.id);
  }

  /** 切换 Tech Stack 链接(Notion linked view 模式) */
  toggleLink(c: PracticeCategoryDto): void {
    const target = c.linkedSource === 'techstack' ? null : 'techstack';
    this.api.setCategoryLink(c.id, target).subscribe({
      next: () => {
        this.items.update(list => list.map(x =>
          x.id === c.id ? { ...x, linkedSource: target } : x));
        this.emitChanged();
      },
      error: (e) => this.notify(this.err(e))
    });
  }

  doDelete(c: PracticeCategoryDto): void {
    this.confirmDeleteId.set(null);
    this.api.deleteCategory(c.id, c.version ?? null).subscribe({
      next: () => {
        this.items.update((list) => list.filter((x) => x.id !== c.id));
        this.emitChanged();
      },
      error: (e) => this.notify(this.err(e))
    });
  }

  // ---------- 拖拽排序(松手即持久化) ----------
  drop(ev: CdkDragDrop<PracticeCategoryDto[]>): void {
    const list = [...this.items()];
    if (ev.previousIndex === ev.currentIndex) return;
    moveItemInArray(list, ev.previousIndex, ev.currentIndex);
    this.items.set(list);
    this.emitChanged();
    this.api.reorderCategories(list.map((x) => x.id)).subscribe({
      error: (e) => this.notify(this.err(e))
    });
  }

  // ---------- 导入模板 ----------

  /** 内置模板:求职面试 / 生活英语 / 学习计划。全部文案走 i18n。 */
  readonly templates: TemplateDef[] = [
    {
      key: 'jobInterview',
      labelKey: 'practice.tpl.jobInterview.label',
      descKey: 'practice.tpl.jobInterview.desc',
      categories: [
        {
          nameKey: 'practice.tpl.jobInterview.label',
          folders: [
            { nameKey: 'practice.ti.selfIntro', files: ['practice.ti.intro1m', 'practice.ti.whyCompany'] },
            { nameKey: 'practice.ti.tech', files: ['practice.ti.techList'] },
            { nameKey: 'practice.ti.behavioral', files: ['practice.ti.star'] },
            { nameKey: 'practice.ti.questions', files: ['practice.ti.questionsList'] }
          ]
        }
      ]
    },
    {
      key: 'dailyEnglish',
      labelKey: 'practice.tpl.dailyEnglish.label',
      descKey: 'practice.tpl.dailyEnglish.desc',
      categories: [
        {
          nameKey: 'practice.tpl.dailyEnglish.label',
          folders: [
            { nameKey: 'practice.ti.dailyTalk', files: ['practice.ti.smallTalkTopics'] },
            { nameKey: 'practice.ti.travel', files: ['practice.ti.airport'] },
            { nameKey: 'practice.ti.dining', files: ['practice.ti.restaurant'] }
          ]
        }
      ]
    },
    {
      key: 'studyPlan',
      labelKey: 'practice.tpl.studyPlan.label',
      descKey: 'practice.tpl.studyPlan.desc',
      categories: [
        {
          nameKey: 'practice.tpl.studyPlan.label',
          folders: [
            { nameKey: 'practice.ti.dailyPractice', files: ['practice.ti.practiceLog'] },
            { nameKey: 'practice.ti.notes', files: ['practice.ti.mistakeBook'] }
          ]
        }
      ]
    }
  ];

  selectedTemplateKey = '';
  readonly importing = signal(false);

  templateByKey(key: string): TemplateDef | undefined {
    return this.templates.find((tp) => tp.key === key);
  }

  private newId(): string {
    return 'n_' + Date.now().toString(36) + '_' + Math.random().toString(36).slice(2, 7);
  }

  /**
   * 导入所选模板:
   *  1. 逐个解析模板里的类别 —— 同名类别复用,没有就现场创建(按模板顺序落库);
   *  2. 为每个类别构建一棵素材树(根节点挂 categoryId,子级为模板骨架);
   *  3. 通过 (imported) 交给宿主合并进整树并关闭弹窗。
   * 全程 async 串行 —— 类别创建要等前一个返回才能保持顺序。
   */
  async importTemplate(): Promise<void> {
    const tpl = this.templateByKey(this.selectedTemplateKey);
    if (!tpl || this.importing()) return;
    this.importing.set(true);
    try {
      const importedNodes: MaterialNode[] = [];
      for (const catDef of tpl.categories) {
        const name = this.t(catDef.nameKey);
        // 同名复用,避免重复导入产生一堆同名类别
        let cat: PracticeCategoryDto | undefined = this.items().find((c) => c.name === name);
        if (!cat) {
          const created: PracticeCategoryDto = await firstValueFrom(this.api.createCategory(name));
          this.items.update((list) => [...list, created]);
          cat = created;
        }
        importedNodes.push(this.buildTemplateRoot(cat.id, cat.name, catDef.folders));
      }
      this.importing.set(false);
      this.imported.emit(importedNodes);
    } catch (e) {
      this.importing.set(false);
      this.notify(this.err(e));
    }
  }

  /** 模板类别 → 根节点(根名即类别名,children 为骨架文件夹)。 */
  private buildTemplateRoot(categoryId: string, rootName: string, folders: TemplateCategoryDef['folders']): MaterialNode {
    return {
      id: this.newId(),
      name: rootName,
      folder: true,
      expanded: true,
      categoryId,
      children: folders.map((f) => ({
        id: this.newId(),
        name: this.t(f.nameKey),
        folder: true,
        expanded: true,
        children: f.files.map((fk) => ({
          id: this.newId(),
          name: this.t(fk),
          folder: false,
          content: ''
        }))
      }))
    };
  }
}
