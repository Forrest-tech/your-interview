/**
 * S22:漏斗转化率的纯函数(无 Angular 依赖,便于 Jest 直测)。
 */

/**
 * 转化率 = 分子 / 分母 × 100,保留 1 位小数。
 * 分母为 0 / 缺失 / 非有限数 → null。绝不返回 0:0 会被读成"转化率为零",
 * 而实际是"上一阶段无人到达,无从计算"。
 */
export function conversionPercent(
  numerator: number | null | undefined,
  denominator: number | null | undefined
): number | null {
  if (numerator == null || denominator == null) return null;
  if (!Number.isFinite(numerator) || !Number.isFinite(denominator)) return null;
  if (denominator <= 0) return null;
  return Math.round((numerator / denominator) * 1000) / 10;
}

/** 展示用:null 显示为破折号,否则保留 1 位小数并加百分号。 */
export function formatPercent(value: number | null | undefined): string {
  if (value == null || !Number.isFinite(value)) return '—';
  return `${value.toFixed(1)}%`;
}
