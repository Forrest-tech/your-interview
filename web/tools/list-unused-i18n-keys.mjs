#!/usr/bin/env node
/**
 * i18n 死键扫描(S18 清理用)。
 *
 * 逐个检查 src/app/core/i18n/i18n.service.ts 的 DICT 词条,判断 web/src 里是否还有引用:
 *  - 字面量引用:'key' / "key" / `key` 出现在 web/src 任意文件(DICT 定义本身不计)→ 已用。
 *  - 动态引用:某个前缀(以 . 结尾)被拼接/模板使用,例如 'nav.' + x 或 `nav.${x}`
 *    → 归为 possibly-dynamic,保留并列出,不自动删除。
 *  - 其余 → unused(只有这些才会被 --remove 删除)。
 *
 * 用法(必须在 web/ 目录下):
 *   node tools/list-unused-i18n-keys.mjs            # 仅列出
 *   node tools/list-unused-i18n-keys.mjs --remove   # 删除 unused 词条(整块 { ... } 行)
 */
import fs from 'fs';
import path from 'path';

const ROOT = process.cwd();
const SRC = path.join(ROOT, 'src');
const DICT_FILE = path.join(SRC, 'app/core/i18n/i18n.service.ts');
const REMOVE = process.argv.includes('--remove');

function walk(dir, acc = []) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) walk(p, acc);
    else if (/\.(ts|html|mjs|js|json)$/.test(e.name)) acc.push(p);
  }
  return acc;
}

const dictSrc = fs.readFileSync(DICT_FILE, 'utf8');
const lines = dictSrc.split('\n');

// DICT 起止行(const DICT ... 直到顶层 "};")
const start = lines.findIndex((l) => /^const DICT\b/.test(l));
let end = -1;
for (let i = start + 1; i < lines.length; i++) {
  if (/^};\s*$/.test(lines[i])) { end = i; break; }
}
if (start < 0 || end < 0) throw new Error('找不到 DICT 区块');

// 词条头:行首 'key': {
const entries = [];
for (let i = start + 1; i < end; i++) {
  const m = lines[i].match(/^\s*'([^'\n]+)':\s*\{/);
  if (m) entries.push({ key: m[1], line: i });
}

// 参与引用扫描的文本:web/src 全部文件,但 DICT 区块本身剔除
const files = walk(SRC);
const corpus = files.map((f) => {
  let text = fs.readFileSync(f, 'utf8');
  if (f === DICT_FILE) {
    text = lines.filter((_, i) => i < start || i > end).join('\n');
  }
  return { f, text };
});

const esc = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

const literalCache = new Map();
function isLiteralUsed(key) {
  const re = new RegExp(`(['"\`])${esc(key)}\\1`);
  return corpus.some(({ text }) => re.test(text));
}

function isDynamicPrefix(key) {
  // 检查所有以 '.' 结尾的前缀
  const prefixes = [];
  for (let i = 0; i < key.length; i++) if (key[i] === '.') prefixes.push(key.slice(0, i + 1));
  for (const p of prefixes) {
    const concat = new RegExp(`(['"\`])${esc(p)}(\\$\\{|['"\`]\\s*\\+)`);
    const tpl = new RegExp(`\`${esc(p)}\\$\\{`);
    if (corpus.some(({ text }) => concat.test(text) || tpl.test(text))) return p;
  }
  return null;
}

const used = [];
const dynamic = [];
const unused = [];
for (const { key } of entries) {
  if (isLiteralUsed(key)) used.push(key);
  else {
    const p = isDynamicPrefix(key);
    if (p) dynamic.push({ key, prefix: p });
    else unused.push(key);
  }
}

// 报告:非字面量的 t(...) 调用数量,供人工判断风险
let nonLiteralCalls = 0;
for (const { text } of corpus) {
  nonLiteralCalls += (text.match(/\.t[nf]?\(\s*[^'"\`\s)]/g) || []).length;
}

console.log(`词条总数: ${entries.length}`);
console.log(`已用(字面量): ${used.length}`);
console.log(`possibly-dynamic(保留): ${dynamic.length}`);
for (const d of dynamic) console.log(`  DYN ${d.key}  (前缀 ${d.prefix})`);
console.log(`unused: ${unused.length}`);
for (const k of unused) console.log(`  UNUSED ${k}`);
console.log(`非字面量 t(...) 调用点: ${nonLiteralCalls}(存在时需人工复核动态 key)`);

if (REMOVE && unused.length) {
  const unusedSet = new Set(unused);
  const drop = new Set();
  for (const e of entries) {
    if (!unusedSet.has(e.key)) continue;
    // 从头行开始数大括号直到配平
    let depth = 0;
    let j = e.line;
    for (; j <= end; j++) {
      for (const ch of lines[j]) {
        if (ch === '{') depth++;
        else if (ch === '}') depth--;
      }
      if (depth === 0) break;
    }
    for (let k = e.line; k <= j; k++) drop.add(k);
  }
  const out = lines.filter((_, i) => !drop.has(i));
  fs.writeFileSync(DICT_FILE, out.join('\n'));
  console.log(`已删除 ${unused.length} 个词条,共 ${drop.size} 行。`);
}
