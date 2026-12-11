import { describe, expect, it } from '@jest/globals';
import { REMINDER_POLL_MS, shouldPollReminders } from './reminders.helpers';

/** S15:提醒轮询策略(每 5 分钟对账;标签页隐藏时跳过)。 */
describe('reminder polling policy (S15)', () => {
  it('polls every five minutes', () => {
    expect(REMINDER_POLL_MS).toBe(5 * 60 * 1000);
  });

  it('polls while the page is visible', () => {
    expect(shouldPollReminders('visible')).toBe(true);
  });

  it('skips polling while the page is hidden', () => {
    expect(shouldPollReminders('hidden')).toBe(false);
  });

  it('polls when the visibility state is unknown (non-browser context)', () => {
    expect(shouldPollReminders(undefined)).toBe(true);
  });
});
