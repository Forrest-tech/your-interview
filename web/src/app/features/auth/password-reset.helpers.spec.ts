import { describe, expect, it } from '@jest/globals';
import { isPasswordPolicyMet, passwordRuleStatus, resetErrorKind } from './password-reset.helpers';

describe('password-reset.helpers', () => {
  describe('passwordRuleStatus', () => {
    it('reports each rule independently', () => {
      expect(passwordRuleStatus('Abc1!')).toEqual({
        minLength: false, upper: true, lower: true, digit: true, special: true
      });
      expect(passwordRuleStatus('Abcdefghijk1!x')).toEqual({
        minLength: true, upper: true, lower: true, digit: true, special: true
      });
    });

    it('treats null and undefined as empty', () => {
      expect(passwordRuleStatus(null)).toEqual({
        minLength: false, upper: false, lower: false, digit: false, special: false
      });
      expect(passwordRuleStatus(undefined).minLength).toBe(false);
    });

    it('counts exactly 12 characters as long enough (boundary)', () => {
      expect(passwordRuleStatus('Abcdefghij1!').minLength).toBe(true);
      expect(passwordRuleStatus('Abcdefghij1').minLength).toBe(false);
    });

    it('treats any non-alphanumeric character as special', () => {
      expect(passwordRuleStatus('Abcdefghij1 ').special).toBe(true);
      expect(passwordRuleStatus('Abcdefghij1_').special).toBe(true);
      expect(passwordRuleStatus('Abcdefghij12').special).toBe(false);
    });
  });

  describe('isPasswordPolicyMet', () => {
    it('requires all five rules', () => {
      expect(isPasswordPolicyMet('Passw0rd-S06-test')).toBe(true);
      expect(isPasswordPolicyMet('passw0rd-s06-test')).toBe(false); // lacks one rule
      expect(isPasswordPolicyMet('Passw0rd-S0')).toBe(false); // 11 chars, lacks length
      expect(isPasswordPolicyMet('Password-Sixteen')).toBe(false); // lacks one rule
      expect(isPasswordPolicyMet('Passw0rdSixteenX')).toBe(false); // lacks one rule
    });
  });

  describe('resetErrorKind', () => {
    it('maps 410 to expired and 400 to invalid', () => {
      expect(resetErrorKind(410)).toBe('expired');
      expect(resetErrorKind(400)).toBe('invalid');
    });

    it('falls back to unknown for anything else', () => {
      expect(resetErrorKind(500)).toBe('unknown');
      expect(resetErrorKind(undefined)).toBe('unknown');
      expect(resetErrorKind(null)).toBe('unknown');
    });
  });
});
