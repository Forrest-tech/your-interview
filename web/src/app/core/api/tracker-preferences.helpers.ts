/**
 * Tracker 收藏/自备问题的**纯决策函数**(COD-10a/票14)。
 *
 * 从 TrackerPreferencesService 抽出的无副作用判定。S30 Part B 已移除一次性导入,
 * 本文件只剩解析、状态机与本地数据状态判定;单独成文件便于单测。
 */

/**
 * 解析 localStorage 里的字符串数组(收藏 id / 自备问题)。
 * 容错口径:raw 为 null、非法 JSON、非数组、数组含非字符串项 → 一律收敛为
 * 「只含字符串项的数组」,不抛错 —— 旧数据脏了也不能让页面崩,更不能丢掉
 * 其中完好的条目。
 */
export function parseStringArray(raw: string | null): string[] {
  if (raw === null) return [];
  try {
    const parsed: unknown = JSON.parse(raw);
    if (!Array.isArray(parsed)) return [];
    return parsed.filter((x): x is string => typeof x === 'string');
  } catch {
    return [];
  }
}

/** ensure 类一次性加载的状态机(票14/15/16 三面同口径,票82 统一)。 */
export type EnsureState = 'idle' | 'loading' | 'loaded';

/**
 * 是否应发起(或重新发起)一次性加载(票82,口径同 techstack-local.helpers):
 * 未登录不触发;在飞不重复;idle 总是发起;loaded 只对加载时那个用户
 * 有效,换账号必须重载。失败回 idle 由服务层保证(不闩锁)。
 */
export function shouldEnsureLoad(
  state: EnsureState, loadedUserId: string | null, currentUserId: string | null
): boolean {
  if (!currentUserId) return false;
  if (state === 'loading') return false;
  if (state === 'idle') return true;
  return loadedUserId !== currentUserId;
}

// ---------- 票73 / S16:账号级偏好的旧数据解析与「本地数据状态」 ----------

/** 旧 localStorage 每周目标(yi-tracker-weekly-goal)→ 可用目标;非法/缺失返回 null。 */
export function parseLegacyGoal(raw: string | null): number | null {
  if (raw === null) return null;
  const v = parseInt(raw, 10);
  return Number.isFinite(v) && v > 0 && v <= 100 ? v : null;
}

/** 旧幽灵横幅「不再提示」只是布尔标记('1'),无法映射到具体投递,仅用于判断是否有旧数据。 */
export function hasLegacyGhostingHidden(raw: string | null): boolean {
  return raw === '1';
}

export type LocalStoreName = 'favorites' | 'weeklyGoal' | 'ghosting' | 'questions';
export type LocalStoreState = 'none' | 'pending' | 'imported';
export interface LocalStoreStatus {
  store: LocalStoreName;
  state: LocalStoreState;
}

/**
 * Settings「本地数据状态」的判定:对每个旧浏览器存储,说明是否有旧数据、是否已导入。
 *   none     无本地旧数据(无需导入)
 *   pending  有旧数据但尚未导入(本设备下次打开 Tracker 会导入)
 *   imported 已导入到账号
 * keys 为 localStorage 全部键;get 读取值。纯函数,便于单测。
 */
export function localDataStatuses(
  keys: readonly string[], get: (key: string) => string | null
): LocalStoreStatus[] {
  const favPresent = parseStringArray(get('yi-tracker-favorites')).length > 0;
  const favImported = get('yi-tracker-favorites-imported') === '1';

  const goalPresent = parseLegacyGoal(get('yi-tracker-weekly-goal')) !== null;
  const ghostPresent = hasLegacyGhostingHidden(get('yi.ghostingDismissed'));
  const prefsImported = get('yi.trackerPrefsImported') === '1';

  const qPrefix = 'yi-tracker-questions-';
  const qImportedPrefix = 'yi-tracker-questions-imported-';
  const qIds = keys
    .filter(k => k.startsWith(qPrefix) && !k.startsWith(qImportedPrefix))
    .map(k => k.slice(qPrefix.length))
    .filter(id => parseStringArray(get(qPrefix + id)).length > 0);
  const qAllImported = qIds.every(id => get(qImportedPrefix + id) === '1');

  const state = (present: boolean, imported: boolean): LocalStoreState =>
    !present ? 'none' : imported ? 'imported' : 'pending';

  return [
    { store: 'favorites', state: state(favPresent, favImported) },
    { store: 'weeklyGoal', state: state(goalPresent, prefsImported) },
    { store: 'ghosting', state: state(ghostPresent, prefsImported) },
    { store: 'questions', state: qIds.length === 0 ? 'none' : qAllImported ? 'imported' : 'pending' },
  ];
}
