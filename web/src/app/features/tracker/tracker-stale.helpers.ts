/**
 * 票73 / S16:停滞(stale)与幽灵跟进(ghosting)的**唯一判定规则**。
 *
 * 列表徽标、「停滞」筛选、幽灵横幅三处都只调用本文件的函数,阈值来自账号偏好
 * (TrackerPreferencesService.staleDays,默认 14 天,区间 3–90),不再各自写死常量。
 *
 * 口径:
 *   - 只针对活跃阶段 Applied / Screen / Interview;
 *   - 最近活动时间 = lastActivityAt(后端 = max(updatedAt, 最近状态变更, 最近沟通));
 *     列表接口未带 lastActivityAt 时退回 updatedAt;两者都没有则不算停滞;
 *   - 严格大于阈值才算停滞(恰好 N 天不算,与旧 STALE_DAYS 口径一致)。
 *
 * 幽灵横幅 = Applied 且停滞、且未被「不再提示」。它只是停滞规则在 Applied 上的子集,
 * 阈值与其它两处共用同一个数。
 */

export const STALE_STATUSES: readonly string[] = ['Applied', 'Screen', 'Interview'];
export const GHOSTING_STATUS = 'Applied';
export const DEFAULT_STALE_DAYS = 14;
export const MIN_STALE_DAYS = 3;
export const MAX_STALE_DAYS = 90;

const DAY_MS = 86_400_000;

export interface StaleAppLike {
  id: string;
  status: string;
  updatedAt?: string | null;
  lastActivityAt?: string | null;
}

/** 最近活动时间的毫秒值;没有任何可用时间返回 null。 */
export function lastActivityMs(a: Pick<StaleAppLike, 'lastActivityAt' | 'updatedAt'>): number | null {
  const raw = a.lastActivityAt ?? a.updatedAt ?? null;
  if (!raw) return null;
  const t = new Date(raw).getTime();
  return Number.isFinite(t) ? t : null;
}

/** 唯一的停滞判定。 */
export function isStale(a: StaleAppLike, staleDays: number, now: number): boolean {
  if (!STALE_STATUSES.includes(a.status)) return false;
  const t = lastActivityMs(a);
  if (t === null) return false;
  return now - t > staleDays * DAY_MS;
}

/** 幽灵横幅的候选:Applied、停滞、且未被「不再提示」。 */
export function isGhostingCandidate(
  a: StaleAppLike, staleDays: number, now: number, dismissed: ReadonlySet<string>
): boolean {
  return a.status === GHOSTING_STATUS && !dismissed.has(a.id) && isStale(a, staleDays, now);
}

/** 停滞阈值的输入校验:整数且在 [3, 90]。非法返回 null(调用方不保存)。 */
export function parseStaleDaysInput(raw: string | number | null | undefined): number | null {
  if (raw === null || raw === undefined || raw === '') return null;
  const n = typeof raw === 'number' ? raw : Number(String(raw).trim());
  if (!Number.isInteger(n)) return null;
  return n >= MIN_STALE_DAYS && n <= MAX_STALE_DAYS ? n : null;
}
