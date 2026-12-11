/**
 * S11:Tracker 的 Playbook chip 所需的纯函数(无副作用,便于单测)。
 *
 * 后端 `GET /api/interviews/by-applications?ids=` 一次最多接受 200 个投递 id,
 * 这里负责分批;返回值折叠成 applicationId → entryId 的 Map,供模板按投递查找。
 */

/** 后端单次批量查询的上限(与 GetEntryIdsByApplicationsQueryHandler.MaxIds 一致)。 */
export const PLAYBOOK_LINK_BATCH_SIZE = 200;

/** 把投递 id 切成不超过 size 的批次;去重、去空,保持首次出现的顺序。 */
export function chunkApplicationIds(ids: readonly string[], size = PLAYBOOK_LINK_BATCH_SIZE): string[][] {
  const seen = new Set<string>();
  const unique: string[] = [];
  for (const raw of ids) {
    const id = (raw ?? '').trim();
    if (!id || seen.has(id)) continue;
    seen.add(id);
    unique.push(id);
  }
  const batches: string[][] = [];
  for (let i = 0; i < unique.length; i += size) batches.push(unique.slice(i, i + size));
  return batches;
}

/** 把接口返回的 {applicationId, entryId}[] 折叠成 Map;非法行忽略。 */
export function toEntryIdMap(rows: readonly { applicationId?: string; entryId?: string }[] | null | undefined): Map<string, string> {
  const map = new Map<string, string>();
  for (const row of rows ?? []) {
    if (row && typeof row.applicationId === 'string' && typeof row.entryId === 'string' && row.entryId) {
      map.set(row.applicationId, row.entryId);
    }
  }
  return map;
}
