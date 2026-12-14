import { validateCategoryName } from '../../../core/api/techstack-local.helpers';

/** 分类管理弹窗的一行(来自 GET /api/knowledge/categories)。 */
export interface CategoryRow {
  id: string;
  name: string;
  count: number;
}

/** 未分类是后端保留分类,不可删除(后端 409 category.protected)。 */
export const UNCATEGORIZED_NAME = 'Uncategorized';

/** 名称大小写不敏感的规范比较键(与后端 NormalizedName = lower(trim(Name)) 同口径)。 */
export function normalizeCategoryName(name: string): string {
  return name.trim().toLowerCase();
}

export type CategoryDraftProblem = 'empty' | 'tooLong' | 'duplicate' | 'unchanged';

/**
 * 新建/改名草稿的纯校验。
 * - empty / tooLong:与后端同口径(trim 后非空、≤100)
 * - duplicate:规范名与**其他**分类相撞(自身不算),改名应引导用合并
 * - unchanged:与当前名逐字相同(无操作);仅改大小写不算 unchanged
 * 返回 null 表示可以提交。
 */
export function validateCategoryDraft(
  draft: string,
  categories: readonly CategoryRow[],
  editingId: string | null = null,
): CategoryDraftProblem | null {
  const v = validateCategoryName(draft);
  if (!v.valid) return v.reason === 'tooLong' ? 'tooLong' : 'empty';
  const name = draft.trim();
  const key = normalizeCategoryName(name);
  if (editingId !== null) {
    const current = categories.find(c => c.id === editingId);
    if (current && current.name === name) return 'unchanged';
  }
  const clash = categories.some(c => c.id !== editingId && normalizeCategoryName(c.name) === key);
  return clash ? 'duplicate' : null;
}

/** 合并的目标候选:排除源分类本身,按名字排序。 */
export function mergeTargetsFor(categories: readonly CategoryRow[], sourceId: string): CategoryRow[] {
  return categories
    .filter(c => c.id !== sourceId)
    .sort((a, b) => a.name.localeCompare(b.name));
}

/** 分类是否可删除(未分类不可删)。 */
export function isDeletableCategory(c: Pick<CategoryRow, 'name'>): boolean {
  return c.name !== UNCATEGORIZED_NAME;
}

/**
 * 写操作失败的归类:409 → exists(同名占用)/ protected(未分类);
 * 其余走既有 validation / tooLong / generic 口径。
 */
export type CategoryWriteError = 'exists' | 'protected' | 'tooLong' | 'generic';

export function classifyCategoryWriteError(e: unknown): CategoryWriteError {
  const err = e as { status?: number; code?: string; validation?: { reason?: string } } | null;
  if (err?.status === 409) {
    return err.code === 'category.protected' ? 'protected' : 'exists';
  }
  if (err?.validation?.reason === 'tooLong') return 'tooLong';
  return 'generic';
}

/**
 * 卡片编辑保存时解析分类 id:输入名与已有分类同名(忽略大小写、trim)则带上该分类 id;
 * 否则返回 null,由后端按 topic 解析或新建(新名 = 新建分类,与旧客户端口径一致)。
 */
export function categoryIdForTopic(
  topic: string,
  categories: readonly Pick<CategoryRow, 'id' | 'name'>[],
): string | null {
  const key = normalizeCategoryName(topic);
  if (!key) return null;
  return categories.find(c => normalizeCategoryName(c.name) === key)?.id ?? null;
}
