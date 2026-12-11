/**
 * S06:忘记密码 / 重置密码的纯函数(可单测)。
 * 规则与后端 PasswordPolicy 保持一致:至少 12 位,含大写、小写、数字与特殊字符。
 */

export interface PasswordRuleStatus {
  minLength: boolean;
  upper: boolean;
  lower: boolean;
  digit: boolean;
  special: boolean;
}

export function passwordRuleStatus(password: string | null | undefined): PasswordRuleStatus {
  const p = password ?? '';
  return {
    minLength: p.length >= 12,
    upper: /[A-Z]/.test(p),
    lower: /[a-z]/.test(p),
    digit: /[0-9]/.test(p),
    special: /[^a-zA-Z0-9]/.test(p)
  };
}

export function isPasswordPolicyMet(password: string | null | undefined): boolean {
  const s = passwordRuleStatus(password);
  return s.minLength && s.upper && s.lower && s.digit && s.special;
}

/** 重置接口的错误归类:410 过期;400 无效或已用;其余为通用失败。 */
export type ResetErrorKind = 'expired' | 'invalid' | 'unknown';

export function resetErrorKind(status: number | undefined | null): ResetErrorKind {
  if (status === 410) return 'expired';
  if (status === 400) return 'invalid';
  return 'unknown';
}
