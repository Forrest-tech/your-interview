/**
 * S05:从验证链接中取出 token 参数。
 * 接受三种输入:完整 URL(http://…/verify-email?token=…)、查询串(?token=…)、裸查询(token=…)。
 * 没有 token 或 token 为空白时返回 null。片段(#…)不参与解析。
 */
export function extractVerificationToken(input: string | null | undefined): string | null {
  if (!input) return null;
  const hashAt = input.indexOf('#');
  const withoutHash = hashAt >= 0 ? input.slice(0, hashAt) : input;
  const queryAt = withoutHash.indexOf('?');
  const query = queryAt >= 0 ? withoutHash.slice(queryAt + 1) : withoutHash;
  const token = new URLSearchParams(query).get('token')?.trim();
  return token ? token : null;
}
