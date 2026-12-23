// 更新服装表 data/part1.js～part3.js（梯度、抽取标签、投入建议、定位简述、SP / CD），新出的服装追加到 part3.js 末尾。
// 来源：GameKee BD2 wiki 的 bd2roles/data.json（5★ 角色和服装）+ evaluation/<content_id>/eq.json（梯度、标签、投入建议）。
// 规则（字段见 docs/data/data-spec.md §3）：
//   - 只改有变化的行，行的顺序和主键（content_id-序号）不动；wiki 上查不到的旧行留着
//   - 梯度按 wiki 自己写的栏目名归列：有的服装「末日」那一格写的是「黄金竞技场」「会战」，不能当成末日梯度
//   - 投入建议改成了看不出等级的话（「免费+5」→「可爱捏」）就留着原来那句 wiki 原文，不然毕业线会算错
// 用法：node tools/outfit-crawl.mjs [--dry]（--dry 只列出变化，不写文件）；攻略库同步每 3 天自动跑一次（tools/guide-sync.mjs）
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { gkFetch } from './gk-fetch.mjs';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const API = 'https://api-cdn.gamekee.com/wiki2.0/pro/50118';
const H = { headers: { Referer: 'https://www.gamekee.com/', 'User-Agent': 'Mozilla/5.0' } };
const PARTS = ['part1.js', 'part2.js', 'part3.js'];
const COLS = ['角色', '属性', '伤害', '定位', '服装', '综合', '推图', 'BOSS', '末日', 'PVP', '抽取标签', '投入建议', '定位简述', 'SP', 'CD'];
const zh = v => String((v && typeof v === 'object' ? v['zh-cn'] : v) ?? '').trim();

const OWN = { gjl: /推图|塔|PVE/i, fyl: /BOSS|魔兽|会战/i, mfl: /末日/, pvp: /黄金|pvp|jjc/i };
const KEYS = Object.keys(OWN);
const tier = text => { const t = zh(text); return /^[0-3](\.5)?$/.test(t) ? `T${t}` : /^T[0-3](\.5)?$/.test(t) ? t : ''; };   // 「1」是 wiki 漏写了 T
// 一套服装的四个场景梯度 [推图, BOSS, 末日, PVP]：自己那格的先放，栏目名写着别的场景的只补空格
export function tiers(entry) {
  const cell = { gjl: '', fyl: '', mfl: '', pvp: '' }, moved = [];
  for (const key of KEYS) {
    const value = tier(entry?.[`${key}Value`]), label = zh(entry?.[`${key}Label`]);
    if (!value) continue;
    if (!label || OWN[key].test(label)) cell[key] = value;
    else moved.push([KEYS.find(k => OWN[k].test(label)), value]);
  }
  for (const [key, value] of moved) if (key && !cell[key]) cell[key] = value;
  return KEYS.map(key => cell[key]);
}

export function rowOf(role, skin, entry) {
  const steps = skin.skills?.strengthen ?? [];
  return [role.name, role.attr, String(role.damage ?? '')[0] ?? '', role.position, zh(skin.name), tier(entry?.level), ...tiers(entry), zh(entry?.must_take), zh(entry?.must_take_value), zh(skin.qdms),
    steps.map(s => s.sp).join('/'), steps.map(s => s.cd).join('/'), role.content_id, Number(String(skin.name_code).split('-')[1])];
}

const lined = text => /\+\d|拉满|抽满|免费|白送/.test(text);
const full = text => /^\d+(\/\d+){6}$/.test(text);   // +0～+5 和满破满潜共 7 档
// 新行并进旧行：wiki 没写的（空）不覆盖原来有的；只有场景梯度例外——这套有评级、那一格却空了，说明原来归错了列，清掉。空串和「-」都是没评价，不算变化
export function merge(old, fresh) {
  const rated = fresh.slice(5, 10).some(Boolean);
  return old.map((was, i) => {
    const now = fresh[i];
    if (i >= 15 || String(was) === String(now)) return was;
    if (now === '' || now == null) return rated && i >= 6 && i <= 9 && was !== '-' ? '' : was;
    if (i === 11 && lined(String(was)) && !lined(String(now))) return was;
    if ((i === 13 || i === 14) && !full(String(now))) return was;
    return now;
  });
}

async function get(url) {
  let last = null;
  for (let i = 0; i < 3; i++) {
    try {
      const res = await gkFetch(`${url}?t=${Date.now()}`, H);   // 不加时间的话，国内 CDN 会给几周前的旧缓存
      if (res.ok && res.text.trim().startsWith('{')) return JSON.parse(res.text);
      last = new Error(`${url} 返回 ${res.status}`);
      if (res.status === 404) return null;
    } catch (error) { last = error; if (error.giveUp) break; }
    await new Promise(r => setTimeout(r, 800));
  }
  throw last;
}

async function main() {
  const dry = process.argv.includes('--dry');
  const table = await get(`${API}/bd2roles/data.json`);
  const roles = (table?.role ?? []).flatMap(g => g.children ?? []).filter(r => r.star === '5星');
  if (roles.length < 60) throw new Error(`角色表不对：只有 ${roles.length} 名 5★ 角色，这次不更新`);
  const fresh = new Map(), queue = [...roles];
  await Promise.all([0, 1, 2, 3].map(async () => {
    while (queue.length) {
      const role = queue.shift(), raw = await get(`${API}/evaluation/${role.content_id}/eq.json`);
      const evals = raw?.content ? JSON.parse(raw.content) : {};
      for (const skin of role.skin ?? []) {
        const row = rowOf(role, skin, evals[`style${String(skin.name_code).split('-')[1]}`]);
        if (Number.isInteger(row[16])) fresh.set(`${row[15]}-${row[16]}`, row);
      }
    }
  }));

  const changed = [], seen = new Set();
  const files = PARTS.map(name => {
    const file = path.join(ROOT, 'data', name), text = fs.readFileSync(file, 'utf8');
    const lines = text.split('\n').map(line => {
      if (!line.startsWith('["')) return line;
      const comma = /,\s*$/.test(line) ? ',' : '', old = JSON.parse(line.replace(/,\s*$/, '')), key = `${old[15]}-${old[16]}`;
      seen.add(key);
      if (!fresh.has(key)) return line;
      const row = merge(old, fresh.get(key));
      const diff = COLS.map((c, i) => String(old[i]) === String(row[i]) ? '' : `${c} ${old[i] || '空'}→${row[i] || '空'}`).filter(Boolean);
      if (!diff.length) return line;
      changed.push(`${old[0]}「${old[4]}」：${diff.join('，')}`);
      return JSON.stringify(row) + comma;
    });
    return { file, lines };
  });
  // 新服装：SP / CD 七档齐了才收（wiki 刚建条目时常常只有名字）
  const added = [], waiting = [];
  for (const role of roles) for (const row of [...fresh.values()].filter(r => r[15] === role.content_id).sort((a, b) => a[16] - b[16])) {
    if (seen.has(`${row[15]}-${row[16]}`)) continue;
    (full(row[13]) && full(row[14]) && row[4] ? added : waiting).push(row);
  }
  if (added.length) {
    const { lines } = files.at(-1), end = lines.findIndex(line => line.startsWith(']);'));
    lines[end - 1] = lines[end - 1].replace(/,?\s*$/, ',');
    lines.splice(end, 0, ...added.map((row, i) => JSON.stringify(row) + (i < added.length - 1 ? ',' : '')));
  }
  const day = new Date(Date.now() + 8 * 3600000).toISOString().slice(0, 10);
  files[0].lines[0] = files[0].lines[0].replace(/抓取于\s*\d{4}-\d{2}-\d{2}/, `抓取于 ${day}`);
  if (!dry) for (const { file, lines } of files) { fs.writeFileSync(`${file}.tmp`, lines.join('\n')); fs.renameSync(`${file}.tmp`, file); }
  for (const text of changed) console.log(`变化 ${text}`);
  for (const row of added) console.log(`新服装 ${row[0]}「${row[4]}」 ${row[5] || '没评级'} · ${row[10]} · ${row[11]} · SP ${row[13]}`);
  for (const row of waiting) console.log(`wiki 还没填完，先不收 ${row[0]}「${row[4]}」`);
  console.log(`${dry ? '（只看不写）' : ''}服装表 ${seen.size + added.length} 套：新增 ${added.length}，更新 ${changed.length}`);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) await main();
