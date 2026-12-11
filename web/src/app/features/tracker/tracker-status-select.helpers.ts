import { ApplicationStatus } from '../../core/models/api.models';
import { DRAWER_STATUS_OPTIONS } from './tracker-form.helpers';

/**
 * Tracker 抽屉「Application Status」下拉的选项:全部状态(与 #77 的 DRAWER_STATUS_OPTIONS 一致,
 * 含 Rejected)。时间线仍只画 5 阶段;下拉必须能选 Rejected,否则存量 Rejected 会显示为空白。
 */
export const DRAWER_STATUS_SELECT_OPTIONS: readonly ApplicationStatus[] = DRAWER_STATUS_OPTIONS;

/**
 * 个别状态的标签 key 覆盖。Rejected 与 Playbook 轮次卡的 Rejected 操作同一 key
 * (pb.v2.recordResult.rejected:zh 未通过 / en Rejected / fr Refusé),其余沿用 status.* 。
 */
export const DRAWER_STATUS_LABEL_KEYS: Partial<Record<ApplicationStatus, string>> = {
  Rejected: 'pb.v2.recordResult.rejected',
};

export interface DrawerStatusSelectOption {
  value: ApplicationStatus;
  /** 为空时调用方用 statusLabel(value)。 */
  labelKey: string | null;
  selected: boolean;
}

/** 下拉视图:按 stored 状态标记 selected,stored 为 Rejected 时 Rejected 项被选中。 */
export function drawerStatusSelectView(stored: string): DrawerStatusSelectOption[] {
  return DRAWER_STATUS_SELECT_OPTIONS.map(value => ({
    value,
    labelKey: DRAWER_STATUS_LABEL_KEYS[value] ?? null,
    selected: value === stored,
  }));
}
