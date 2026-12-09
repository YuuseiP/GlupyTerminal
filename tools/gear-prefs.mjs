// 从本地攻略库 captures/guides/lib 统计「攻略作者实际怎么穿」，生成 captures/guides/gear-prefs.js 供装备智能分析使用。
// 用法：node tools/gear-prefs.mjs（guide-crawl.mjs 同步完会自动调用；也可手动跑）
// 统计口径：
//   gear[装备模板Id]：该装备在攻略面板里出现的副词条 / 第二主词条 / 专属词条频次（同作者同词条组合只算一次，避免一人多轴刷屏）
//   chars[UniqueCharId]：该角色各部位副词条频次与面板均值
//   monster[UniqueCharId]：最近 N 期魔兽攻略里该角色出现在多少篇 / 多少个轴，以及上场穿的服装（服装 id = UniqueCharId×100+序号，与快照 costumes[].Id 同一套）
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const lib = path.join(root, 'captures', 'guides', 'lib');
const out = path.join(root, 'captures', 'guides', 'gear-prefs.js');
const RECENT_MONSTER = 10;

const index = JSON.parse(fs.readFileSync(path.join(lib, 'index.json'), 'utf8'));
const gear = {}, chars = {}, monster = {}, cidChar = {};
const seen = new Set();
let battles = 0, articles = 0;
const bump = (map, key, by = 1) => { map[key] = (map[key] ?? 0) + by; };

const monsterArticles = index.articles
  .filter(a => a.battles && /魔兽/.test(`${a.title} ${a.category}`))
  .sort((a, b) => b.updatedAt - a.updatedAt);
const recentMonster = new Set(monsterArticles.slice(0, RECENT_MONSTER).map(a => a.id));

for (const article of index.articles) {
  if (!article.battles) continue;
  let data;
  try { data = JSON.parse(fs.readFileSync(path.join(lib, `a-${article.id}.json`), 'utf8')); } catch { continue; }
  articles++;
  const inMonster = recentMonster.has(article.id);
  const monsterChars = new Set();
  for (const battle of Object.values(data.battles ?? {})) {
    if (!battle?.panel) continue;
    battles++;
    const author = String(battle.author?.id ?? battle.author?.name ?? battle.author ?? article.author ?? '?');
    for (const [cid, panel] of Object.entries(battle.panel)) {
      const uid = Math.floor(Number(panel.char?.id) / 10);
      if (!uid) continue;
      cidChar[cid] = uid;
      if (inMonster) {
        monsterChars.add(uid);
        const row = monster[uid] ??= { name: panel.char.name, articles: 0, lineups: 0, costumes: {} };
        row.lineups++;
        const worn = (panel.costumes ?? []).find(costume => costume.worn) ?? panel.costumes?.[0];
        if (worn?.id) {
          const costume = row.costumes[worn.id] ??= { name: worn.name, n: 0, level: 0 };
          costume.n++;
          costume.level = Math.max(costume.level, worn.level ?? 0);
        }
      }
      const c = chars[uid] ??= { name: panel.char.name, n: 0, authors: [], slots: [0, 1, 2, 3, 4].map(() => ({ sub: {}, main: {} })), stat: {}, statN: 0 };
      const charKey = `${author}|${uid}`;
      if (!seen.has(charKey)) {
        seen.add(charKey);
        c.n++;
        if (!c.authors.includes(author)) c.authors.push(author);
        for (const [key, value] of Object.entries(panel.stats ?? {})) if (Number.isFinite(value)) c.stat[key] = (c.stat[key] ?? 0) + value;
        c.statN++;
      }
      for (const item of panel.gear ?? []) {
        if (!item?.id) continue;
        const subs = (item.sub ?? []).map(option => option?.id).filter(Boolean);
        const sig = `${author}|${uid}|${item.id}|${subs.slice().sort().join(',')}|${item.main?.[1]?.id ?? ''}`;
        if (seen.has(sig)) continue;
        seen.add(sig);
        const g = gear[item.id] ??= { name: item.name, slot: item.slot, n: 0, authors: [], sub: {}, main2: {}, chars: {} };
        g.n++;
        if (!g.authors.includes(author)) g.authors.push(author);
        bump(g.chars, uid);
        for (const id of subs) bump(g.sub, id);
        if (item.main?.[1]?.id) bump(g.main2, item.main[1].id);
        const slot = c.slots[item.slot];
        if (slot) { for (const id of subs) bump(slot.sub, id); for (const option of item.main ?? []) if (option?.id) bump(slot.main, option.id); }
      }
    }
  }
  for (const uid of monsterChars) monster[uid].articles++;
}

for (const c of Object.values(chars)) {
  for (const key of Object.keys(c.stat)) c.stat[key] = +(c.stat[key] / c.statN).toFixed(3);
  c.authors = c.authors.length;
  delete c.statN;
}
for (const g of Object.values(gear)) g.authors = g.authors.length;

const result = {
  schema: 1,
  builtAt: new Date().toISOString(),
  syncedAt: index.syncedAt ?? null,
  articles, battles,
  monsterArticles: monsterArticles.slice(0, RECENT_MONSTER).map(a => ({ id: a.id, title: a.title, updatedAt: a.updatedAt })),
  gear, chars, monster, cidChar,
};
fs.writeFileSync(out, `globalThis.BD2GearPrefs = ${JSON.stringify(result)};\n`);
console.log(`已生成 ${path.relative(root, out)}：${articles} 篇 / ${battles} 个轴，${Object.keys(gear).length} 种装备，${Object.keys(chars).length} 个角色，近 ${RECENT_MONSTER} 期魔兽 ${Object.keys(monster).length} 个角色`);
