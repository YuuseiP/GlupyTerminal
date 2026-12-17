// 后台脚本的输出怎么报给玩家：guide-sync.mjs 报子脚本、selftest 自测都用这里；tools/app/LocalServer.cs 的 ScriptLastLine / OutputTail 是同一套规则（改一处两处一起改）。
// 背景（12-17，社区评论 #34）：node 崩溃时最后一行总是「Node.js v26.15.0」，只取最后一行就只剩版本号。
//   能认出的报错行：XxxError: …、XxxException: …（DOMException [TimeoutError]: …）、方括号包着的 [TypeError: fetch failed]、
//   联网失败的 [cause]: …、UnhandledPromiseRejection: …、FATAL ERROR: …（内存不够）；取最后一个。
//   都认不出（throw 一个字符串、空信息的 Error）时，取 node 标 ^ 那行后面第一段不是调用栈的文字。
//   「Node.js v…」这一行永远不返回。

// 三条正则的原文和 LocalServer.cs 的 NodeVersionLine / ScriptErrorLine / ScriptStackLine 逐字相同（selftest「脚本报错」核对）
const VERSION = /^Node\.js v\d/;
const ERROR = /^(\[cause\]: )?\[?([A-Za-z0-9_]*(Error|Exception)\b[^:]*|UnhandledPromiseRejection|FATAL ERROR): \S/;
const STACK = /^(at |\.\.\. \d+ lines? matching|\(Use `node --trace|\d+: [0-9A-Fa-f]{8,} |\{$|\}$|\]$|[A-Za-z0-9_\[\]]+: [\[{]$)/;
export const PATTERNS = { VERSION, ERROR, STACK };

const clean = line => line
  .replace(/^\[cause\]: /, '')
  .replace(/^\[(.*?)\]( \{)?$/, '$1')
  .replace(/ \{$/, '')
  .replace(/^Error: /, '')
  .trim();

// text = 合并后的 stdout + stderr，exitCode = 退出码；返回给状态栏的一句话
export function crashLine(text, exitCode = 1) {
  const lines = String(text ?? '').split(/\r?\n/).map(l => l.trim()).filter(l => l && !l.startsWith('RESULT '));
  const usable = lines.filter(l => !VERSION.test(l));
  if (exitCode === 0) return usable.at(-1) ?? '';
  const hit = usable.filter(l => ERROR.test(l)).at(-1);
  if (hit) return clean(hit);
  // node 打的「出错的源码行 + ^」后面就是报错本身
  const caret = lines.findLastIndex(l => /^\^+$/.test(l));
  if (caret >= 0) {
    const words = [];
    for (const l of lines.slice(caret + 1)) {
      if (VERSION.test(l) || STACK.test(l)) { if (words.length) break; continue; }
      words.push(l);
    }
    const said = clean(words.join(' '));
    if (said) return said;
  }
  return usable.filter(l => !STACK.test(l)).at(-1) ?? usable.at(-1) ?? `退出码 ${exitCode}，没有任何输出`;
}

// 弹窗里放的输出：太长只留末尾 max 行，前面注明省略了多少行
export function outputTail(text, max = 40) {
  const lines = String(text ?? '').replace(/\s+$/, '').split(/\r?\n/);
  if (lines.length <= max) return lines.join('\n');
  return [`（前面省略 ${lines.length - max} 行，完整输出见日志文件）`, ...lines.slice(-max)].join('\n');
}
