// 后台重算「强化 / 精炼 / 分解」清单，交给游戏里的 F10 助手（和终端养成页自动同步的是同一份：captures/account/gear-ops.json）。
// 平时由页面同步（ui/app.js autoSyncGearOps）。终端窗口最小化、锁屏时页面会变慢甚至整个停住（2026-12-22 停过 3 分钟和 8 分钟，
// 「每日分解」等满 90 秒没等到清单），所以收到新快照 12 秒后页面还没同步，终端就运行这个脚本（tools/app/LocalServer.cs GearOpsFallback）。
// 计算和自查用页面那几个 bd2-*.js；写入走 /api/gear-ops，由终端再查一遍保护名单（分解不可逆）。以前没同步过清单的不替玩家开始同步。
// 用法：node tools/gear-ops-sync.mjs（要有环境变量 GLUPY_PORT）；--dry 只算不写，把清单打印成 JSON
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const require = createRequire(import.meta.url);
const at = (...p) => path.join(ROOT, ...p);
const json = file => { try { return JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, '')); } catch { return null; } };
const dry = process.argv.includes('--dry');

function snapshot() {
  let got = null;
  globalThis.BD2ReceiveSnapshot = data => { got = data; };
  new Function(fs.readFileSync(at('captures', 'account', 'latest-snapshot.js'), 'utf8'))();
  return got;
}

async function main() {
  const store = JSON.parse(json(at('captures', 'app-state.json'))?.['bd2-v5'] ?? '{}');
  if (!store.gearOpsPushed) return '还没在养成页同步过清单，不自动开始';
  globalThis.window = globalThis;
  for (const part of ['part1', 'part2', 'part3']) require(at('data', `${part}.js`));
  try { require(at('captures', 'guides', 'gear-prefs.js')); } catch { }
  require(at('bd2-outfit.js')).setCOverrides?.(store.costumeC);
  const AI = require(at('bd2-gearai.js')), Ops = require(at('bd2-gearops.js'));
  const locks = json(at('captures', 'account', 'gear-locks.json')) ?? {}, snap = snapshot();
  if (!snap) throw new Error('账号快照读不出来');
  const analysis = AI.analyze({ snapshot: snap, prefs: globalThis.BD2GearPrefs, wikiRows: globalThis.BD, locks, settings: store.settings ?? {} });
  const plan = Ops.toJson(Ops.plan(analysis, snap, { locks }));
  const problems = Ops.check(plan, snap, locks);
  if (problems.length) throw new Error(`清单自查没通过：${problems.slice(0, 3).join('；')}`);
  if (dry) { console.log(JSON.stringify(plan)); return null; }
  if (snapshot()?.capturedAt !== snap.capturedAt) return '算的时候又来了新快照，等下一次';
  const body = JSON.stringify({ ...plan, createdAt: new Date().toISOString(), snapshot: snap.capturedAt ?? null });
  const reply = await fetch(`http://127.0.0.1:${process.env.GLUPY_PORT}/api/gear-ops`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body }).then(r => r.json());
  if (!reply.ok) throw new Error(`终端没收：${reply.error}`);
  return `已同步 ${plan.useful.length} 件强化精炼、${plan.dismantle.length} 件分解`;
}

try { const text = await main(); if (text) console.log(text); }
catch (error) { console.error(error.stack ?? String(error)); process.exitCode = 1; }
