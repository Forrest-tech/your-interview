import { Component, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialogModule, MatDialogRef, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatTooltipModule } from '@angular/material/tooltip';
import { I18nService } from '../../core/i18n/i18n.service';
import { AdminPermission, AdminRole } from '../../core/models/api.models';
import { textLengthError } from '../../core/api/validation-errors.helpers';

export interface AdminRoleDialogData {
  mode: 'create' | 'edit';
  role?: AdminRole;
  /** 权限点目录(GET /api/admin/permissions),按 resource 分组渲染。 */
  permissions: AdminPermission[];
}

/** 与 POST/PUT /api/admin/roles 的 body 对应。 */
export interface AdminRoleForm {
  name: string;
  description?: string;
  permissions: string[];
}

interface PermGroup {
  resource: string;
  items: AdminPermission[];
}

/**
 * 新建 / 编辑角色弹窗。
 *
 * 权限点按资源分组而不是一条长列表:
 *   21 个权限点平铺成一列,管理员要勾"mock 相关的三个"得上下翻找两屏;
 *   分组后每组一行,眼睛扫一遍就能定位。
 */
@Component({
  selector: 'app-admin-role-dialog',
  standalone: true,
  imports: [
    CommonModule, FormsModule, MatDialogModule, MatFormFieldModule, MatInputModule,
    MatCheckboxModule, MatButtonModule, MatIconModule, MatTooltipModule
  ],
  template: `
    <h2 mat-dialog-title>{{ isEdit ? t('admin.editRole') : t('admin.newRole') }}</h2>

    <mat-dialog-content class="rd-body">
      <mat-form-field appearance="outline" class="full">
        <mat-label>{{ t('admin.fieldRoleName') }}</mat-label>
        <input matInput name="roleName" [disabled]="systemRole" [(ngModel)]="name"
               (ngModelChange)="clearFieldError('name')" autocomplete="off">
      </mat-form-field>
      @if (fieldErrors().name) {
        <div class="field-error" role="alert">{{ fieldErrors().name }}</div>
      }

      <mat-form-field appearance="outline" class="full">
        <mat-label>{{ t('admin.fieldRoleDesc') }}</mat-label>
        <input matInput name="roleDesc" [disabled]="systemRole" [(ngModel)]="description"
               (ngModelChange)="clearFieldError('description')" autocomplete="off">
      </mat-form-field>
      @if (fieldErrors().description) {
        <div class="field-error" role="alert">{{ fieldErrors().description }}</div>
      }

      @if (systemRole) {
        <p class="sys-note" data-testid="system-role-hint"><mat-icon>lock</mat-icon> {{ t('admin.roles.systemReadOnly') }}</p>
      }

      <div class="perm-head">
        <span class="perm-title">{{ tn('admin.permCount', selected().length) }}</span>
        <span class="spacer"></span>
        <button mat-button type="button" [disabled]="systemRole" (click)="selectAll()">{{ t('admin.selectAll') }}</button>
        <button mat-button type="button" [disabled]="systemRole" (click)="clearAll()">{{ t('admin.clearAll') }}</button>
      </div>

      <div class="perm-groups">
        @for (g of groups(); track g.resource) {
          <div class="perm-group">
            <div class="group-head">
              <span class="group-name">{{ g.resource }}</span>
              <span class="group-meta">
                {{ pickedIn(g) }} / {{ g.items.length }}
              </span>
              <button mat-button type="button" class="mini" [disabled]="systemRole"
                      (click)="toggleGroup(g)">
                {{ pickedIn(g) === g.items.length ? t('admin.clearAll') : t('admin.selectAll') }}
              </button>
            </div>
            <div class="perm-items">
              @for (p of g.items; track p.key) {
                <mat-checkbox [checked]="selected().includes(p.key)" [disabled]="systemRole"
                              (change)="toggle(p.key, $any($event).checked)"
                              [matTooltip]="p.description">
                  <span class="perm-key">{{ p.key }}</span>
                </mat-checkbox>
              }
            </div>
          </div>
        }
      </div>

      @if (error()) {
        <div class="err"><mat-icon>error_outline</mat-icon> {{ error() }}</div>
      }
    </mat-dialog-content>

    <mat-dialog-actions align="end">
      <button mat-button mat-dialog-close>{{ t('common.cancel') }}</button>
      @if (!systemRole) {
        <button mat-raised-button color="primary" [disabled]="!canSave()" (click)="save()">
          {{ isEdit ? t('common.save') : t('common.create') }}
        </button>
      }
    </mat-dialog-actions>
  `,
  styles: [`
    .rd-body { display: flex; flex-direction: column; min-width: 560px; max-width: 720px; }
    .full { width: 100%; }
    .sys-note {
      display: flex; align-items: center; gap: 6px;
      margin: -4px 0 8px; font-size: 12.5px; opacity: 0.65;
    }
    .sys-note mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .perm-head { display: flex; align-items: center; gap: 4px; margin: 6px 0 8px; }
    .perm-title { font-size: 12.5px; font-weight: 600; opacity: 0.75; }
    .spacer { flex: 1 1 auto; }
    .perm-groups {
      display: grid; grid-template-columns: repeat(auto-fit, minmax(240px, 1fr));
      gap: 10px; max-height: 46vh; overflow-y: auto; padding-right: 4px;
    }
    .perm-group { border: 1px solid rgba(15, 23, 42, 0.08); border-radius: 8px; padding: 8px 10px; }
    .group-head { display: flex; align-items: center; gap: 8px; margin-bottom: 4px; }
    .group-name { font-size: 13px; font-weight: 600; text-transform: capitalize; }
    .group-meta { font-size: 11.5px; opacity: 0.5; }
    .mini { --mdc-button-label-text-size: 11.5px; font-size: 11.5px; min-width: 0; }
    .perm-items { display: flex; flex-direction: column; }
    .perm-key {
      font-family: ui-monospace, SFMono-Regular, Menlo, monospace; font-size: 12px;
    }
    .err {
      display: flex; align-items: center; gap: 6px;
      margin-top: 8px; padding: 8px 12px; border-radius: 6px;
      background: #fef2f2; color: #dc2626; font-size: 13px;
    }
    .err mat-icon { font-size: 18px; width: 18px; height: 18px; }
    /* 票106(C5):字段级校验提示(对齐票12/75 .field-error 口径) */
    .field-error { color: #dc2626; font-size: 12px; margin: -14px 0 10px 2px; }
  `]
})
export class AdminRoleDialogComponent {
  private readonly ref = inject(MatDialogRef<AdminRoleDialogComponent, AdminRoleForm | null>);
  readonly data = inject<AdminRoleDialogData>(MAT_DIALOG_DATA);
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);
  /** 带计数占位符的文案(Angular 模板里拿不到全局 String())。 */
  tn = (key: string, n: number): string => this.i18n.tn(key, n);

  readonly isEdit = this.data.mode === 'edit';
  /** 系统内置角色:名字锁死,只有说明可改。 */
  readonly systemRole = this.data.role?.isSystemRole === true;

  name = this.data.role?.name ?? '';
  description = this.data.role?.description ?? '';
  readonly selected = signal<string[]>([...(this.data.role?.permissions ?? [])]);
  readonly error = signal<string | null>(null);
  /**
   * 票106(C5):角色字段级长度错误。后端上限:Name≤100(AdminUpsertRoleCommandValidator,
   * 建/改同命令);Description 校验器无规则,但 AppRole.Description 的 EF
   * HasMaxLength(500) 为硬上限(超限落库 500),一并按 500 拦截。
   * 与用户弹窗同构(票75 B7):只有前端拦截半边,服务端映射无字段锚点不可达。
   */
  readonly ROLE_NAME_MAX = 100;
  readonly ROLE_DESC_MAX = 500;
  readonly fieldErrors = signal<Partial<Record<'name' | 'description', string>>>({});

  clearFieldError(field: 'name' | 'description'): void {
    if (this.fieldErrors()[field]) {
      const next = { ...this.fieldErrors() };
      delete next[field];
      this.fieldErrors.set(next);
    }
  }

  readonly groups = computed<PermGroup[]>(() => {
    const byResource = new Map<string, AdminPermission[]>();
    for (const p of this.data.permissions) {
      const list = byResource.get(p.resource) ?? [];
      list.push(p);
      byResource.set(p.resource, list);
    }
    return [...byResource.entries()]
      .map(([resource, items]) => ({ resource, items }))
      .sort((a, b) => a.resource.localeCompare(b.resource));
  });

  pickedIn(g: PermGroup): number {
    const s = this.selected();
    return g.items.filter((p) => s.includes(p.key)).length;
  }

  toggle(key: string, on: boolean): void {
    this.selected.update((cur) =>
      on ? (cur.includes(key) ? cur : [...cur, key]) : cur.filter((k) => k !== key));
  }

  toggleGroup(g: PermGroup): void {
    const keys = g.items.map((p) => p.key);
    const allPicked = this.pickedIn(g) === g.items.length;
    this.selected.update((cur) =>
      allPicked ? cur.filter((k) => !keys.includes(k))
        : [...cur.filter((k) => !keys.includes(k)), ...keys]);
  }

  selectAll(): void {
    this.selected.set(this.data.permissions.map((p) => p.key));
  }

  clearAll(): void {
    this.selected.set([]);
  }

  canSave(): boolean {
    // S09:系统角色只读,不提供保存
    return !this.systemRole && this.name.trim().length > 0;
  }

  save(): void {
    // 票106(C5):长度拦截先于既有 canSave 校验,超限亮字段下含上限提示、弹窗不关
    const preErrors: Partial<Record<'name' | 'description', string>> = {};
    if (textLengthError(this.name.trim(), this.ROLE_NAME_MAX)) {
      preErrors.name = this.i18n.tf('validation.tooLong', { max: this.ROLE_NAME_MAX });
    }
    if (textLengthError(this.description?.trim(), this.ROLE_DESC_MAX)) {
      preErrors.description = this.i18n.tf('validation.tooLong', { max: this.ROLE_DESC_MAX });
    }
    if (this.systemRole) return;
    if (Object.keys(preErrors).length > 0) { this.fieldErrors.set(preErrors); return; }
    this.fieldErrors.set({});
    if (!this.canSave()) {
      this.error.set(this.t('admin.fieldRoleName'));
      return;
    }
    this.ref.close({
      name: this.name.trim(),
      description: this.description?.trim() || undefined,
      permissions: this.selected()
    });
  }
}
