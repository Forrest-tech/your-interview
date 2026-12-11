import { describe, expect, it } from '@jest/globals';
import {
  BACKUP_FORMAT,
  BACKUP_VERSION,
  InterviewsBackup,
  JobsBackup,
  UNTITLED_STORY,
  backupFileName,
  buildBackupFile,
  mapLegacyPbSections,
  parseBackupFile,
} from './tracker-backup.helpers';

/** S30(part A):备份文件组装 / 解析,以及旧格式 pb.* 段到 Interviews 恢复体的映射。 */
const NOW = new Date(Date.UTC(2026, 11, 11, 9, 30, 0));

const jobs: JobsBackup = {
  formatVersion: 1, exportedAt: '2026-12-11T09:00:00Z', companies: [{ id: 'c1' }], applications: [{ id: 'a1' }],
  favorites: [], questions: [], answerTemplates: [], communications: [], preferences: null,
};
const interviews: InterviewsBackup = {
  formatVersion: 1, exportedAt: '2026-12-11T09:00:00Z',
  starStories: [{ id: 's-guid', clientId: 's1', title: 'T', situation: null, task: null, action: null, result: null, tags: null }],
  legacyDebriefs: [], legacyPasted: [],
};

/** localStorage 时代 tracker 导出的文件形状(tracker.component.ts 旧 exportBackup)。 */
const legacyFile = {
  exportedAt: '2026-10-01T00:00:00.000Z',
  version: 1,
  applications: [{ id: 'app-1', role: 'Dev' }],
  knowledge: [{ id: 'k1' }],
  starStories: [
    { id: 's100', title: 'Led migration', situation: 'S', task: 'T', action: 'A', result: 'R 30%', tags: 'lead' },
    { id: 's200', title: '   ', situation: 'only situation' },
    { id: 's100', title: 'Led migration v2', situation: 'S2', task: 'T', action: 'A', result: 'R 40%', tags: '' },
    { title: 'no id' },
    'junk',
    null,
  ],
  debriefs: {
    'pb.debrief.0f8fad5b-d9cb-469f-a165-70867728950e': { mood: 'ok', notes: 'went well' },
    'pb.debrief.orphan-key': ['a', 1],
    'pb.debrief.': { skipped: true },
    'pb.debrief.null-value': null,
    'other.key': { skipped: true },
  },
  pastedMaterial: {
    'pb-pasted-orphan': '# Prep notes',
    'pb-pasted-empty': '',
    'pb-pasted-': 'no suffix',
    'pb-pasted-number': 42,
  },
};

describe('buildBackupFile / backupFileName', () => {
  it('两个后端段原样装入,带格式标记与版本', () => {
    const f = buildBackupFile(jobs, interviews, NOW);
    expect(f).toEqual({ format: BACKUP_FORMAT, version: BACKUP_VERSION, exportedAt: NOW.toISOString(), jobs, interviews });
    expect(backupFileName(NOW)).toBe('your-interview-backup-2026-12-11.json');
  });

  it('导出文件经 JSON 往返后解析为 current 计划,两段原样回传', () => {
    const roundTrip = JSON.parse(JSON.stringify(buildBackupFile(jobs, interviews, NOW)));
    const r = parseBackupFile(roundTrip, NOW);
    expect(r).toEqual({ ok: true, plan: { kind: 'current', jobs, interviews } });
  });
});

describe('parseBackupFile: 格式识别', () => {
  it('更高版本的新格式 → unsupportedVersion(不猜字段)', () => {
    expect(parseBackupFile({ format: BACKUP_FORMAT, version: 3, jobs, interviews }, NOW))
      .toEqual({ ok: false, reason: 'unsupportedVersion' });
  });

  it('新格式缺两段 / 版本非数字 → invalid', () => {
    expect(parseBackupFile({ format: BACKUP_FORMAT, version: 2 }, NOW)).toEqual({ ok: false, reason: 'invalid' });
    expect(parseBackupFile({ format: BACKUP_FORMAT, version: '2', jobs }, NOW)).toEqual({ ok: false, reason: 'invalid' });
  });

  it('只有一段的新格式只恢复那一段', () => {
    const r = parseBackupFile({ format: BACKUP_FORMAT, version: 2, jobs }, NOW);
    expect(r).toEqual({ ok: true, plan: { kind: 'current', jobs, interviews: null } });
  });

  it('非对象 / 无任何可识别段 → invalid', () => {
    for (const bad of [null, 42, 'x', [], {}, { applications: [] }]) {
      expect(parseBackupFile(bad, NOW)).toEqual({ ok: false, reason: 'invalid' });
    }
  });

  it('旧格式文件 → legacy 计划,只走 Interviews 恢复(applications/knowledge 不恢复,同旧行为)', () => {
    const r = parseBackupFile(legacyFile, NOW);
    expect(r.ok).toBe(true);
    if (!r.ok) return;
    expect(r.plan.kind).toBe('legacy');
    expect(r.plan.jobs).toBeNull();
    expect(r.plan.interviews?.starStories.map(s => s.clientId)).toEqual(['s100', 's200']);
  });

  it('旧格式但 pb.* 段全空 → interviews 为 null(不调恢复端点)', () => {
    const r = parseBackupFile({ version: 1, starStories: [], debriefs: {}, pastedMaterial: {} }, NOW);
    expect(r).toEqual({ ok: true, plan: { kind: 'legacy', jobs: null, interviews: null } });
  });
});

describe('mapLegacyPbSections: 旧 pb.* 段 → Interviews 恢复体', () => {
  const mapped = mapLegacyPbSections(legacyFile as unknown as Record<string, unknown>, NOW);

  it('故事:无后端 id,clientId = 本地 id;同 id 取最后一版;无 id/非对象跳过;空串字段收敛为 null', () => {
    expect(mapped.formatVersion).toBe(1);
    expect(mapped.starStories).toEqual([
      { id: null, clientId: 's100', title: 'Led migration v2', situation: 'S2', task: 'T', action: 'A', result: 'R 40%', tags: null },
      { id: null, clientId: 's200', title: UNTITLED_STORY, situation: 'only situation', task: null, action: null, result: null, tags: null },
    ]);
  });

  it('复盘:后缀为归档键(孤儿键保留),值 JSON 串回原文;空后缀/空值/非 pb 键跳过', () => {
    expect(mapped.legacyDebriefs).toEqual([
      { id: null, entryKey: '0f8fad5b-d9cb-469f-a165-70867728950e', payloadJson: '{"mood":"ok","notes":"went well"}' },
      { id: null, entryKey: 'orphan-key', payloadJson: '["a",1]' },
    ]);
  });

  it('粘贴材料:值须为非空字符串,原文逐字', () => {
    expect(mapped.legacyPasted).toEqual([{ id: null, entryKey: 'orphan', content: '# Prep notes' }]);
  });

  it('段缺失或类型不对时给空数组,不抛错', () => {
    const empty = mapLegacyPbSections({ starStories: 'x', debriefs: [], pastedMaterial: null }, NOW);
    expect(empty.starStories).toEqual([]);
    expect(empty.legacyDebriefs).toEqual([]);
    expect(empty.legacyPasted).toEqual([]);
  });
});
