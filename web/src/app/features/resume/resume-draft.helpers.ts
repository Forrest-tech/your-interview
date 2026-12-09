/**
 * S17：简历"服务端优先"的纯函数。
 * 服务端是唯一真源；localStorage 只保存**未保存的草稿**，仅用于恢复，并以横幅让用户决定。
 */

/** 未保存草稿的 localStorage 键。 */
export const RESUME_DRAFT_KEY = 'yi-my-resume-draft';
/** 旧版键：只读一次作为草稿候选，随后删除（迁移）。 */
export const RESUME_LEGACY_KEY = 'yi-my-resume';

export interface ResumeDraft {
  text: string;
  /** 开始编辑时服务端的 rowVersion；与当前服务端不一致说明服务端已变。 */
  basedOnVersion: number | null;
  savedAt: string;
}

export interface ServerResume {
  text: string | null;
  rowVersion: number | null;
}

export type InitialReason =
  | 'no-draft'
  | 'same-version-same-text'
  | 'stale-draft'
  | 'newer-server'
  | 'legacy-key';

export interface InitialState {
  /** 编辑框始终显示服务端文本（无则空串）。 */
  editorText: string;
  /** 非 null 时展示"有未保存草稿"横幅，可恢复或丢弃。 */
  restoreDraft: ResumeDraft | null;
  /** 服务端当前 rowVersion，用于下一次保存的乐观并发令牌。 */
  rowVersion: number | null;
  reason: InitialReason;
}

/**
 * 决定首次载入的状态。
 * - 草稿与服务端文本相同：没有需要恢复的内容，不出横幅。
 * - 草稿文本不同：出横幅。版本不一致记为 newer-server（服务端已被改过），版本一致记为 stale-draft（本地未保存的修改）。
 * - 只有旧版键：当作草稿候选（legacy-key），出横幅。
 */
export function decideInitialState(
  server: ServerResume,
  draft: ResumeDraft | null,
  legacyText: string | null,
): InitialState {
  const serverText = server.text?.trim() ? server.text : '';
  const rowVersion = server.rowVersion ?? null;
  const base = { editorText: serverText, rowVersion };

  if (draft && draft.text === serverText) {
    return { ...base, restoreDraft: null, reason: 'same-version-same-text' };
  }
  if (draft) {
    const newer = draft.basedOnVersion !== null && rowVersion !== null && draft.basedOnVersion !== rowVersion;
    return { ...base, restoreDraft: draft, reason: newer ? 'newer-server' : 'stale-draft' };
  }
  if (legacyText && legacyText.trim() && legacyText !== serverText) {
    const candidate: ResumeDraft = { text: legacyText, basedOnVersion: null, savedAt: '' };
    return { ...base, restoreDraft: candidate, reason: 'legacy-key' };
  }
  return { ...base, restoreDraft: null, reason: 'no-draft' };
}
