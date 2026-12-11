import type { KnowledgeCategoryOption, KnowledgeSuggestion } from '../../core/models/api.models';

/** 弱项阈值(0-100 口径,与后端 WeakQuestionRules.Threshold 一致)。 */
export const WEAK_SCORE_THRESHOLD = 60;

/** 单项分数是否为弱项(严格小于阈值才算弱)。 */
export function isWeakScore(score: number): boolean {
  return Number.isFinite(score) && score < WEAK_SCORE_THRESHOLD;
}

/** 角标文案:0 不显示;超过 99 显示 99+。 */
export function suggestionBadge(count: number): string {
  if (!Number.isFinite(count) || count <= 0) return '';
  return count > 99 ? '99+' : String(count);
}

/**
 * 分类下拉的默认选中项:建议里记的分类名若能在分类列表里按名(忽略大小写)找到则选中,否则 null
 * (null = 交给后端用建议默认分类)。
 */
export function defaultCategoryIdFor(
  suggestion: Pick<KnowledgeSuggestion, 'categoryName'>,
  categories: readonly Pick<KnowledgeCategoryOption, 'id' | 'name'>[],
): string | null {
  const wanted = suggestion.categoryName.trim().toLowerCase();
  const hit = categories.find((c) => c.name.trim().toLowerCase() === wanted);
  return hit ? hit.id : null;
}

/** 从列表里移除一条建议(接受 / 忽略后本地同步,不必整表重拉)。 */
export function withoutSuggestion(list: readonly KnowledgeSuggestion[], id: string): KnowledgeSuggestion[] {
  return list.filter((s) => s.id !== id);
}
