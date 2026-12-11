import type { KnowledgeSuggestion } from '../../../../core/models/api.models';

/** localStorage 键:已经为其弹过"已加入 Tech Stack 建议"提示的建议 id(按浏览器记)。 */
export const SUGGESTION_TOAST_SEEN_KEY = 'yi.s20.suggestToastSeen';

/** 已读 id 的上限,超出时丢弃最旧的,保证 localStorage 占用有界。 */
export const SUGGESTION_TOAST_SEEN_CAP = 500;

/** 本轮待确认建议中,尚未弹过提示的 id(保持列表原序)。 */
export function unseenSuggestionIdsForRound(
  pending: readonly { id: string; source: Pick<KnowledgeSuggestion['source'], 'roundId'> }[],
  roundId: string,
  seen: readonly string[],
): string[] {
  const seenSet = new Set(seen);
  return pending
    .filter(s => s.source.roundId === roundId && !seenSet.has(s.id))
    .map(s => s.id);
}

/** 把刚弹过的 id 追加进已读列表(去重),超过上限时丢最旧的。 */
export function appendSeenSuggestionIds(seen: readonly string[], ids: readonly string[]): string[] {
  const seenSet = new Set(seen);
  const merged = [...seen, ...ids.filter(id => !seenSet.has(id))];
  return merged.length > SUGGESTION_TOAST_SEEN_CAP
    ? merged.slice(merged.length - SUGGESTION_TOAST_SEEN_CAP)
    : merged;
}

/** 解析 localStorage 原始值;损坏或非数组时回落为空列表。 */
export function parseSeenSuggestionIds(raw: string | null | undefined): string[] {
  if (!raw) return [];
  try {
    const v: unknown = JSON.parse(raw);
    return Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : [];
  } catch {
    return [];
  }
}

/** 提示文案使用的 i18n 键:1 条用单数键,其余用复数键(zh/en/fr 三语同口径)。 */
export function suggestionToastKey(count: number): 'pb.v2.sugg.toastOne' | 'pb.v2.sugg.toastMany' {
  return count === 1 ? 'pb.v2.sugg.toastOne' : 'pb.v2.sugg.toastMany';
}
