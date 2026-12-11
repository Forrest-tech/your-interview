/**
 * S30(part A):Tracker 备份文件的**纯函数**(无副作用,Jest 覆盖)。
 *
 * 新格式(v2,本票起导出):一份 JSON 里装两个后端备份段 ——
 *   { format: 'your-interview-backup', version: 2, exportedAt, jobs: <GET /api/jobs/backup>,
 *     interviews: <GET /api/interviews/backup> }
 * 恢复时 jobs 段原样交给 POST /api/jobs/backup/restore,interviews 段原样交给
 * POST /api/interviews/backup/restore(两端都按 id 幂等 upsert)。
 *
 * 旧格式(v1,localStorage 时代 tracker 导出的文件):
 *   { version: 1, applications, knowledge, starStories: [...pb.starStories],
 *     debriefs: { 'pb.debrief.<后缀>': <已解析的值> }, pastedMaterial: { 'pb-pasted-<后缀>': '<原文>' } }
 * 其中 pb.* 三段映射成 Interviews 恢复体(无后端 id,按 clientId / 归档键合并)。
 * applications / knowledge 段旧导入本就不恢复,这里也不恢复(行为不变)。
 *
 * 本文件不依赖 PlaybookLocalService 等一次性导入 shim —— S30 part B 删 shim 后仍可用。
 */

export const BACKUP_FORMAT = 'your-interview-backup';
export const BACKUP_VERSION = 2;

/** 与后端 JobsBackupDto 同形(字段以后端为准,前端不改写,原样回传)。 */
export interface JobsBackup {
  formatVersion: number;
  exportedAt: string;
  companies: unknown[];
  applications: unknown[];
  favorites: unknown[];
  questions: unknown[];
  answerTemplates: unknown[];
  communications: unknown[];
  preferences: unknown | null;
}

export interface StarStoryBackup {
  id?: string | null;
  clientId: string;
  title: string;
  situation: string | null;
  task: string | null;
  action: string | null;
  result: string | null;
  tags: string | null;
  sortOrder?: number | null;
  createdAt?: string | null;
  updatedAt?: string | null;
}

export interface LegacyDebriefBackup { id?: string | null; entryKey: string; payloadJson: string; createdAt?: string | null }
export interface LegacyPastedBackup { id?: string | null; entryKey: string; content: string; createdAt?: string | null }

/** 与后端 InterviewsBackupDto 同形。 */
export interface InterviewsBackup {
  formatVersion: number;
  exportedAt: string;
  starStories: StarStoryBackup[];
  legacyDebriefs: LegacyDebriefBackup[];
  legacyPasted: LegacyPastedBackup[];
}

export interface BackupFile {
  format: typeof BACKUP_FORMAT;
  version: typeof BACKUP_VERSION;
  exportedAt: string;
  jobs: JobsBackup;
  interviews: InterviewsBackup;
}

/** 解析出的恢复计划:各段为 null = 该段不调用恢复端点。 */
export interface RestorePlan {
  kind: 'current' | 'legacy';
  jobs: JobsBackup | null;
  interviews: InterviewsBackup | null;
}

export type ParseBackupResult = { ok: true; plan: RestorePlan } | { ok: false; reason: 'invalid' | 'unsupportedVersion' };

/** 组装导出文件(两个后端段原样装入)。 */
export function buildBackupFile(jobs: JobsBackup, interviews: InterviewsBackup, now: Date): BackupFile {
  return { format: BACKUP_FORMAT, version: BACKUP_VERSION, exportedAt: now.toISOString(), jobs, interviews };
}

/** 下载文件名:your-interview-backup-YYYY-MM-DD.json(与旧导出同名,用户习惯不变)。 */
export function backupFileName(now: Date): string {
  return `your-interview-backup-${now.toISOString().slice(0, 10)}.json`;
}

function isRecord(v: unknown): v is Record<string, unknown> {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}

function str(v: unknown): string {
  return typeof v === 'string' ? v : '';
}

function strOrNull(v: unknown): string | null {
  return typeof v === 'string' && v !== '' ? v : null;
}

/** 旧故事标题为空时的兜底(后端标题必填;旧本地数据可能有空标题,不能因此整份失败)。 */
export const UNTITLED_STORY = 'Untitled story';

/**
 * 旧格式 pb.* 段 → Interviews 恢复体。容错口径同既有一次性导入:
 * 故事须是带非空字符串 id 的对象,同 id 只留最后一版;复盘值 = 本地原值的 JSON 串
 * (旧导出把值 JSON.parse 过,这里 JSON.stringify 回去,与 localStorage 原文等价);
 * 粘贴材料值须是非空字符串;空后缀的键跳过。
 */
export function mapLegacyPbSections(data: Record<string, unknown>, now: Date): InterviewsBackup {
  const stories = new Map<string, StarStoryBackup>();
  const rawStories = data['starStories'];
  if (Array.isArray(rawStories)) {
    for (const item of rawStories) {
      if (!isRecord(item)) continue;
      const clientId = str(item['id']);
      if (!clientId) continue;
      stories.set(clientId, {
        id: null,
        clientId,
        title: str(item['title']).trim() || UNTITLED_STORY,
        situation: strOrNull(item['situation']),
        task: strOrNull(item['task']),
        action: strOrNull(item['action']),
        result: strOrNull(item['result']),
        tags: strOrNull(item['tags']),
      });
    }
  }

  const debriefs: LegacyDebriefBackup[] = [];
  const rawDebriefs = data['debriefs'];
  if (isRecord(rawDebriefs)) {
    for (const [key, value] of Object.entries(rawDebriefs)) {
      if (!key.startsWith('pb.debrief.')) continue;
      const entryKey = key.slice('pb.debrief.'.length);
      if (!entryKey || value === null || value === undefined) continue;
      debriefs.push({ id: null, entryKey, payloadJson: JSON.stringify(value) });
    }
  }

  const pasted: LegacyPastedBackup[] = [];
  const rawPasted = data['pastedMaterial'];
  if (isRecord(rawPasted)) {
    for (const [key, value] of Object.entries(rawPasted)) {
      if (!key.startsWith('pb-pasted-')) continue;
      const entryKey = key.slice('pb-pasted-'.length);
      if (!entryKey || typeof value !== 'string' || value === '') continue;
      pasted.push({ id: null, entryKey, content: value });
    }
  }

  return {
    formatVersion: 1,
    exportedAt: now.toISOString(),
    starStories: [...stories.values()],
    legacyDebriefs: debriefs,
    legacyPasted: pasted,
  };
}

/** 恢复体是否一条都没有(旧文件没有 pb.* 数据时不必调用恢复端点)。 */
export function isEmptyInterviewsBackup(b: InterviewsBackup): boolean {
  return b.starStories.length === 0 && b.legacyDebriefs.length === 0 && b.legacyPasted.length === 0;
}

/**
 * 解析备份文件内容(已 JSON.parse 的值)为恢复计划。
 * 新格式:format 标记 + version 2 + jobs/interviews 两段对象;版本更高 → unsupportedVersion。
 * 旧格式:无 format 标记、带 starStories/debriefs/pastedMaterial 任一段 → pb.* 映射。
 * 其余 → invalid(不猜)。
 */
export function parseBackupFile(data: unknown, now: Date): ParseBackupResult {
  if (!isRecord(data)) return { ok: false, reason: 'invalid' };
  if (data['format'] === BACKUP_FORMAT) {
    const version = data['version'];
    if (typeof version !== 'number') return { ok: false, reason: 'invalid' };
    if (version > BACKUP_VERSION) return { ok: false, reason: 'unsupportedVersion' };
    const jobs = isRecord(data['jobs']) ? (data['jobs'] as unknown as JobsBackup) : null;
    const interviews = isRecord(data['interviews']) ? (data['interviews'] as unknown as InterviewsBackup) : null;
    if (!jobs && !interviews) return { ok: false, reason: 'invalid' };
    return { ok: true, plan: { kind: 'current', jobs, interviews } };
  }
  const hasLegacy = 'starStories' in data || 'debriefs' in data || 'pastedMaterial' in data;
  if (!hasLegacy) return { ok: false, reason: 'invalid' };
  const interviews = mapLegacyPbSections(data, now);
  return {
    ok: true,
    plan: { kind: 'legacy', jobs: null, interviews: isEmptyInterviewsBackup(interviews) ? null : interviews },
  };
}
