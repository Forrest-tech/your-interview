import { describe, expect, it } from '@jest/globals';
import {
  DRAWER_STATUS_LABEL_KEYS,
  DRAWER_STATUS_SELECT_OPTIONS,
  drawerStatusSelectView,
} from './tracker-status-select.helpers';

/** S12 后续:Tracker 抽屉状态下拉须提供 Rejected,且存量 Rejected 加载后被选中。 */
describe('drawerStatusSelectView (S12 follow-up)', () => {
  it('offers Rejected as an option', () => {
    expect(DRAWER_STATUS_SELECT_OPTIONS).toContain('Rejected');
    const values = drawerStatusSelectView('Applied').map(o => o.value);
    expect(values).toContain('Rejected');
  });

  it('uses the Playbook round card key for the Rejected label', () => {
    expect(DRAWER_STATUS_LABEL_KEYS.Rejected).toBe('pb.v2.recordResult.rejected');
    const rejected = drawerStatusSelectView('Applied').find(o => o.value === 'Rejected');
    expect(rejected?.labelKey).toBe('pb.v2.recordResult.rejected');
  });

  it('selects Rejected when the stored status is Rejected', () => {
    const view = drawerStatusSelectView('Rejected');
    const selected = view.filter(o => o.selected);
    expect(selected).toHaveLength(1);
    expect(selected[0]?.value).toBe('Rejected');
  });

  it('leaves other options unselected and off the Rejected label key', () => {
    const view = drawerStatusSelectView('Rejected');
    expect(view.find(o => o.value === 'Applied')?.selected).toBe(false);
    expect(view.find(o => o.value === 'Applied')?.labelKey).toBeNull();
  });
});
