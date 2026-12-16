// GameKee BD2 wiki 攻略全量采集：wiki 目录树 + 全部挂在词条下的文章 → captures/guides/lib/
// 用法：node tools/guide-crawl.mjs [--force] [--only=id,id] [--quick]
//   --quick：增量同步（规划器启动时由 tools/guide-sync.mjs 调用）。只看 /v1/wiki/entry 的 new_update_list（最近 30 篇更新），
//            重抓其中比本地新的文章；若上次同步早于这 30 篇里最旧的一篇（中间可能漏更新），自动退回全量扫描。
// 产物：
//   captures/guides/lib/index.json        目录（id、标题、分类路径、更新时间、浏览量、排轴数、正文长度）
//   captures/guides/lib/a-<id>.json       单篇：元数据 + Slate 正文 + 排轴原始数据（裁剪过的 panel）
//   captures/guides/lib/text/<id>.md      单篇纯文本（给人 / 给模型读）
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';
import { gkFetch } from './gk-fetch.mjs';
const require = createRequire(import.meta.url);
const Guide = require('../bd2-guide.js');

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const LIB = path.join(ROOT, 'captures', 'guides', 'lib');
const TEXT = path.join(LIB, 'text');
fs.mkdirSync(TEXT, { recursive: true });
const args = process.argv.slice(2);
const FORCE = args.includes('--force');
const ONLY = (args.find(a => a.startsWith('--only=')) || '').slice(7).split(',').filter(Boolean).map(Number);
// 额外抓取：不挂 wiki 词条的文章（角色页链接出去的服装测评等），合并进 index
const QUICK = args.includes('--quick');
const EXTRA = (args.find(a => a.startsWith('--extra=')) || '').slice(8).split(',').filter(Boolean).map(Number);

const H = { Referer: 'https://www.gamekee.com/zsca2/', 'game-alias': 'zsca2', 'User-Agent': 'Mozilla/5.0 BD2Planner', Accept: 'application/json' };
async function gk(url, { method = 'GET', body = null, referer = null } = {}) {
  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      const res = await gkFetch(url, { method, body, headers: { ...H, ...(referer ? { Referer: referer } : {}), ...(body ? { 'Content-Type': 'application/json' } : {}) } });
      if (res.status >= 500) throw new Error(`${new URL(url).host} 出错（HTTP ${res.status}${res.note}）`);
      try { return JSON.parse(res.text); } catch { throw new Error(`${new URL(url).host} 返回的不是数据（HTTP ${res.status}${res.note}）`); }
    } catch (e) { if (attempt === 2 || e.giveUp) throw e; await new Promise(r => setTimeout(r, 800 * (attempt + 1))); }
  }
}
async function mapLimit(items, limit, fn) {
  let i = 0; const out = [];
  await Promise.all(Array.from({ length: limit }, async () => { while (i < items.length) { const k = i++; out[k] = await fn(items[k], k); } }));
  return out;
}

// ---------- 目录树 ----------
function walkTree(nodes, trail, map) {
  for (const n of nodes || []) {
    const p = [...trail, String(n.name || '').trim()];
    if (n.content_id) { const id = Number(n.content_id); if (!map.has(id)) map.set(id, p.join(' / ')); }
    walkTree(n.child, p, map);
  }
}

// ---------- 正文转文本 ----------
function inline(n) {
  if (!n || typeof n !== 'object') return '';
  if (typeof n.text === 'string') return n.text;
  return (n.children || []).map(inline).join('');
}
function toText(nodes, out = [], depth = 0) {
  for (const n of nodes || []) {
    if (!n || typeof n !== 'object') continue;
    const t = n.type || '';
    if (/^header(\d)$/.test(t)) { out.push(`\n${'#'.repeat(Math.min(6, Number(t.slice(6)) + 1))} ${inline(n).trim()}`); continue; }
    if (t === 'battle-array') { const r = n.data || n; out.push(`[排轴 v${r.version ?? 2} #${r.tempId}]`); continue; }
    if (t === 'image') { continue; }
    if (t === 'table') {
      for (const row of n.children || []) {
        const cells = (row.children || []).map(c => inline(c).replace(/\s+/g, ' ').trim());
        if (cells.some(Boolean)) out.push('| ' + cells.join(' | ') + ' |');
      }
      continue;
    }
    if (t === 'tabs' || t === 'tab-item') {
      for (const tab of n.tabs || n.children || []) { out.push(`\n【${String(tab.title || tab.label || '分页').trim()}】`); toText(tab.children || tab.content, out, depth + 1); }
      continue;
    }
    const hasBlock = (n.children || []).some(c => c && typeof c === 'object' && c.type && c.type !== 'link' && !('text' in c));
    if (hasBlock) { toText(n.children, out, depth + 1); continue; }
    const line = inline(n).replace(/ /g, ' ').trim();
    if (line) out.push(line);
  }
  return out;
}
// 角色 / 装备图鉴页：正文是模板 JSON（baseData + styleData[皮肤].data），按表格行输出，跳过立绘、语音等
const SKIP_ROW = /语音|live ?2d|立绘|小人图|头像|图案|图标|技能特效|传闻|年龄|身高|生日|兴趣|喜欢|讨厌|珍爱|所属|服装简介|音色|文件|概率|UP时间/i;
function cellText(c) {
  if (!c || c.type === 'image') return '';
  const v = c.value;
  if (v && typeof v === 'object') return '';
  const s = String(v ?? '').replace(/\s+/g, ' ').trim();
  return /^\/\/cdn|^https?:\/\/cdn/.test(s) ? '' : s;
}
function rowsText(rows, out) {
  for (const row of rows || []) {
    if (!Array.isArray(row)) continue;
    const cells = row.map(cellText);
    if (!cells.some(Boolean) || SKIP_ROW.test(cells[0] || '')) continue;
    while (cells.length && !cells[cells.length - 1]) cells.pop();
    out.push('| ' + cells.join(' | ') + ' |');
  }
}
function templateText(html) {
  let j; try { j = JSON.parse(html); } catch { return null; }
  if (!j || typeof j !== 'object' || !(j.baseData || j.styleData)) return null;
  const out = [];
  if (j.baseData) { out.push('## 基础'); rowsText(j.baseData, out); }
  for (const s of j.styleData || []) { out.push(`\n## ${s.name || '皮肤'}`); rowsText(s.data, out); }
  for (const [k, v] of Object.entries(j)) if (!['baseData', 'styleData'].includes(k) && Array.isArray(v) && Array.isArray(v[0])) { out.push(`\n## ${k}`); rowsText(v, out); }
  return out.join('\n');
}
function htmlToText(html) {
  const t = templateText(html);
  if (t != null) return t;
  return String(html || '').replace(/<br\s*\/?>/gi, '\n').replace(/<\/(p|div|h\d|li|tr)>/gi, '\n').replace(/<[^>]+>/g, '').replace(/&nbsp;/g, ' ').replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&amp;/g, '&').replace(/\n{3,}/g, '\n\n').trim();
}

// ---------- 排轴：裁剪 panel，只留配装与面板 ----------
function trimOption(o) { return o ? { id: o.id, type: o.charStatType, value: o.charStatValue, pct: !!o.charStatIsPercent } : null; }
function trimPanel(raw) {
  let p = raw; if (typeof p === 'string') { try { p = JSON.parse(p); } catch { return null; } }
  if (!p || typeof p !== 'object') return null;
  return {
    char: p.charInfo ? { id: p.charInfo.id, name: p.charInfo.name, costume: p.charInfo.avatarName, level: p.charInfo.level } : null,
    awake: p.awakeInfo || null,
    costumes: (p.costumeList || []).map(c => ({ id: c.id, name: c.nameCn || c.costumeDesign?.name, level: c.level, worn: !!c.useChar, potential: c.potentialNum, skillPotential: c.skillPotentialNum })),
    stats: { hp: p.health, atk: p.physicalDamage, matk: p.magicDamage, pdef: p.physicalDefense, mdef: p.magicDefense, crit: p.criticalChance, cdmg: p.criticalDamage, ele: p.elementDamage, eres: p.elementResistance },
    gear: (p.equipmentList || []).map(e => ({ id: e.id, name: e.name, slot: e.slotType, grade: e.grade, score: e.gradeScore, level: e.level, lock: e.lockFlag, main: (e.mainOption || []).map(trimOption), sub: (e.subOption || []).map(trimOption), private: (e.privateOption || []).map ? (e.privateOption || []).map(trimOption) : [] }))
  };
}
function compactBattle(d) {
  if (!d) return null;
  const panel = {};
  for (const [cid, raw] of Object.entries(d.panel || {})) { const t = trimPanel(raw); if (t) panel[cid] = t; }
  return { id: d.id, title: d.title, desc: d.desc, type: d.type, boss: d.boss ? { id: d.boss.id, name: d.boss.name, attr: d.boss.attr } : null, updated_at: d.updated_at, view_count: d.view_count, max_damage: d.max_damage, team: (d.team || []).map(t => (t || []).map(m => ({ name_code: m.name_code, level: m.level, attr: m.attr, damage: m.damage }))), content: d.content, panel, author: d.user?.username || '' };
}
async function battle(ref) {
  const j = ref.version >= 3
    ? await gk('https://www.gamekee.com/v1/bd2Battle/detail', { method: 'POST', body: JSON.stringify({ id: Number(ref.tempId) }) })
    : await gk(`https://www.gamekee.com/v1/userBattleTemp/detail?id=${encodeURIComponent(ref.tempId)}`);
  if (j.code !== 0 || !j.data) return null;
  return ref.version >= 3 ? compactBattle(j.data) : { ...j.data, user: undefined };
}

// ---------- 单篇 ----------
async function article(item, category) {
  const file = path.join(LIB, `a-${item.id}.json`);
  if (!FORCE && fs.existsSync(file)) {
    const old = JSON.parse(fs.readFileSync(file, 'utf8'));
    if (old.updatedAt === item.updated_at) return old;
  }
  const dj = await gk(`https://www.gamekee.com/v1/content/detail/${item.id}`);
  if (dj.code !== 0 || !dj.data) throw new Error(dj.msg || 'detail 失败');
  const d = dj.data;
  let nodes = null, html = '';
  if (d.content_cdn) {
    const url = d.content_cdn.startsWith('//') ? `https:${d.content_cdn}` : d.content_cdn;
    const outer = await gk(url, { referer: 'https://www.gamekee.com/' });
    if (typeof outer.content === 'string' && outer.content.trim().startsWith('[')) nodes = JSON.parse(outer.content);
    else if (Array.isArray(outer.content)) nodes = outer.content;
    else html = String(outer.content || '');
  } else if (d.content_json) { try { nodes = JSON.parse(d.content_json); } catch { } }
  if (!nodes && !html) html = String(d.content || '');
  const refs = new Map();
  if (nodes) for (const a of Guide.extractAxesFromSlate(nodes).axes) if (a.battleRef) refs.set(`${a.battleRef.version}:${a.battleRef.tempId}`, a.battleRef);
  const battles = {};
  await mapLimit([...refs.entries()], 4, async ([k, ref]) => { try { battles[k] = await battle(ref); } catch (e) { if (e.giveUp) throw e; battles[k] = null; } });
  const text = nodes ? toText(nodes).join('\n').replace(/\n{3,}/g, '\n\n').trim() : htmlToText(html);
  const rec = { schema: 1, id: item.id, entryId: item.entry_id, title: String(d.title || item.title).trim(), category, summary: d.summary || item.summary || '', author: d.user?.username || item.user?.username || '', createdAt: item.created_at, updatedAt: item.updated_at, views: item.view_count, fetchedAt: new Date().toISOString(), contentNodes: nodes, contentHtml: nodes ? '' : html, battles };
  fs.writeFileSync(file, JSON.stringify(rec));
  fs.writeFileSync(path.join(TEXT, `${item.id}.md`), `# ${rec.title}\n\n> 分类：${category || '未归类'} · 更新：${new Date(item.updated_at * 1000).toISOString().slice(0, 10)} · 浏览 ${item.view_count} · 排轴 ${refs.size} · https://www.gamekee.com/zsca2/${item.id}.html\n\n${text}\n`);
  return rec;
}

// ---------- 主流程 ----------
const t0 = Date.now();
const wiki = (await gk('https://www.gamekee.com/v1/wiki/entry')).data;
const tree = new Map();
walkTree(wiki.entry_list, [], tree);
const prevIndex = (() => { try { return JSON.parse(fs.readFileSync(path.join(LIB, 'index.json'), 'utf8')); } catch { return null; } })();
const recent = wiki.new_update_list || [];
const indexRow = rec => ({ id: rec.id, title: rec.title, category: rec.category, updatedAt: rec.updatedAt, views: rec.views, battles: Object.keys(rec.battles || {}).length, textLen: fs.statSync(path.join(TEXT, `${rec.id}.md`)).size, author: rec.author });
const oldest = recent.length ? Math.min(...recent.map(x => x.updated_at || 0)) : 0;
if (QUICK && prevIndex?.articles?.length && recent.length && oldest <= (prevIndex.newest || 0)) {
  // 增量：最近更新列表完整覆盖了上次同步之后的变化
  const known = new Map(prevIndex.articles.map(a => [a.id, a]));
  const todo = recent.filter(x => !x.is_del && (x.entry_id || tree.has(x.id)) && (known.get(x.id)?.updatedAt ?? 0) < x.updated_at);
  const changed = [];
  for (const item of todo) {
    try {
      const rec = await article({ ...item, view_count: item.view_count ?? known.get(item.id)?.views ?? 0 }, tree.get(item.id) || known.get(item.id)?.category || '');
      known.set(rec.id, { ...(known.get(rec.id)?.extra ? { extra: known.get(rec.id).extra } : {}), ...indexRow(rec) });
      changed.push({ id: rec.id, title: rec.title, battles: Object.keys(rec.battles || {}).length });
    } catch (e) { if (e.giveUp) throw e; console.log('失败', item.id, item.title, e.message); }
  }
  const articles = [...known.values()].sort((a, b) => b.updatedAt - a.updatedAt);
  fs.writeFileSync(path.join(LIB, 'index.json'), JSON.stringify({ schema: 1, syncedAt: new Date().toISOString(), newest: Math.max(prevIndex.newest || 0, recent[0]?.updated_at || 0), count: articles.length, articles }, null, 1));
  console.log(`RESULT ${JSON.stringify({ mode: 'quick', changed })}`);
  console.log(`增量完成：重抓 ${changed.length} 篇，用时 ${((Date.now() - t0) / 1000).toFixed(0)}s`);
  process.exit(0);
}
if (QUICK) console.log(prevIndex ? '上次同步早于最近 30 篇更新里最旧的一篇，改为全量扫描' : '没有本地攻略库，全量扫描');
const pages = [];
for (let p = 1; p <= 200; p++) {
  const j = await gk(`https://www.gamekee.com/v1/content/pageList?page_no=${p}&limit=100`);
  if (!j.data?.length) break;
  pages.push(...j.data);
  if (p >= (j.meta?.pagination?.page_total || 0)) break;
}
const byId = new Map(pages.map(x => [x.id, x]));
const picked = new Map();
for (const x of pages) if (x.entry_id && x.type === 4 && !x.is_del) picked.set(x.id, x);
for (const id of tree.keys()) if (byId.has(id)) picked.set(id, byId.get(id));
// 以前抓过的额外文章（category 以「测评」等标记）继续跟踪
for (const old of prevIndex?.articles || []) if (old.extra && byId.has(old.id)) picked.set(old.id, { ...byId.get(old.id), _extra: old.extra });
for (const id of EXTRA) if (byId.has(id)) picked.set(id, { ...byId.get(id), _extra: '外链' });
let list = [...picked.values()];
if (ONLY.length) list = list.filter(x => ONLY.includes(x.id));
console.log(`列表 ${pages.length} 篇，选中 ${list.length} 篇（目录树 ${tree.size}）`);
let done = 0, fail = 0;
const index = [];
const changedFull = [];
const prevAt = new Map((prevIndex?.articles || []).map(a => [a.id, a.updatedAt]));
// 中途断网（giveUp）直接报错退出，不写只剩一半的目录；已经抓到的单篇留着，下次接着抓
await mapLimit(list, 6, async item => {
  try {
    const rec = await article(item, tree.get(item.id) || (item._extra ? `外链文章` : ''));
    index.push({ extra: item._extra || undefined, ...indexRow(rec) });
    if (prevAt.get(rec.id) !== rec.updatedAt) changedFull.push({ id: rec.id, title: rec.title, battles: Object.keys(rec.battles || {}).length });
  } catch (e) { if (e.giveUp) throw e; fail++; console.log('失败', item.id, item.title, e.message); }
  if (++done % 50 === 0) console.log(`${done}/${list.length}`);
});
index.sort((a, b) => b.updatedAt - a.updatedAt);
if (!ONLY.length) fs.writeFileSync(path.join(LIB, 'index.json'), JSON.stringify({ schema: 1, syncedAt: new Date().toISOString(), newest: wiki.new_update_list?.[0]?.updated_at || 0, count: index.length, articles: index }, null, 1));
console.log(`RESULT ${JSON.stringify({ mode: 'full', changed: changedFull })}`);
console.log(`完成 ${index.length} 篇，失败 ${fail}，用时 ${((Date.now() - t0) / 1000).toFixed(0)}s`);
process.exit(0);   // 直连中途断过时，node 还会把排着队的连接一条条试完才退，不等它
