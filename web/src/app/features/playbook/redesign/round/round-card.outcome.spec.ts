import { describe, expect, it } from '@jest/globals';
import { editableRoundOutcome } from './round-card.component';

/**
 * 轮次结果下拉框回填：入库的 Rejected 必须回填为下拉框选项 value "Rejected"
 * （展示标签 "Failed"），否则下拉框为空。选项集与 round-card 模板一致。
 */
const OUTCOME_OPTIONS = ['Pending', 'Passed', 'Rejected', 'Cancelled'];

describe('round card outcome select', () => {
  it('loads a stored Rejected round with select value Rejected', () => {
    const value = editableRoundOutcome('Rejected');
    expect(value).toBe('Rejected');
    expect(OUTCOME_OPTIONS).toContain(value);
  });

  it('keeps the other stored outcomes unchanged', () => {
    for (const o of ['Pending', 'Passed', 'Cancelled']) {
      expect(editableRoundOutcome(o)).toBe(o);
    }
  });
});
