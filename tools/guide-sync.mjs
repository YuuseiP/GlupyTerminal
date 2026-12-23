// 打开规划器时的攻略库同步（v5 第 2 批）：exe 启动时隐藏运行，设置 / 选轴页「立即同步」也调它。
// 顺序：guide-crawl --quick（按 new_update_list 增量，差太多自动全量）→ 有变化才跑 gear-prefs → 总是重建选轴数据 guide-axes
//      → 毕业面板 data/panels.js 超过 3 天才重抓 panel-crawl；服装表 data/part*.js 同样超过 3 天才更新 outfit-crawl（新服装靠它进来）。
// 进度写 captures/guides/sync-status.json：{ state: running|done|error, startedAt, finishedAt, step, stepAt, plan, changed, steps, error, exitCode, output, log }
//   失败的步骤 steps[] 带 exitCode 和 output（子脚本合并输出的末尾 40 行）；整个同步失败时顶层 exitCode / output 取那一步的，页面弹窗显示，log 是完整日志
//   直连 GameKee 不通、改走了终端中转的域名记在 relay: { 域名: 原因 }（tools/gk-fetch.mjs），并传给后面的步骤
//   plan = 这次要跑的步骤和预计耗时 [{ label, ms }]（取上次同一步的实际耗时），选轴页「立即同步」按它画进度条
// 用法：node tools/guide-sync.mjs [--full]（--full 强制全量扫描攻略库）
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawn } from 'node:child_process';
import { parseRelayLine, relayLine } from './gk-fetch.mjs';
import { crashLine, outputTail } from './script-output.mjs';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const STATUS = path.join(ROOT, 'captures', 'guides', 'sync-status.json');
const LOG = path.join(ROOT, 'captures', 'logs', 'guide-sync.log');   // 终端把本脚本的整段输出追加到这里（LocalServer.cs SaveScriptLog）
const LOCK = path.join(ROOT, 'captures', 'guides', 'sync.lock');
const FULL = process.argv.includes('--full');
const PANEL_DAYS = 3;

fs.mkdirSync(path.dirname(STATUS), { recursive: true });
// 同一时间只跑一个：锁文件 10 分钟内有效
try {
  const st = fs.statSync(LOCK);
  if (Date.now() - st.mtimeMs < 10 * 60 * 1000) { console.log('已有同步在运行，退出'); process.exit(0); }
} catch { }
fs.writeFileSync(LOCK, String(process.pid));

// 每步预计耗时：上次同一步的实际耗时，没有就用经验值
const lastMs = {};
try { for (const s of JSON.parse(fs.readFileSync(STATUS, 'utf8')).steps ?? []) if (s.ok && s.ms > 0) lastMs[s.label] = s.ms; } catch { }
const GUESS = { 增量同步攻略库: 1500, 全量扫描攻略库: 60000, 统计攻略作者配装: 3000, 生成选轴数据: 1500, 重抓毕业面板: 30000, 更新服装表: 10000 };
const planned = label => ({ label, ms: lastMs[label] ?? GUESS[label] ?? 3000 });

const status = { state: 'running', startedAt: new Date().toISOString(), finishedAt: null, step: '', stepAt: null, plan: [], changed: [], steps: [], relay: {}, error: null, exitCode: null, output: null, log: LOG };
const save = () => { try { fs.writeFileSync(STATUS, JSON.stringify(status, null, 1)); } catch { } };
const CRAWL = FULL ? '全量扫描攻略库' : '增量同步攻略库';
const needPrefs = () => !fs.existsSync(path.join(ROOT, 'captures', 'guides', 'gear-prefs.js'));
status.plan = [CRAWL, ...(needPrefs() ? ['统计攻略作者配装'] : []), '生成选轴数据', ...(panelsAge() > PANEL_DAYS ? ['重抓毕业面板'] : []), ...(outfitsAge() > PANEL_DAYS ? ['更新服装表'] : [])].map(planned);
save();

function run(label, script, args = []) {
  // 计划外的步骤（增量同步后才知道要统计配装）插到「生成选轴数据」前面
  if (!status.plan.some(p => p.label === label)) {
    const at = status.plan.findIndex(p => p.label === '生成选轴数据');
    status.plan.splice(at < 0 ? status.plan.length : at, 0, planned(label));
  }
  status.step = label; status.stepAt = new Date().toISOString(); save();
  const began = Date.now();
  return new Promise(resolve => {
    const child = spawn(process.execPath, [path.join(ROOT, 'tools', script), ...args], { cwd: ROOT, windowsHide: true, env: { ...process.env, GLUPY_GK_RELAY: JSON.stringify(status.relay) } });
    let out = '';
    child.stdout.setEncoding('utf8'); child.stderr.setEncoding('utf8');   // 汉字可能被切在两段数据中间
    child.stdout.on('data', d => { out += d; });
    child.stderr.on('data', d => { out += d; });
    child.on('close', code => {
      const lines = out.trim().split(/\r?\n/);
      for (const hit of lines.map(parseRelayLine)) if (hit) status.relay[hit.host] = hit.reason;
      // 一句话原因：崩溃时不取「Node.js v…」那行（script-output.mjs，和 LocalServer.cs ScriptLastLine 同一规则）
      const tail = crashLine(out, code ?? 1);
      const step = { label, ok: code === 0, ms: Date.now() - began, tail };
      if (code !== 0) {
        Object.assign(step, { exitCode: code, output: outputTail(out, 40) });
        // 子脚本的输出末尾也打进本脚本的输出，终端会整段写进 guide-sync.log
        console.log(`---- ${label}失败（${script} 退出码 ${code}），它的输出末尾：\n${step.output}\n---- ${script} 输出结束`);
      }
      status.steps.push(step);
      save();
      resolve({ code, out, lines });
    });
    child.on('error', error => { status.steps.push({ label, ok: false, tail: `${script} 没能启动：${error.message}`, exitCode: null, output: error.stack ?? error.message }); save(); resolve({ code: -1, out: '', lines: [] }); });
  });
}

function panelsAge() {
  try {
    const head = fs.readFileSync(path.join(ROOT, 'data', 'panels.js'), 'utf8').slice(0, 2000);
    const m = head.match(/"fetchedAt":"(\d{4}-\d{2}-\d{2})/);
    return m ? (Date.now() - Date.parse(m[1])) / 86400000 : Infinity;
  } catch { return Infinity; }
}

function outfitsAge() {
  try {
    const m = fs.readFileSync(path.join(ROOT, 'data', 'part1.js'), 'utf8').slice(0, 400).match(/抓取于\s*(\d{4}-\d{2}-\d{2})/);
    return m ? (Date.now() - Date.parse(m[1])) / 86400000 : Infinity;
  } catch { return Infinity; }
}

try {
  const crawl = await run(CRAWL, 'guide-crawl.mjs', FULL ? [] : ['--quick']);
  if (crawl.code !== 0) throw new Error(status.steps.at(-1).tail);
  const line = crawl.lines.find(l => l.startsWith('RESULT '));
  const result = line ? JSON.parse(line.slice(7)) : { mode: '?', changed: [] };
  status.mode = result.mode;
  status.changed = result.changed ?? [];
  if (status.changed.length || needPrefs()) await run('统计攻略作者配装', 'gear-prefs.mjs');
  const axes = await run('生成选轴数据', 'guide-axes.mjs');
  if (axes.code !== 0) throw new Error(`选轴数据生成失败：${status.steps.at(-1).tail}`);
  if (panelsAge() > PANEL_DAYS) await run('重抓毕业面板', 'panel-crawl.mjs');
  if (outfitsAge() > PANEL_DAYS) await run('更新服装表', 'outfit-crawl.mjs');
  status.state = 'done';
} catch (error) {
  status.state = 'error';
  status.error = error.message;
  const failed = status.steps.filter(s => !s.ok).at(-1);
  status.exitCode = failed?.exitCode ?? null;
  status.output = failed?.output ?? (error.stack ?? null);
}
status.step = ''; status.stepAt = null;
status.finishedAt = new Date().toISOString();
save();
try { fs.unlinkSync(LOCK); } catch { }
// 终端把这里的输出整段写进 logs/guide-sync.log，最后一行显示在状态栏
for (const [host, reason] of Object.entries(status.relay)) console.log(relayLine(host, reason));
if (status.state === 'done') for (const s of status.steps) if (!s.ok) console.log(`${s.label}失败：${s.tail}`);   // 没拦住整个同步的步骤也写明原因
console.log(`同步${status.state === 'done' ? '完成' : `失败：${status.error}`}，更新 ${status.changed.length} 篇，${status.steps.map(s => `${s.label}${s.ok ? '' : '✗'}`).join(' → ')}`);
