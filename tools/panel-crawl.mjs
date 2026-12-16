// 抓取 GameKee BD2「面板模拟器 / 毕业面板」（https://www.gamekee.com/zsca2/cultiva-card）到 data/panels.js
// 来源：bd2roles/data.json（角色表）+ panel/<content_id>/line_up.json（content = 毕业面板，content1 = 顶配面板）
// 副词条编号的解码规则移植自 GameKee 页面脚本（见 bd2-wikicalc.js 的 decodeSubs）。
// 用法：node tools/panel-crawl.mjs        （约 90 个请求，串行，几十秒）
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';
import { gkFetch } from './gk-fetch.mjs';

const require = createRequire(import.meta.url);
const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const Calc = require(path.join(root, 'bd2-wikicalc.js'));
const API = 'https://api-cdn.gamekee.com/wiki2.0/pro/50118';
const H = { headers: { Referer: 'https://www.gamekee.com/', 'User-Agent': 'Mozilla/5.0' } };
const FRESH = `?t=${Date.now()}`;   // 不加的话，国内 CDN 会给几周前的旧缓存，缺新角色
const SLOTS = ['武器', '盔甲', '头盔', '饰品', '手套'];

// 没有这份数据返回 null；连不上网站就抛错，免得把没抓到的角色当成「无面板」写进 panels.js
const get = async url => {
  let offline = null;
  for (let i = 0; i < 3; i++) {
    offline = null;
    try {
      const res = await gkFetch(url + FRESH, H);
      if (res.ok && res.text.trim().startsWith('{')) try { return JSON.parse(res.text); } catch { }
    } catch (e) { offline = e; if (e.giveUp) break; }
    await new Promise(r => setTimeout(r, 800));
  }
  if (offline) throw offline;
  return null;
};
const parse = v => { if (!v) return null; if (typeof v === 'object') return v; try { return JSON.parse(v); } catch { return null; } };
const zh = v => (v && typeof v === 'object' ? v['zh-cn'] : v) ?? '';
const pair = o => o && typeof o === 'object' && !Array.isArray(o) && o.label ? [o] : Array.isArray(o) ? o.filter(x => x && x.label) : [];

function build(raw) {
  const c = parse(raw);
  if (!c || !c.equipmentObj) return null;
  const slots = SLOTS.map((part, slot) => {
    const e = c.equipmentObj[part];
    if (!e || !e.name) return null;
    const m = e.mainAttr ?? {};
    const jb1 = pair(e.jbnl1Attr).length ? pair(e.jbnl1Attr) : pair(m.jbnl1);
    const jb2 = pair(m.jbnl2);
    const exclusive = e.type === '专用';
    // 专武第二主词条：jbnl2 里按 zwIndex 选一条；普通装备主词条 = jbnl1
    const main = exclusive
      ? [pair(m.zynl)[0], jb1[e.jbnl1Index ?? 0], jb2[e.zwIndex ?? 0]].filter(Boolean)
      : jb1.slice(0, 2);
    const subs = Calc.decodeSubs(slot, e.type, `${m.jbnl1?.label}${m.jbnl2?.label}`, e.propertyData ?? []);
    return {
      slot, part, name: e.name, type: e.type, cid: e.content_id ?? null, role: e.role_name || null,
      main: main.map(x => `${x.label} ${x.value}`),
      main2: exclusive && jb2[e.zwIndex ?? 0] ? `${jb2[e.zwIndex ?? 0].label} ${jb2[e.zwIndex ?? 0].value}` : null,
      main2Id: exclusive && jb2[e.zwIndex ?? 0] ? Calc.labelId(jb2[e.zwIndex ?? 0].label, jb2[e.zwIndex ?? 0].value) : null,
      subIdx: e.propertyData ?? [], subs: subs.map(s => s.id), subNames: subs.map(s => s.name),
      abcs: e.abcsData ?? '', refine: Calc.refineScore(e.abcsData ?? ''),
    };
  });
  const of = c.otherFormData ?? {};
  const panel = {};
  for (const [k, v] of Object.entries(c.panelData ?? {})) panel[k] = Number(v?.value ?? v) || 0;
  return {
    skin: zh(c.currentSkinObj?.name?.value ?? c.currentSkinObj?.name) || null,
    bind: (c.currentSkinObj?.bindData ?? []).map(x => `${x.name} ${x.value}`),
    slots,
    ratio: [[zh(of.propertyKey1).trim(), zh(of.propertyVal1).trim()], [zh(of.propertyKey2).trim(), zh(of.propertyVal2).trim()]].filter(([k, v]) => k || v),
    tips: zh(of.tips) || '',
    treasure: (c.treasureData ?? []).map(x => `${x.name} ${x.value}`),
    panel,
  };
}

const roles = await get(`${API}/bd2roles/data.json`);
if (!roles) throw Error('角色表抓取失败');
const list = roles.role.flatMap(g => g.children ?? []);
const out = [];
let miss = 0;
for (const r of list) {
  const p = await get(`${API}/panel/${r.content_id}/line_up.json`);
  const grad = p && build(p.content), top = p && build(p.content1);
  if (!grad && !top) { miss++; console.log('无面板', r.name, r.content_id); continue; }
  out.push({ name: r.name, cid: r.content_id, star: r.star, attr: r.attr, damage: r.damage, position: r.position, grad, top });
}
const day = new Date().toISOString().slice(0, 10);
const file = path.join(root, 'data', 'panels.js');
fs.writeFileSync(file,
  `// 数据来源：gamekee BD2 wiki 面板模拟器 / 毕业面板（bd2roles/data.json + panel/*/line_up.json），抓取于 ${day}；由 tools/panel-crawl.mjs 生成，勿手改\n`
  + `// grad = 毕业面板（content），top = 顶配面板（content1）；slots[i].subs 为本地副词条编号（1 生命 2 生命% 3 攻击 4 攻击% 5 魔法力 6 魔法力% 7 物抗 8 魔抗 9 暴击率 10 爆伤）\n`
  + `(function (root) { const data = ${JSON.stringify({ fetchedAt: day, roles: out })};\n`
  + `  if (typeof module !== 'undefined' && module.exports) module.exports = data; else root.BD2Panels = data; })(globalThis);\n`);
console.log(`写入 ${file}：${out.length} 名角色，${miss} 名无面板`);
