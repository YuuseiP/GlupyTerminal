// 攻略库 → 选轴页用的 captures/guides/axes.js（globalThis.BD2Axes）
// 每种玩法取最近几篇有排轴的攻略，用 bd2-guide.js 组装（排轴带每回合剩余 SP、作者破度 / 潜能、作者面板），最新一篇即「本期」。
// 用法：node tools/guide-axes.mjs   （tools/guide-sync.mjs 每次同步后自动跑）
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';
import { gkFetch } from './gk-fetch.mjs';

const require = createRequire(import.meta.url);
const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const LIB = path.join(ROOT, 'captures', 'guides', 'lib');
globalThis.window = globalThis;
for (const p of ['part1', 'part2', 'part3']) require(path.join(ROOT, 'data', `${p}.js`));
const Guide = require(path.join(ROOT, 'bd2-guide.js'));
const Axis = require(path.join(ROOT, 'bd2-axis.js'));
let names = {};
try { names = JSON.parse(fs.readFileSync(path.join(ROOT, 'captures', 'guides', 'cid-names.json'), 'utf8')); } catch { }

const KEEP = { fiend: 6, guild: 4, challenge: 3, pvp: 2, tactic: 2, other: 5 };
const MAX_AGE = { other: 120 * 86400, tactic: 120 * 86400 }; // 卡带、战术教材只留近 4 个月
const index = JSON.parse(fs.readFileSync(path.join(LIB, 'index.json'), 'utf8'));
const now = Date.now() / 1000;
const picked = Object.fromEntries(Object.keys(KEEP).map(k => [k, []]));
for (const a of index.articles) {
  if (!a.battles) continue;
  const mode = Axis.modeOf(a.title, a.category);
  if (picked[mode].length >= KEEP[mode]) continue;
  if (MAX_AGE[mode] && now - a.updatedAt > MAX_AGE[mode]) continue;
  // 「其他」只收卡带 / 新手队伍这类当前版本攻略（战术教材单独一类，见 bd2-axis.js MODES）
  if (mode === 'other' && !/卡带|新手|萌新|当前版本/.test(`${a.title} ${a.category}`)) continue;
  picked[mode].push(a);
}

// wiki 数据表和 cid-names.json 都没有的角色（新角色、未评级角色），按 content_id 向 GameKee 查角色页标题；
// 原来只有开发用的 gear-server 会补，选轴数据里就留下「角色#593613」，判定时对不上账号
{
  const known = new Set((globalThis.BD ?? []).map(r => String(r[15])));
  const missing = new Set();
  for (const a of Object.values(picked).flat()) {
    let rec;
    try { rec = JSON.parse(fs.readFileSync(path.join(LIB, `a-${a.id}.json`), 'utf8')); } catch { continue; }
    for (const raw of Object.values(rec.battles ?? {})) {
      for (const team of Array.isArray(raw?.team) ? raw.team : []) for (const m of Array.isArray(team) ? team : []) {
        const cid = String(m?.name_code ?? '').split('-')[0];
        if (/^\d+$/.test(cid) && !known.has(cid) && !names[cid]) missing.add(cid);
      }
    }
  }
  let added = 0;
  for (const cid of missing) {
    try {
      const res = await gkFetch(`https://www.gamekee.com/v1/content/detail/${cid}`, {
        headers: { 'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36', 'game-id': '50118', 'game-alias': 'zsca2' },
      });
      const json = JSON.parse(res.text);
      const title = String(json?.data?.title ?? '').trim();
      if (json?.code === 0 && title) { names[cid] = title; added++; }
    } catch (e) { if (e.giveUp) break; }
  }
  if (added) {
    fs.writeFileSync(path.join(ROOT, 'captures', 'guides', 'cid-names.json'), JSON.stringify(names, null, 2), 'utf8');
    console.log(`补全角色名 ${added} 个：${[...missing].filter(cid => names[cid]).map(cid => names[cid]).join('、')}`);
  }
}

const out = { generatedAt: new Date().toISOString(), syncedAt: index.syncedAt, modes: {} };
let axes = 0;
for (const [mode, list] of Object.entries(picked)) {
  out.modes[mode] = [];
  for (const a of list) {
    let rec;
    try { rec = JSON.parse(fs.readFileSync(path.join(LIB, `a-${a.id}.json`), 'utf8')); } catch { continue; }
    const g = Guide.assembleGuide({
      id: rec.id, url: `https://www.gamekee.com/zsca2/${rec.id}.html`, title: rec.title, summary: rec.summary, updatedAt: rec.updatedAt,
      contentNodes: rec.contentNodes, contentHtml: rec.contentHtml, battlesByRef: rec.battles, bdRows: globalThis.BD, extraNames: names,
    });
    g.axes = g.axes.filter(x => x.battle);
    if (!g.axes.length) continue;
    for (const x of g.axes) delete x.images;
    g.author = rec.author;
    g.mode = mode;
    axes += g.axes.length;
    out.modes[mode].push(g);
  }
}
const file = path.join(ROOT, 'captures', 'guides', 'axes.js');
fs.writeFileSync(file, `// 由 tools/guide-axes.mjs 从攻略库生成，勿手改；${out.generatedAt}\nglobalThis.BD2Axes = ${JSON.stringify(out)};\n`);
console.log(`写入 ${file}：${Object.entries(out.modes).map(([k, v]) => `${k} ${v.length} 篇`).join('，')}，共 ${axes} 条轴，${(fs.statSync(file).size / 1024).toFixed(0)} KB`);
