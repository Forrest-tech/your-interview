import type { Application } from '../../../../core/models/api.models';

/** S13:公司/岗位名归一化(去首尾空白、小写、压缩空白),用于同公司判定。 */
export function normLinkName(raw: string | null | undefined): string {
  return (raw ?? '').trim().toLowerCase().replace(/\s+/g, ' ');
}

/** S13:是否同一公司(归一化后相等;任一方为空不算同公司)。 */
export function isSameCompany(appCompany: string | null | undefined, entryCompany: string | null | undefined): boolean {
  const a = normLinkName(appCompany);
  return a.length > 0 && a === normLinkName(entryCompany);
}

/** S13:搜索过滤 —— 查询词为空全部保留;否则公司名或岗位名包含查询词(不区分大小写)。 */
export function filterLinkCandidates(apps: readonly Application[], query: string): Application[] {
  const q = normLinkName(query);
  if (!q) return [...apps];
  return apps.filter(a =>
    normLinkName(a.companyName).includes(q) || normLinkName(a.role).includes(q));
}

/**
 * S13:排序 —— 与条目同公司的投递排前;其余保持输入顺序(Array.prototype.sort 稳定,
 * 输入即服务端的更新时间倒序)。不改动入参。
 */
export function sortLinkCandidates(apps: readonly Application[], entryCompany: string | null | undefined): Application[] {
  return [...apps].sort((x, y) => {
    const sx = isSameCompany(x.companyName, entryCompany) ? 0 : 1;
    const sy = isSameCompany(y.companyName, entryCompany) ? 0 : 1;
    return sx - sy;
  });
}

/** S13:picker 列表 = 先过滤、再同公司优先排序。 */
export function linkCandidates(apps: readonly Application[], entryCompany: string | null | undefined, query: string): Application[] {
  return sortLinkCandidates(filterLinkCandidates(apps, query), entryCompany);
}
