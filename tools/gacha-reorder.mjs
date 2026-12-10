// 给招募记录补「同一时刻的先后」（seq）：captures/account/gacha-log.json 里每日免费招募那种批次（同一时刻、每个卡池各 1 抽），
// 按一键日常日志 captures/account/daily.log 里那一次「领之前——共 N 次免费招募：服装#41(…)剩1次、…」的发送顺序写 seq（越小越早）。
// 为什么要补：服务器把一次免费招募记成同一时刻、给回来的先后是乱的，而保底计数是同类卡池共用的，
// 先后排错，「隔了几抽出彩」「已垫几抽」就跟着错（终端 bd2-gacha.js orderLogs 优先用 seq）。助手 0.0.3 起新记录自己会写，这个工具补旧的。
// 用法：node tools/gacha-reorder.mjs [--dry] [--file 路径] [--log 路径]
//   --dry  只报告能补几批、补完和游戏保底计数对不对得上，不写文件
// 写之前把原文件备份到 captures/backup/gacha-log-<时间>.json；已经有 seq 的批次不动。
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const args = process.argv.slice(2);
const opt = name => { const i = args.indexOf(name); return i >= 0 ? args[i + 1] : null; };
const dry = args.includes('--dry');
const FILE = path.resolve(opt('--file') ?? path.join(ROOT, 'captures', 'account', 'gacha-log.json'));
const LOG = path.resolve(opt('--log') ?? path.join(ROOT, 'captures', 'account', 'daily.log'));
const G = require(path.join(ROOT, 'bd2-gacha.js'));

if (!fs.existsSync(FILE)) { console.log(`没有招募记录文件：${FILE}`); process.exit(0); }
const raw = fs.readFileSync(FILE, 'utf8');
const data = JSON.parse(raw);
if (data.kind !== 'gacha-log' || !Array.isArray(data.logs)) { console.error('文件不是招募记录（kind 不是 gacha-log）'); process.exit(1); }

// 日志里的每次免费招募：时间（本机时间，没有年份）+ 发送顺序
const sends = [];
if (fs.existsSync(LOG)) {
  const years = [...new Set(data.logs.map(l => new Date(G.toMs(l.t)).getFullYear()))];
  for (const line of fs.readFileSync(LOG, 'utf8').split(/\r?\n/)) {
    const m = line.match(/^(\d\d)-(\d\d) (\d\d):(\d\d):(\d\d) [^：]*：领之前——共 \d+ 次免费招募：(.*)$/);
    if (!m) continue;
    const order = [];
    for (const part of m[6].split('、')) {
      const g = part.match(/#(\d+)\(GachaId=\d+\)剩(\d+)次/);
      if (g) for (let i = 0; i < Number(g[2]); i++) order.push(Number(g[1]));
    }
    for (const y of years) sends.push({ ms: new Date(y, Number(m[1]) - 1, Number(m[2]), Number(m[3]), Number(m[4]), Number(m[5])).getTime(), order, text: `${m[1]}-${m[2]} ${m[3]}:${m[4]}:${m[5]}` });
  }
} else console.log(`没有一键日常日志：${LOG}（只报告，不补）`);

// 记录按时刻分批
const batches = new Map();
for (const l of data.logs) { const k = G.toMs(l.t); if (!batches.has(k)) batches.set(k, []); batches.get(k).push(l); }
let filled = 0, had = 0, noLog = [], mismatch = [];
for (const [ms, list] of [...batches].sort((a, b) => a[0] - b[0])) {
  if (list.length < 2 || !list.every(l => l.buy === 0)) continue;
  if (list.every(l => Number.isInteger(l.seq))) { had++; continue; }
  // 日志写「领之前」的时刻比服务器记录早 1～3 秒；60 秒内、卡池一一对上才算同一次
  const send = sends.filter(s => Math.abs(s.ms - ms) <= 60e3).sort((a, b) => Math.abs(a.ms - ms) - Math.abs(b.ms - ms))
    .find(s => s.order.length === list.length && [...s.order].sort().join() === list.map(l => l.group).sort().join());
  const when = new Date(ms).toLocaleString('zh-CN', { hour12: false });
  if (!send) { (sends.some(s => Math.abs(s.ms - ms) <= 60e3) ? mismatch : noLog).push(`${when}（${list.length} 条）`); continue; }
  const used = new Set();
  for (const l of list) {
    const i = send.order.findIndex((g, j) => g === l.group && !used.has(j));
    used.add(i);
    l.seq = i;
  }
  filled++;
}

// 补完核对：按先后数出来的已垫和游戏自己的保底计数对不对得上
const a = G.analyze(data);
const check = ['costume', 'equip'].map(k => {
  const c = a.chains[k];
  if (!c?.pity) return null;
  return `${k === 'costume' ? '服装' : '装备'}：记录数出来已垫 ${c.timeline.pending} 抽，游戏保底计数 ${c.pity.now}${c.timeline.pending === c.pity.now ? ' ✓' : ' ✗'}`;
}).filter(Boolean);

console.log(`免费招募批次：这次补上 ${filled} 批，原来就有先后 ${had} 批${noLog.length ? `；日志里找不到 ${noLog.length} 批：${noLog.join('、')}` : ''}${mismatch.length ? `；日志时间对得上但卡池对不上 ${mismatch.length} 批：${mismatch.join('、')}` : ''}`);
console.log(`排序：确切 ${a.order.exact} 批、按卡池列表推 ${a.order.inferred} 批、推不出 ${a.order.unsure} 批`);
for (const line of check) console.log(line);
if (dry || !filled) { console.log(dry ? '（--dry：没有写文件）' : '没有要补的，文件没动'); process.exit(0); }

const stamp = new Date().toISOString().replace(/[-:]/g, '').replace('T', '-').slice(0, 15);
const backup = path.join(ROOT, 'captures', 'backup', `gacha-log-${stamp}.json`);
fs.mkdirSync(path.dirname(backup), { recursive: true });
fs.writeFileSync(backup, raw);
// 游戏里的助手也在写这个文件：读完到现在它要是改过，就不覆盖
if (fs.readFileSync(FILE, 'utf8') !== raw) { console.error('写之前文件被助手更新了：没有覆盖，请再跑一次'); process.exit(1); }
const tmp = `${FILE}.tmp-${process.pid}`;
fs.writeFileSync(tmp, JSON.stringify(data));
fs.renameSync(tmp, FILE);
console.log(`已写回 ${path.relative(ROOT, FILE)}；原文件备份在 ${path.relative(ROOT, backup)}`);
