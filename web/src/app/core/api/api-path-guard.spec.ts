/**
 * S28 守卫:后端 API 路径只许写在 `core/api/`。
 *
 * 为什么:ARC-11 已把组件收敛到 typed 服务层,但没有机器约束,新代码又会把
 * `'/api/...'` 字符串写回组件。本测试用 TypeScript AST 扫描 src/app(排除 *.spec.ts),
 * 找出所有非 import 语句中、含 `/api/` 的字符串字面量,在 `core/api/` 之外一律判违规。
 *
 * 白名单:仅列出 S28 之前已存在、尚未迁入 core/api 的历史点(逐文件计数)。
 * 每个白名单文件的计数只减不增:迁走一处就把数字调小,新增一处立即失败。
 */
import { existsSync, readdirSync, readFileSync, statSync } from 'fs';
import { join, relative, sep } from 'path';
import { describe, expect, it } from '@jest/globals';
import * as ts from 'typescript';

const APP_ROOT = join(__dirname, '..', '..'); // src/app
const CORE_API = __dirname;                   // src/app/core/api

/** 历史遗留点(路径相对 src/app,值为允许的字面量个数)。 */
const LEGACY_ALLOWED: Record<string, number> = {
  // 认证链路(S01/S07 所属,未纳入 S28 的域客户端范围)。
  'core/auth/auth.service.ts': 8,
  'core/interceptors/auth.interceptor.ts': 4,
  // 邮件 HTML 预览的内联资源前缀(非 HTTP 客户端调用,随 mail-html 组件另行收敛)。
  'features/playbook/redesign/round/mail-html.component.ts': 1,
  'features/playbook/redesign/round/mail-html.sanitize.ts': 1,
};

function listSourceFiles(dir: string, out: string[] = []): string[] {
  for (const name of readdirSync(dir)) {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) {
      listSourceFiles(full, out);
    } else if (name.endsWith('.ts') && !name.endsWith('.spec.ts')) {
      out.push(full);
    }
  }
  return out;
}

/** 非 import/export 语句中含 `/api/` 的字符串字面量(模板串各段一并计)。 */
function apiLiteralCount(file: string): number {
  const text = readFileSync(file, 'utf8');
  const sf = ts.createSourceFile(file, text, ts.ScriptTarget.Latest, true);
  let count = 0;
  const visit = (node: ts.Node): void => {
    const isText =
      ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node) ||
      ts.isTemplateHead(node) || ts.isTemplateMiddle(node) || ts.isTemplateTail(node);
    if (isText) {
      const p = node.parent;
      const isModuleSpecifier =
        (p && (ts.isImportDeclaration(p) || ts.isExportDeclaration(p))) ||
        (p && ts.isExternalModuleReference(p)) ||
        (p && ts.isImportTypeNode(p)) ||
        // import('…').Type:字面量包在 LiteralTypeNode 里,其父才是 ImportTypeNode
        (p && ts.isLiteralTypeNode(p) && p.parent && ts.isImportTypeNode(p.parent)) ||
        (p && ts.isCallExpression(p) && p.expression.kind === ts.SyntaxKind.ImportKeyword);
      if (!isModuleSpecifier && (node as ts.LiteralLikeNode).text.includes('/api/')) count += 1;
    }
    ts.forEachChild(node, visit);
  };
  visit(sf);
  return count;
}

describe('S28 API path guard', () => {
  const files = listSourceFiles(APP_ROOT);

  it('旧的三个客户端文件已删除(TrackerApi / MockApiService / PlaybookV2Api)', () => {
    expect(existsSync(join(CORE_API, 'tracker-api.service.ts'))).toBe(false);
    expect(existsSync(join(CORE_API, 'mock-api.service.ts'))).toBe(false);
    expect(existsSync(join(APP_ROOT, 'features/playbook/redesign/playbook-v2.api.ts'))).toBe(false);
  });

  it('core/api 之外不新增 /api/ 路径字面量(历史遗留点只减不增)', () => {
    const actual: Record<string, number> = {};
    for (const f of files) {
      const rel = relative(APP_ROOT, f).split(sep).join('/');
      if (rel.startsWith('core/api/')) continue;
      const n = apiLiteralCount(f);
      if (n > 0) actual[rel] = n;
    }
    expect(actual).toEqual(LEGACY_ALLOWED);
  });
});
