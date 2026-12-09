// 打开规划器时的攻略库同步（v5 第 2 批）：exe 启动时隐藏运行，设置 / 选轴页「立即同步」也调它。
// 顺序：guide-crawl --quick（按 new_update_list 增量，差太多自动全量）→ 有变化才跑 gear-prefs → 总是重建选轴数据 guide-axes
//      → 毕业面板 data/panels.js 超过 3 天才重抓 panel-crawl。
// 进度写 captures/guides/sync-status.json：{ state: running|done|error, startedAt, finishedAt, step, changed, steps, error }
// 用法：node tools/guide-sync.mjs [--full]（--full 强制全量扫描攻略库）
import fs from 'node:fs';
import path from 'node:path';
import { spawn } from 'node:child_process';

const ROOT = path.resolve(path.dirname(new URL(import.meta.url).pathname.replace(/^\/(\w:)/, '$1')), '..');
const STATUS = path.join(ROOT, 'captures', 'guides', 'sync-status.json');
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

const status = { state: 'running', startedAt: new Date().toISOString(), finishedAt: null, step: '', changed: [], steps: [], error: null };
const save = () => { try { fs.writeFileSync(STATUS, JSON.stringify(status, null, 1)); } catch { } };
save();

function run(label, script, args = []) {
  status.step = label; save();
  const began = Date.now();
  return new Promise(resolve => {
    const child = spawn(process.execPath, [path.join(ROOT, 'tools', script), ...args], { cwd: ROOT, windowsHide: true });
    let out = '';
    child.stdout.on('data', d => { out += d; });
    child.stderr.on('data', d => { out += d; });
    child.on('close', code => {
      const lines = out.trim().split(/\r?\n/);
      const tail = lines.filter(l => !l.startsWith('RESULT ')).slice(-1)[0] ?? '';
      status.steps.push({ label, ok: code === 0, ms: Date.now() - began, tail: tail.slice(0, 200) });
      save();
      resolve({ code, out, lines });
    });
    child.on('error', error => { status.steps.push({ label, ok: false, tail: error.message }); save(); resolve({ code: -1, out: '', lines: [] }); });
  });
}

function panelsAge() {
  try {
    const head = fs.readFileSync(path.join(ROOT, 'data', 'panels.js'), 'utf8').slice(0, 2000);
    const m = head.match(/"fetchedAt":"(\d{4}-\d{2}-\d{2})/);
    return m ? (Date.now() - Date.parse(m[1])) / 86400000 : Infinity;
  } catch { return Infinity; }
}

try {
  const crawl = await run(FULL ? '全量扫描攻略库' : '增量同步攻略库', 'guide-crawl.mjs', FULL ? [] : ['--quick']);
  if (crawl.code !== 0) throw new Error(`攻略库同步失败：${status.steps.at(-1).tail}`);
  const line = crawl.lines.find(l => l.startsWith('RESULT '));
  const result = line ? JSON.parse(line.slice(7)) : { mode: '?', changed: [] };
  status.mode = result.mode;
  status.changed = result.changed ?? [];
  if (status.changed.length || !fs.existsSync(path.join(ROOT, 'captures', 'guides', 'gear-prefs.js'))) await run('统计攻略作者配装', 'gear-prefs.mjs');
  const axes = await run('生成选轴数据', 'guide-axes.mjs');
  if (axes.code !== 0) throw new Error(`选轴数据生成失败：${status.steps.at(-1).tail}`);
  if (panelsAge() > PANEL_DAYS) await run('重抓毕业面板', 'panel-crawl.mjs');
  status.state = 'done';
} catch (error) {
  status.state = 'error';
  status.error = error.message;
}
status.step = '';
status.finishedAt = new Date().toISOString();
save();
try { fs.unlinkSync(LOCK); } catch { }
console.log(`同步${status.state === 'done' ? '完成' : `失败：${status.error}`}，更新 ${status.changed.length} 篇，${status.steps.map(s => `${s.label}${s.ok ? '' : '✗'}`).join(' → ')}`);
