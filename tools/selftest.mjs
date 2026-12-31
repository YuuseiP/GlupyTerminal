// 本地体检：node tools/selftest.mjs [--quiet]
// 不联网、不改任何文件。逐项检查语法、wiki 数据、账号快照、服装匹配、攻略解析、选轴判定、装备分析、配装计划。
// 有 FAIL 时退出码 1。页面层的检查（每个页面能否渲染、按轴配装后的计划）见 tools/selftest-page.js。
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { spawnSync } from 'node:child_process';
import { createRequire } from 'node:module';
import vm from 'node:vm';

const require = createRequire(import.meta.url);
const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const quiet = process.argv.includes('--quiet');
const results = [];
let section = '';
const log = (level, text) => { results.push({ section, level, text }); if (!quiet || level !== 'OK') console.log(`  ${level === 'OK' ? '✓' : level === 'WARN' ? '!' : level === 'INFO' ? '·' : '✗'} ${text}`); };
const ok = t => log('OK', t), warn = t => log('WARN', t), fail = t => log('FAIL', t), info = t => log('INFO', t);
const head = t => { section = t; console.log(`\n【${t}】`); };
const sample = (list, n = 5) => list.slice(0, n).join('；') + (list.length > n ? ` …共 ${list.length} 条` : '');
const guard = (label, fn) => { try { return fn(); } catch (error) { fail(`${label} 抛出异常：${error.stack?.split('\n').slice(0, 3).join(' | ') ?? error}`); return undefined; } };

// ---------- 1. 语法 ----------
head('语法');
{
  const files = [
    ...fs.readdirSync(ROOT).filter(f => f.endsWith('.js')),
    ...['ui'].flatMap(d => fs.readdirSync(path.join(ROOT, d)).filter(f => f.endsWith('.js')).map(f => `${d}/${f}`)),
    ...fs.readdirSync(path.join(ROOT, 'tools')).filter(f => f.endsWith('.mjs') || f.endsWith('.js')).map(f => `tools/${f}`),
  ];
  const bad = [];
  for (const f of files) {
    const r = spawnSync(process.execPath, ['--check', path.join(ROOT, f)], { encoding: 'utf8' });
    if (r.status !== 0) bad.push(`${f}：${(r.stderr || '').split('\n').find(l => /Error/.test(l)) ?? r.stderr}`);
  }
  bad.length ? bad.forEach(fail) : ok(`${files.length} 个脚本语法正确`);
}

// ---------- 2. wiki 数据 ----------
head('wiki 数据');
globalThis.window = globalThis;
for (const p of ['part1', 'part2', 'part3']) require(path.join(ROOT, 'data', `${p}.js`));
const BD = globalThis.BD ?? [];
{
  const first = fs.readFileSync(path.join(ROOT, 'data', 'part1.js'), 'utf8').split('\n')[0];
  const date = first.match(/抓取于\s*(\d{4}-\d{2}-\d{2})/)?.[1];
  date ? info(`wiki 表抓取于 ${date}，${BD.length} 行，${new Set(BD.map(r => r[0])).size} 名角色`) : fail('data/part1.js 首行没有抓取日期');
  const badRows = BD.filter(r => r.length !== 17).map(r => `${r[0]}「${r[4]}」字段数 ${r.length}`);
  const badNums = BD.filter(r => [r[13], r[14]].some(s => String(s).split('/').length < 6 || String(s).split('/').some(x => !Number.isFinite(Number(x))))).map(r => `${r[0]}「${r[4]}」SP/CD「${r[13]}」「${r[14]}」`);
  const keys = BD.map(r => `${r[15]}-${r[16]}`);
  const dup = keys.filter((k, i) => keys.indexOf(k) !== i);
  badRows.length ? fail(`字段数不对：${sample(badRows)}`) : ok('每行 17 个字段');
  badNums.length ? warn(`SP / CD 不是 6～7 段数字：${sample(badNums)}`) : ok('SP / CD 都是完整数字序列');
  dup.length ? fail(`服装键重复：${sample(dup)}`) : ok('服装键（content_id-序号）唯一');
  // 服装表更新脚本（tools/outfit-crawl.mjs）：栏目名写着别的场景的梯度不能进「末日」；投入建议变成看不出等级的话要留原句；wiki 没给评价不清空旧的
  const Crawl = await import('./outfit-crawl.mjs');
  const old = ['甲', '水', '魔', '输出', '乙', 'T1', 'T1', 'T1', 'T1', '', '必抽', '免费+5', '丙', '4/3/3/3/3/3/3', '7/7/7/7/7/7/7', 1, 1];
  const entry = { level: 'T0', gjlLabel: '推图/塔', gjlValue: 'T1', fylLabel: 'BOSS', fylValue: '1', mflLabel: '黄金竞技场', mflValue: 'T0', pvpValue: '' };
  const cells = Crawl.tiers(entry), skin = { name: '乙', name_code: '1-1', qdms: '丙', skills: { strengthen: [5, 4, 4].map(sp => ({ sp: String(sp), cd: '7' })) } };
  const next = Crawl.merge(old, Crawl.rowOf({ name: '甲', attr: '水', damage: '魔法', position: '输出', content_id: 1 }, skin, { ...entry, must_take: '建议抽', must_take_value: '可爱捏' }));
  const blank = Crawl.merge(old, Crawl.rowOf({ name: '甲', attr: '水', damage: '魔法', position: '输出', content_id: 1 }, skin, undefined));
  const crawlBad = [[cells.join(), 'T1,T1,,T0', '梯度归列'], [next.slice(5, 12).join(), 'T0,T1,T1,,T0,建议抽,免费+5', '并进旧行'], [next[13], old[13], '档数不全的 SP'], [blank.join(), old.join(), 'wiki 没给评价']].filter(([a, b]) => a !== b);
  crawlBad.length ? fail(`服装表更新规则不对：${crawlBad.map(([a, b, what]) => `${what} ${a} ≠ ${b}`).join('；')}`) : ok('服装表更新：梯度按栏目名归列、看不出等级的投入建议留原句、wiki 没给的不清空');
  const panels = guard('data/panels.js', () => require(path.join(ROOT, 'data', 'panels.js')));
  if (panels) {
    const age = (Date.now() - Date.parse(panels.fetchedAt)) / 864e5;
    (age > 3 ? warn : info)(`毕业面板 ${panels.roles?.length ?? 0} 名角色，抓取于 ${panels.fetchedAt}${age > 3 ? '（超过 3 天，下次启动会重抓）' : ''}`);
  }
}

// ---------- 3. 账号快照 ----------
head('账号快照');
const ACC = path.join(ROOT, 'captures', 'account');
// 页面读的是 latest-snapshot.js（采集器每次变化都更新）；account-*.json 只在每次开游戏的第一次和手动请求时存档
let snap = null, snapFile = '';
try {
  globalThis.BD2ReceiveSnapshot = (data, name) => { snap = data; snapFile = `latest-snapshot.js（${name}）`; };
  new Function(fs.readFileSync(path.join(ACC, 'latest-snapshot.js'), 'utf8'))();
} catch (e) { warn(`latest-snapshot.js 读不出：${e.message}`); }
if (!snap) {
  snapFile = fs.readdirSync(ACC).filter(f => /^account-.*\.json$/.test(f)).sort().at(-1) ?? '';
  if (snapFile) snap = JSON.parse(fs.readFileSync(path.join(ACC, snapFile), 'utf8'));
}
if (!snap) fail('captures/account 里没有快照');
else {
  const archives = fs.readdirSync(ACC).filter(f => /^account-.*\.json$/.test(f));
  const mb = archives.reduce((n, f) => n + fs.statSync(path.join(ACC, f)).size, 0) / 1048576;
  (archives.length > 3 ? warn : info)(`存档快照 ${archives.length} 份，共 ${mb.toFixed(0)} MB${archives.length > 3 ? '（插件每次存档后只留最近 3 份；超出说明还没跑过 0.1.0 插件）' : ''}`);
  info(`${snapFile}：${snap.characters.length} 名角色、${snap.gear.length} 件装备、${snap.costumes.length} 套服装，采集器 ${snap.generator}`);
  snap.schema === 3 ? ok('schema 3') : fail(`schema 是 ${snap.schema}，期望 3`);
  const inst = new Set(snap.characters.map(c => c.instance));
  const orphan = snap.gear.filter(g => g.owner !== '0' && !inst.has(g.owner));
  orphan.length ? warn(`${orphan.length} 件装备的主人不在角色列表：${sample(orphan.map(g => `${g.name}#${g.instance}→${g.owner}`))}`) : ok('装备主人都在角色列表里');
  const per = new Map();
  for (const g of snap.gear) if (g.owner !== '0') { const k = `${g.owner}:${g.SlotType}`; per.set(k, (per.get(k) ?? 0) + 1); }
  const doubled = [...per].filter(([, n]) => n > 1).map(([k]) => k);
  doubled.length ? fail(`同一角色同一部位穿了多件：${sample(doubled)}`) : ok('每名角色每个部位最多一件');
  const uids = new Set(snap.characters.map(c => c.UniqueCharId));
  const strayCostume = snap.costumes.filter(c => !uids.has(c.UseUniqueCharId));
  strayCostume.length ? warn(`${strayCostume.length} 套服装找不到所属角色`) : ok('服装都能找到所属角色');
  const dupInst = snap.gear.map(g => g.instance).filter((x, i, a) => a.indexOf(x) !== i);
  dupInst.length ? fail(`装备实例号重复：${sample(dupInst)}`) : ok('装备实例号唯一');
  // 没名字的道具堆叠：名字由采集器 tools/AccountSnapshot.cs 的 ItemName 查表，这几类（目前都是类型 9）它查不到只留空；页面现在不显示这类道具，不影响功能
  const nameless = (snap.resources?.stacks ?? []).filter(st => !st.name);
  if (nameless.length) info(`${nameless.length} 个道具堆叠没有名字（采集器 ItemName 查不到，要改 tools/AccountSnapshot.cs）：${sample(nameless.map(st => `类型 ${st.Type} #${st.Id}×${st.Count}`), 8)}`);
  else ok('道具堆叠都有名字');
}

// ---------- 4. 服装匹配 ----------
head('服装匹配（快照 ↔ wiki 表）');
const Outfit = require(path.join(ROOT, 'bd2-outfit.js'));
let matched = null;
if (snap) {
  matched = guard('BD2Outfit.matchSnapshot', () => Outfit.matchSnapshot(snap));
  if (matched) {
    const roles = new Set(BD.map(r => r[0]));
    const noWiki = snap.characters.filter(c => !roles.has(c.name)).map(c => c.name);
    const extraKnown = matched.extra.filter(e => roles.has(e.who));
    info(`对上 ${Object.keys(matched.outfits).length} 套；wiki 表没有的角色 ${noWiki.length} 名（选轴按名字直接对快照）`);
    extraKnown.length ? warn(`wiki 表有这名角色、但这套服装对不上（可能是新服装或译名不同）：${sample(extraKnown.map(e => `${e.who}「${e.name}」`), 12)}`) : ok('wiki 表收录的角色，服装全部对上');
  }
}

// ---------- 4b. 服装练度（bd2-outfit.js progress / potential → 「服装」页练度与减费、抽取规划） ----------
head('服装练度（保底 / 毕业线、减费档、潜能）');
guard('服装练度', () => {
  // 固定样例：+3 减费、潜能再减 1 SP / 2 CD；wiki 投入建议「+1可用，+4毕业」
  const item = { sp: [5, 5, 5, 4, 4, 4, 3], cd: [5, 5, 5, 5, 5, 5, 3], cuts: [3], cdcuts: [], min: 1, goal: 4, lined: true };
  const node = (type, unlocked) => ({ type, unlocked });
  const half = { nodes: [node('CpntSpDecreaseNode', true), node('CpntCoolDownDecreaseNode', false), node('CpntConnectionPotentialStat', true)] };
  const fullTree = { nodes: half.nodes.map(n => ({ ...n, unlocked: true })) };
  const cases = [
    ['未拥有', Outfit.progress(item, -1, null), { state: 'none', needMin: 2, needGoal: 5, nextCut: 3, sp: null, potLeft: false }],
    ['+1 潜能减费点了、减 CD 没点', Outfit.progress(item, 1, half), { state: 'min', needGoal: 3, nextCut: 3, sp: 4, cd: 5, potLeft: true }],
    ['+5 潜能全点', Outfit.progress(item, 5, fullTree), { state: 'done', nextCut: null, nextCd: null, sp: 3, cd: 3, potLeft: false }],
    ['wiki 没写等级', Outfit.progress({ ...item, min: 0, goal: 0, lined: false }, 0, null), { state: 'owned' }],
  ];
  const bad = cases.flatMap(([label, got, want]) => Object.entries(want).filter(([k, v]) => got[k] !== v).map(([k, v]) => `${label}：${k} = ${got[k]}，应为 ${v}`));
  const pot = Outfit.potential(half);
  if (!pot || pot.total !== 3 || pot.done !== 2 || pot.sp?.done !== 1 || pot.cd?.done !== 0) bad.push(`潜能统计不对：${JSON.stringify(pot)}`);
  bad.length ? fail(`练度进度：${sample(bad)}`) : ok('练度进度：保底 / 毕业还差几件、下一个减费档、潜能减费点满才按 wiki「潜」列扣 SP / CD');
  // 真实快照：每套对上的服装都算得出来；wiki「潜」列和游戏潜能树对不上的只提示（数值以 wiki 为准）
  if (matched) {
    const byKey = new Map(Outfit.items.map(i => [i.key, i]));
    const states = {}, odd = [], broken = [];
    for (const [key, costume] of Object.entries(matched.outfits)) {
      const it = byKey.get(key), p = Outfit.progress(it, matched.levels[key], costume);
      states[p.state] = (states[p.state] ?? 0) + 1;
      if (!Number.isFinite(p.sp) || !Number.isFinite(p.cd)) broken.push(`${it.role}「${it.skin}」SP ${p.sp} / CD ${p.cd}`);
      const n = type => (costume.nodes ?? []).filter(x => x.type === type).length;
      if (p.pot && ((p.potSp > 0) !== (n('CpntSpDecreaseNode') > 0) || (p.potCd > 0) !== (n('CpntCoolDownDecreaseNode') > 0))) odd.push(`${it.role}「${it.skin}」`);
    }
    broken.length ? fail(`现在 SP / CD 算不出来：${sample(broken)}`) : ok(`${Object.keys(matched.outfits).length} 套已拥有服装都算出了现在 SP / CD`);
    const names = { done: '已毕业 / 到推荐', min: '到保底没毕业', low: '没到保底 / 推荐', owned: 'wiki 没写等级' };
    info(`练度：${Object.entries(names).map(([k, t]) => `${t} ${states[k] ?? 0}`).join('、')}`);
    if (odd.length) info(`wiki「潜」列和游戏潜能树的减费 / 减 CD 节点对不上 ${odd.length} 套（页面数值以 wiki 为准）：${sample(odd, 8)}`);
  }
  // 页面接线：三个子标签、导航名、页面体检路由
  const view = fs.readFileSync(path.join(ROOT, 'ui', 'view-outfits.js'), 'utf8');
  const nav = fs.readFileSync(path.join(ROOT, 'ui', 'index.html'), 'utf8');
  const pageTest = fs.readFileSync(path.join(ROOT, 'tools', 'selftest-page.js'), 'utf8');
  const wires = [
    [/\['', '练度与减费'\], \['pull', '抽取规划'\], \['c', 'C 设定'\]/.test(view), '服装页没有「练度与减费 / 抽取规划 / C 设定」三个子标签'],
    [/data-view="outfits"[^\n]*<span class="lbl">服装<\/span>/.test(nav), '导航里「服装」入口不见了'],
    [/'outfits\/pull', 'outfits\/c'/.test(pageTest), 'selftest-page.js 没覆盖 outfits/pull、outfits/c'],
  ].filter(([good]) => !good).map(([, text]) => text);
  wires.length ? fail(`服装页接线：${sample(wires)}`) : ok('服装页：导航「服装」→ 练度与减费 / 抽取规划 / C 设定，页面体检覆盖三个子标签');
});

// ---------- 5. 攻略解析 ----------
head('攻略解析（captures/guides/lib 全部文章）');
const Guide = require(path.join(ROOT, 'bd2-guide.js'));
let names = {};
try { names = JSON.parse(fs.readFileSync(path.join(ROOT, 'captures', 'guides', 'cid-names.json'), 'utf8')); } catch { warn('没有 cid-names.json'); }
{
  const LIB = path.join(ROOT, 'captures', 'guides', 'lib');
  const files = fs.readdirSync(LIB).filter(f => /^a-\d+\.json$/.test(f));
  let battles = 0, axes = 0;
  const thrown = [], unnamed = new Set(), noCode = [];
  const kept = new Map(); // 兰斯洛特用例要用的两篇会战攻略
  let unionRounds = 0;
  for (const f of files) {
    let rec;
    try { rec = JSON.parse(fs.readFileSync(path.join(LIB, f), 'utf8')); } catch (e) { thrown.push(`${f} 读不出：${e.message}`); continue; }
    if (!rec.battles || !Object.keys(rec.battles).length) continue;
    try {
      const g = Guide.assembleGuide({ id: rec.id, url: '', title: rec.title, summary: rec.summary, updatedAt: rec.updatedAt, contentNodes: rec.contentNodes, contentHtml: rec.contentHtml, battlesByRef: rec.battles, bdRows: BD, extraNames: names });
      if (rec.id === 704262 || rec.id === 740879) kept.set(rec.id, g);
      for (const a of g.axes) {
        axes++;
        if (!a.battle) continue;
        battles++;
        for (const t of a.battle.teams ?? []) unionRounds += (t.union ?? []).filter(u => u?.skill).length;
        for (const t of a.battle.teams ?? []) for (const m of t.members ?? []) {
          if (/^角色#/.test(m.name)) unnamed.add(m.name);
          if (!m.code && !m.pet) noCode.push(`${rec.id} ${m.name}`);
        }
      }
    } catch (e) { thrown.push(`${rec.id}「${rec.title}」：${e.message}`); }
  }
  info(`${files.length} 篇文章，${axes} 条轴，其中 ${battles} 条带排轴`);
  thrown.length ? fail(`解析失败：${sample(thrown)}`) : ok('全部文章解析无异常');
  unnamed.size ? warn(`全库有 ${unnamed.size} 名角色没有名字（选轴数据只取近期文章，生成时会自动补）：${sample([...unnamed])}`) : ok('全部角色都有名字');
  noCode.length ? warn(`成员没有服装代码：${sample(noCode)}`) : ok('成员都有服装代码');

  // 公会战「兰斯洛特行动」：旧版排轴 unionSetting（battle 出手 / dead 不出手），新版排轴 bossAction（技能名 / 待命）
  const unionKey = u => u ? (u.idle ? '待命' : `${u.skill}|${u.level ?? ''}`) : '';
  const unitBad = [
    [{ unionSetting: { actionType: 'battle', skill: '辉煌武技', level: 5 } }, '辉煌武技|5'],
    [{ unionSetting: { actionType: 'dead', skill: '救赎之击', level: 1 } }, ''],
    [{ bossAction: '湖畔庇佑' }, '湖畔庇佑|'],
    [{ bossAction: '待命' }, '待命'],
    [{ spRemaining: 3 }, ''],
  ].filter(([round, want]) => unionKey(Guide.unionOf(round)) !== want).map(([round, want]) => `${JSON.stringify(round)} 应为「${want}」`);
  unitBad.length ? fail(`兰斯洛特行动解析：${sample(unitBad)}`) : ok('兰斯洛特行动解析：battle / 技能名记出手，待命单独标出，dead / 没写都不出手');
  const teamOf = (id, ref) => kept.get(id)?.axes.find(a => a.battleRef && `${a.battleRef.version}:${a.battleRef.tempId}` === ref)?.battle?.teams?.[0];
  const lancelotCase = (id, ref, round, want) => {
    const t = teamOf(id, ref);
    if (!t) return info(`攻略库里没有 ${id} 的排轴 ${ref}，跳过兰斯洛特用例`);
    const got = (t.union ?? []).map((u, r) => u ? `${r + 1}:${unionKey(u)}` : '').filter(Boolean);
    const hints = require(path.join(ROOT, 'bd2-axis.js')).roundHints({ teams: [{ rounds: t.rounds, union: t.union, spRows: [], problems: [] }] }, null)[0] ?? [];
    const wantHint = `兰斯洛特：${want.split('|')[0]}${want.split('|')[1] ? ` Lv${want.split('|')[1]}` : ''}`;
    const quiet = hints.filter((h, r) => !t.union?.[r] && /兰斯洛特/.test(h));
    got.includes(`${round}:${want}`) && hints[round - 1]?.includes(wantHint) && !quiet.length && (t.union ?? []).length === (t.rounds ?? []).length
      ? ok(`兰斯洛特：${id} ${ref} 第 ${round} 回合「${wantHint}」，不出手的回合不写（全队 ${got.join('、')}）`)
      : fail(`兰斯洛特解析不对（${id} ${ref}）：要第 ${round} 回合 ${want}，实际 ${got.join('、') || '无'}；提示「${hints[round - 1] ?? ''}」${quiet.length ? `；不出手的回合也写了兰斯洛特：${sample(quiet)}` : ''}`);
  };
  lancelotCase(704262, '2:2111', 4, '辉煌武技|5');   // 旧版 unionSetting
  lancelotCase(740879, '3:904', 6, '辉煌武技|');      // 新版 bossAction（没有等级）
  info(`全库排轴里兰斯洛特出手 ${unionRounds} 回合次`);
}

// ---------- 6. 选轴判定 ----------
head('选轴判定（captures/guides/axes.js）');
const Axis = require(path.join(ROOT, 'bd2-axis.js'));
require(path.join(ROOT, 'captures', 'guides', 'axes.js'));
const AX = globalThis.BD2Axes;
if (!AX) fail('axes.js 没有 BD2Axes');
else if (snap) {
  const age = (Date.now() - Date.parse(AX.generatedAt)) / 36e5;
  info(`生成于 ${AX.generatedAt}（${age.toFixed(1)} 小时前）`);
  const ctx = Axis.prepare(snap, BD, Outfit);
  const status = {}, thrown = [], unnamed = [], rawLabel = [], lackChar = [], lackNew = [];
  let n = 0;
  for (const [mode, guides] of Object.entries(AX.modes)) for (const g of guides) for (const a of g.axes) {
    n++;
    const r = guard(`check ${g.id}#${a.index}`, () => Axis.check(a, ctx, { mode }));
    if (!r) { thrown.push(`${g.id}#${a.index}`); continue; }
    status[r.status] = (status[r.status] ?? 0) + 1;
    for (const t of a.battle?.teams ?? []) for (const m of t.members) if (/^角色#/.test(m.name)) unnamed.push(`${g.id}#${a.index} ${m.name}`);
    for (const b of r.blockers) {
      if (/\d{6}-\d+/.test(b.text)) rawLabel.push(`${g.id}#${a.index} ${b.text}`);
      if (b.kind === 'char') lackChar.push(b.text.replace('缺角色 ', ''));
      // wiki 表没有这一行的代码判了缺，账号里这名角色却还有没对上 wiki 的服装：多半是没录入的新服装没认出来
      if (b.kind === 'costume' && !ctx.rowByCode.has(b.code)) {
        const ch = ctx.chars.get(String(b.code).split('-')[0]);
        const free = ch ? snap.costumes.filter(o => o.UseUniqueCharId === ch.UniqueCharId && !ctx.taken.has(o.instance)) : [];
        if (free.length) lackNew.push(`${g.id}#${a.index} ${b.text}（账号里没对上的：${free.map(o => o.name).join('、')}）`);
      }
    }
    for (const x of [...r.gaps, ...(r.reqs ?? [])]) if (/undefined|NaN|\[object/.test(x.text + (x.note ?? ''))) fail(`${g.id}#${a.index} 文案有 undefined / NaN：${x.text} ${x.note ?? ''}`);
  }
  info(`${n} 条轴：${Object.entries(status).map(([k, v]) => `${Axis.STATUS_TEXT[k] ?? k} ${v}`).join('，')}`);
  if (!thrown.length) ok('全部轴判定无异常');
  unnamed.length ? fail(`选轴数据里有没名字的角色：${sample(unnamed)}`) : ok('选轴数据里的角色都有名字');
  rawLabel.length ? warn(`缺服装只显示代码（名字没解析出来）：${sample(rawLabel)}`) : ok('缺服装都显示了名字');
  const own = new Set(snap.characters.map(c => c.name));
  const wrong = [...new Set(lackChar)].filter(n => own.has(n));
  wrong.length ? fail(`判「缺角色」但账号里有：${wrong.join('、')}`) : ok(`「缺角色」都是账号里确实没有的（${[...new Set(lackChar)].join('、') || '无'}）`);
  lackNew.length ? warn(`判「缺服装」但账号里这名角色还有没对上 wiki 的服装（核对是不是同一套）：${sample(lackNew)}`) : ok('没有「wiki 没录入的新服装」被判成缺服装');
  // 剧情试用角色（Temporary、没有服装）和正式角色重名：按名字认人必须认到正式的（12-10 艾玛被试用条目盖掉，wiki 表没收录她，整套判成「缺服装」）
  const shadow = [...ctx.charByName.values()].filter(c => c.Temporary && snap.characters.some(x => x.name === c.name && !x.Temporary));
  shadow.length ? fail(`按名字认人认到了试用角色：${shadow.map(c => `${c.name}#${c.UniqueCharId}`).join('、')}`) : ok('重名的试用角色没有盖掉正式角色');
  // wiki 表有这名角色、新服装还没录入，攻略排轴却已经在用它的代码（不带名字）：要认到快照里没对上 wiki 的那一套，并注明 SP / CD 没核对
  // （12-10 神圣悠丝缇亚 626508-2「纯白圣诞」判成缺服装；马莫尼勒「奇迹海洋」快照序号 3、wiki 序号 2，698749-3 不能按序号认成它）
  {
    const byWho = new Map();
    for (const e of matched?.extra ?? []) if (BD.some(r => r[0] === e.who)) byWho.set(e.who, [...(byWho.get(e.who) ?? []), e]);
    const solo = [...byWho].filter(([, list]) => list.length === 1);
    if (!solo.length) info('账号里没有「wiki 表有角色、服装没收录」的服装，跳过新服装认领用例');
    else {
      const bad = [];
      for (const [who, [e]] of solo) {
        const rows = BD.filter(r => r[0] === who), cid = String(rows[0][15]);
        const code = `${cid}-${Math.max(...rows.map(r => r[16])) + 1}`;
        const axis = { index: 0, section: '', title: '体检用例', text: '', foldText: '', rules: { globalRule: {}, skipTeams: [] }, battle: { title: '', teams: [{ index: 0, sp: [], members: [{ cid, code, name: who, requiredLevel: 0, skins: [{ code, name: '', requiredLevel: 0 }] }], rounds: [[{ cid, code, act: 'skill', burst: 0, lv: 0, pot: 0, order: 0, pos: 0 }]] }] } };
        const fresh = Axis.prepare(snap, BD, Outfit);
        const r = guard(`check 新服装用例 ${who}`, () => Axis.check(axis, fresh, { mode: 'other' }));
        if (!r) continue;
        const got = fresh.costumes.get(code)?.skin;
        if (r.blockers.length || got !== e.name) bad.push(`${who}「${e.name}」→ ${r.blockers.map(b => b.text).join('；') || `认成「${got}」`}`);
        else if (!r.notes.some(x => x.kind === 'nowiki')) bad.push(`${who}「${e.name}」认到了，但没有「SP / CD 没核对」的说明`);
      }
      bad.length ? fail(`wiki 没录入的新服装没认对：${sample(bad)}`) : ok(`wiki 没录入的新服装能认到快照里的那一套（${solo.map(([who, [e]]) => `${who}「${e.name}」`).join('、')}），并注明 SP / CD 没核对`);
    }
  }
  // 每条攻略的 PVP 站位：同一队格子不重复
  for (const g of AX.modes.pvp ?? []) for (const a of g.axes) for (const t of a.battle?.teams ?? []) {
    const pos = (t.rounds?.[0] ?? []).filter(x => x.pos >= 0).map(x => x.pos);
    if (new Set(pos).size !== pos.length) fail(`PVP ${g.id}#${a.index} 站位重复：${pos.join(',')}`);
    if (pos.some(p => p < 0 || p > 11)) fail(`PVP ${g.id}#${a.index} 站位越界：${pos.join(',')}`);
  }
  // 选轴细化：「N 火」= N 级爆发（对照快照 BurstLevel）；「连携 ≤ N」等连携要求只列出、不打勾（缺连击数据）；召唤物出手顺序进逐回合提示
  {
    const allAxes = Object.entries(AX.modes).flatMap(([mode, gs]) => gs.flatMap(g => g.axes.map(a => ({ mode, g, a }))));
    const base = allAxes.find(x => x.mode !== 'pvp' && x.a.battle?.teams?.[0]?.members?.some(m => ctx.chars.has(String(m.cid)) && String(m.name).length >= 2))?.a;
    const member = base?.battle.teams[0].members.find(m => ctx.chars.has(String(m.cid)) && String(m.name).length >= 2);
    // 只解析用例这一句：轴自带的文字（text / foldText / 排轴说明 battle.desc）都清空，否则会混进原攻略的要求
    // （12-17 攻略库同步后，用作底的 740834 排轴说明写了「斐杰双皮+0有专，64c，绑原皮，双皮3火」，曾被当成「火种」用例的误报）
    const reqsOf = (text, globalText = '') => Axis.check({ ...base, text, foldText: '', battle: { ...base.battle, desc: '' } }, ctx, { mode: 'other', globalText }).reqs;
    if (!base) warn('找不到能做「N 火」解析用例的轴（第 1 队没有我拥有的角色）');
    else {
      const need = reqsOf(`${member.name}刚需3火`).find(q => q.kind === 'burst' && q.n === 3 && q.codes?.length);
      const mine = need ? Math.max(0, ...need.codes.map(c => ctx.costumes.get(c)?.burst ?? 0)) : null;
      need && need.ok === (mine >= 3) && /3 火（3 级爆发）/.test(need.text) ? ok(`「${member.name}刚需3火」解析成 3 级爆发要求，按快照爆发 ${mine} 级判 ${need.ok ? '✓' : '✗'}`) : fail(`「${member.name}刚需3火」没解析成 3 级爆发要求：${JSON.stringify(need ?? null)}`);
      const relaxed = reqsOf(`${member.name}3火（可不开）`).filter(q => q.kind === 'burst' && q.ok !== null);
      relaxed.length ? fail(`「3火（可不开）」仍判成硬性要求：${relaxed.map(q => q.text).join('；')}`) : ok('「3火（可不开）」不算硬性要求');
      const noise = [`${member.name}要攒3火种`, `${member.name}需要3个火属性队友`].flatMap(t => reqsOf(t).filter(q => q.kind === 'burst').map(q => `${t} → ${q.text}`));
      noise.length ? fail(`火种 / 火属性被误认成爆发：${sample(noise)}`) : ok('「火种」「火属性」不误认成爆发');
      const nick = reqsOf('路人甲2火').find(q => q.kind === 'burst');
      nick?.ok === null && /昵称/.test(nick.note) ? ok('认不出的昵称「路人甲2火」列为待核对（不打勾也不打叉）') : fail(`认不出的昵称处理不对：${JSON.stringify(nick ?? null)}`);
      const chainCases = [['连携 ≤ 20', '连携 ≤ 20'], ['连锁不能超过6', '连携 ≤ 6'], ['连锁＜7的限制', '连携 < 7'], ['对魔兽任意部位造成15连锁启动条件技能', '连携 ≥ 15'], ['8连击以上必上', '连携 ≥ 8'], ['还要求低连携', '低连携（没写具体层数）'], ['1连锁给10%增伤', null], ['连携保留', null]];
      const chainBad = chainCases.filter(([t, want]) => { const q = Axis.chainReq(t); return want === null ? q !== null : !(q && q.text === want && q.ok === null && q.kind === 'chain' && /缺连击数据/.test(q.note)); }).map(([t, want]) => `「${t}」应为 ${want}，实为 ${Axis.chainReq(t)?.text ?? null}`);
      chainBad.length ? fail(`连携要求解析：${sample(chainBad)}`) : ok(`连携要求解析 ${chainCases.length} 句都对，且都标「缺连击数据」、不打勾`);
      const global = reqsOf('', '这期还要求连携 ≤ 20').find(q => q.kind === 'chain');
      global && /整篇适用/.test(global.text) ? ok('攻略开头的连携要求对每条轴都列出') : fail('攻略开头的「连携 ≤ 20」没进轴的硬性要求');
    }
    // 攻略某回合开的爆发高于我的上限：记一条「爆发」养成差距，逐回合提示里写「爆发不够」
    const low = allAxes.filter(x => x.mode !== 'pvp').flatMap(x => (x.a.battle?.teams ?? []).flatMap((t, ti) => (t.rounds ?? []).flatMap((r, ri) => r.map((act, k) => ({ ...x, ti, ri, k, act }))))).find(x => x.act.act === 'skill' && (ctx.costumes.get(x.act.code)?.burst ?? 3) < 3);
    if (!low) info('快照里没有爆发未满 3 级、又出现在攻略出手里的服装，跳过爆发差距用例');
    else {
      const axis = JSON.parse(JSON.stringify(low.a));
      Object.assign(axis.battle.teams[low.ti].rounds[low.ri][low.k], { burst: 3 });
      const r = Axis.check({ ...axis, text: '', foldText: '' }, ctx, { mode: low.mode });
      const gap = r.gaps.find(gp => gp.kind === 'burst' && gp.code === low.act.code);
      const t = r.teams.findIndex(tm => tm.index === low.ti);
      const hint = Axis.roundHints(r, ctx)[t]?.[low.ri] ?? '';
      gap && /爆发只开到/.test(gap.text) && /爆发不够/.test(hint) ? ok(`攻略爆 3、我爆发 ${ctx.costumes.get(low.act.code).burst} 级：记养成差距并写进逐回合提示`) : fail(`爆发差距没生效：gap=${gap?.text ?? '无'}，hint=${hint}`);
    }
    // 召唤物（魔法增幅器等）占出手顺序：逐回合提示要写「召唤物「名字」第 N 个出手」
    const petAxis = allAxes.find(x => x.mode !== 'pvp' && x.a.battle?.teams?.some(t => t.rounds?.some(r => r.some(a => a.pet))));
    if (!petAxis) info('选轴数据里没有带召唤物的轴');
    else {
      const r = Axis.check(petAxis.a, ctx, { mode: petAxis.mode });
      const hints = Axis.roundHints(r, ctx);
      const miss = [];
      r.teams.forEach((t, ti) => { const ri = (t.rounds ?? []).findIndex(acts => acts.some(a => a.pet)); if (ri < 0) return; const p = t.rounds[ri].find(a => a.pet); if (!hints[ti]?.[ri]?.includes(`第 ${p.order + 1} 个出手`)) miss.push(`第 ${ti + 1} 队第 ${ri + 1} 回合：${hints[ti]?.[ri]}`); });
      const badText = hints.flat().filter(x => /undefined|NaN/.test(x));
      miss.length || badText.length ? fail(`召唤物出手顺序提示不对（${petAxis.g.id}#${petAxis.a.index}）：${sample([...miss, ...badText])}`) : ok(`召唤物出手顺序写进逐回合提示（${petAxis.g.id}#${petAxis.a.index}）`);
    }
    // 末日之书连击位：wiki 没有攻击段数，只能按定位简述里的「连击」排前面，并标「缺连击数据」
    const doom = guard('doomPlan', () => Axis.doomPlan(ctx));
    if (doom) {
      const cids = [...doom.carry, ...doom.combo, ...doom.support].map(c => String(c.row[15]));
      const firstPlain = doom.combo.findIndex(c => !c.comboTag);
      const order = firstPlain < 0 || doom.combo.slice(firstPlain).every(c => !c.comboTag);
      const probs = [new Set(cids).size !== cids.length ? '同一角色上了两次' : '', doom.total > 20 ? `上场 ${doom.total} 人超过 20` : '', !order ? '写了连击的服装没排在前面' : '', !/缺连击数据/.test(doom.comboMissing ?? '') ? '没标缺连击数据' : '', doom.combo.some(c => c.hits !== null) ? '连击数不该有值' : ''].filter(Boolean);
      probs.length ? fail(`末日之书阵容：${probs.join('；')}`) : ok(`末日之书连击位 ${doom.combo.length} 人（其中 ${doom.comboTagged} 人 wiki 定位简述写了连击），已标缺连击数据`);
    }
  }
}
// 战术教材：每关都能组装出逐回合动作，注释里的爆发 / 先发制人能认出人；第十赛季（697611）抽查几处
if (AX) {
  const ctx = snap ? Axis.prepare(snap, BD, Outfit) : null;
  const guides = AX.modes.tactic ?? [];
  if (!guides.length) warn('选轴数据里没有战术教材攻略');
  for (const g of guides) {
    const stages = guard(`tacticStages ${g.id}`, () => Axis.tacticStages(g, ctx));
    if (!stages) continue;
    const bad = [];
    for (const x of stages) {
      if (!x.rounds.length || x.rounds.some(r => !r.length)) bad.push(`第 ${x.no} 关没有逐回合动作`);
      for (const acts of x.rounds) {
        const pos = acts.filter(a => a.pos >= 0).map(a => a.pos);
        if (new Set(pos).size !== pos.length || pos.some(p => p > 11)) bad.push(`第 ${x.no} 关站位重复或越界`);
        if (acts.some(a => !a.pet && !x.members.some(m => m.cid === a.cid))) bad.push(`第 ${x.no} 关有动作对不上成员`);
      }
      if (x.hints.length !== x.rounds.length || x.hints.some(h => /undefined|NaN/.test(h))) bad.push(`第 ${x.no} 关提示有误`);
    }
    // 认关模拟（与 GearAssistant.MatchStage / TryTactic 同一套规则）：场上正好是某关的成员时，必须认出这一关，且不靠页面选中的关打破平分
    {
      const fold = t => [...(t ?? '')].filter(c => !/\s/.test(c) && !'·・()（）「」'.includes(c)).map(c => '娅雅'.includes(c) ? '亚' : '丽莉'.includes(c) ? '利' : c === '薇' ? '维' : c.toLowerCase()).join('');
      const match = (members, field) => {
        const map = new Map(), used = new Set();
        for (const m of members) { if (!(m.uid > 0)) continue; const h = field.find(f => !used.has(f) && f.uid === m.uid); if (h) { map.set(m.cid, h); used.add(h); } }
        for (const m of members) {
          if (map.has(m.cid)) continue;
          const k = fold(m.name); if (!k) continue;
          let h = field.find(f => !used.has(f) && f.key === k);
          if (!h) { const c = field.filter(f => !used.has(f) && f.key && (f.key.includes(k) || k.includes(f.key))); if (c.length === 1) h = c[0]; }
          if (h) { map.set(m.cid, h); used.add(h); }
        }
        const rm = members.filter(m => !map.has(m.cid)), rf = field.filter(f => !used.has(f));
        if (rm.length === 1 && rf.length === 1 && (!rf[0].key || rf[0].key.startsWith('#'))) map.set(rm[0].cid, rf[0]);
        return map;
      };
      const wrong = [];
      for (const x of stages) for (const byUid of [true, false]) {
        const field = x.members.map(m => ({ uid: byUid ? m.uid : 0, key: fold(m.name) }));
        const scored = stages.map(t => { const mp = match(t.members, field); return mp.size < t.members.length ? null : { no: t.no, score: t.members.length * 100 - (field.length - mp.size) * 10 }; }).filter(Boolean);
        const top = Math.max(...scored.map(s => s.score));
        const winners = scored.filter(s => s.score === top).map(s => s.no);
        if (winners.length !== 1 || winners[0] !== x.no) wrong.push(`第 ${x.no} 关场上阵容${byUid ? '' : '（只按名字）'}认成 ${winners.join(' / ')}`);
      }
      wrong.length ? fail(`战术教材认关有歧义：${sample(wrong)}`) : ok(`战术教材 ${g.id}：${stages.length} 关按场上阵容都能唯一认出`);
    }
    const unresolved = stages.flatMap(x => x.notes.unresolved.map(u => `第 ${x.no} 关 ${u}`));
    bad.length ? fail(`战术教材 ${g.id}：${sample(bad)}`) : ok(`战术教材 ${g.id}：${stages.length} 关，逐回合动作完整`);
    if (unresolved.length) warn(`战术教材注释没认出人（页面标「要手动」）：${sample(unresolved)}`);
    if (g.id === 697611) {
      // 作者每赛季把整篇换成新一季：12-17 17:52 起第十赛季（Ⅹ战术教材1～16）换成第十一赛季（Ⅺ战术教材1～9，12-17～1-14），
      // 抽查点按关卡标题前的赛季号挑；都是攻略原文（排轴说明 battle.desc / GameKee actionType）里写的，换季后按新原文补一组
      const season = stages[0]?.title.match(/^\s*([ⅠⅡⅢⅣⅤⅥⅦⅧⅨⅩⅪⅫ]+)/)?.[1] ?? '';
      const SEASONS = {
        // 第十赛季（12-14 tactic-guide.json 缓存）：Ⅹ1「3回合，开神ut 3级爆发」、Ⅹ6「第11回合，开莱维娅3级，罗安3级」、Ⅹ7「1回合，小狗（3号位）开3级爆发」、
        // Ⅹ11「第1回合，开铁面具（1号位）2级爆发」「第11回合，开莎拉（2号位）3级爆发」、Ⅹ14「开格兰希特的先发制人」；Ⅹ1 第 1 回合神圣悠丝缇亚击退为用户实测
        'Ⅹ': { bursts: [[1, 1, '神圣悠丝缇亚', 3], [6, 5, '莱维亚', 3], [6, 5, '罗安', 3], [7, 0, '提尔', 3], [11, 0, '拉德尔', 2], [11, 5, '莎赫拉查德', 3], [15, 0, '达丽安', 1], [16, 0, '露比雅', 1], [16, 1, '西利亚', 3]], preempt: [14, '格兰希特'], act: [1, 0, '神圣悠丝缇亚', 'repel'] },
        // 第十一赛季：Ⅺ2「3回合，开威廉（1号位）1级爆发，兔女郎大公主（2号位）2级爆发」、Ⅺ5「1回合 / 5回合，开摩托（2号位）3级爆发，注意墨菲亚击退」、
        // Ⅺ8「1回合 / 5回合，开白雪公主（2号位）1级爆发」、Ⅺ9「第3回合，开斐杰（3号位）3级爆发」；Ⅺ1/3/4/7 写「不开爆发 / 无爆发」；本季没有先发制人；
        // Ⅺ4 第 1 回合神圣悠丝缇亚 actionType = repel
        'Ⅺ': { bursts: [[2, 1, '威廉明娜', 1], [2, 1, '达丽安', 2], [5, 0, '卢班希亚', 3], [5, 2, '卢班希亚', 3], [8, 0, '班塔纳', 1], [8, 2, '班塔纳', 1], [9, 1, '斐杰', 3]], preempt: null, act: [4, 0, '神圣悠丝缇亚', 'repel'], note: [5, 0, '注意墨菲亚击退'] },
      };
      const S = SEASONS[season];
      if (!S) warn(`697611 换到了没登记的赛季「${season || '认不出'}」（${stages.length} 关）：按新原文给 selftest 的 SEASONS 补一组抽查点`);
      else {
        const at = (no, r, name) => stages.find(x => x.no === no)?.rounds[r]?.find(a => a.name === name)?.burst;
        const miss = S.bursts.filter(([no, r, name, lv]) => at(no, r, name) !== lv).map(([no, r, name, lv]) => `第 ${no} 关第 ${r + 1} 回合 ${name} 应爆 ${lv}，实为 ${at(no, r, name)}`);
        // 作者写了「不开爆发 / 无爆发」、又没写任何「N级」的关，不能凭空出爆发
        const noBurst = stages.filter(x => /不开爆发|无爆发/.test(x.desc) && !/\d\s*级/.test(x.desc)).flatMap(x => x.rounds.flatMap((acts, r) => acts.filter(a => a.burst > 0).map(a => `第 ${x.no} 关写了不开爆发，第 ${r + 1} 回合 ${a.name} 却爆 ${a.burst}`)));
        miss.length || noBurst.length ? fail(`697611 爆发解析（${season}）：${sample([...miss, ...noBurst])}`) : ok(`697611 注释爆发解析（${season}，别名、号位、回合换算）正确，写了不开爆发的关没有爆发`);
        const allPre = stages.flatMap(x => x.notes.preempt.map(p => `第 ${x.no} 关 ${p.name}`)).join('、');
        if (S.preempt) {
          const pre = stages.find(x => x.no === S.preempt[0])?.notes.preempt.map(p => p.name).join('、');
          pre === S.preempt[1] ? ok(`697611 第 ${S.preempt[0]} 关先发制人：${pre}`) : fail(`697611 第 ${S.preempt[0]} 关先发制人解析为「${pre}」，应为${S.preempt[1]}`);
        } else allPre ? fail(`697611（${season}）原文没写先发制人，却解析出：${allPre}`) : ok(`697611（${season}）原文没写先发制人，也没解析出`);
        const [ano, ar, aname, awant] = S.act;
        const act1 = stages.find(x => x.no === ano)?.rounds[ar]?.find(a => a.name === aname)?.act;
        act1 === awant ? ok(`697611 第 ${ano} 关第 ${ar + 1} 回合${aname} = 击退`) : fail(`697611 第 ${ano} 关第 ${ar + 1} 回合${aname}动作为「${act1}」，应为击退`);
        if (S.note) {
          const [nno, nr, ntext] = S.note;
          const notes = stages.find(x => x.no === nno)?.notes.rounds[nr]?.notes ?? [];
          notes.some(t => t.includes(ntext)) ? ok(`697611 第 ${nno} 关第 ${nr + 1} 回合注里有「${ntext}」`) : fail(`697611 第 ${nno} 关第 ${nr + 1} 回合注里没有「${ntext}」：${notes.join('；') || '无'}`);
        }
      }
    }
  }
  // 注释写法固定用例（不随攻略换季）：原文取自第十赛季 697611（12-14 tactic-guide.json 缓存），覆盖先发制人、别名（神ut / 莎拉）、号位（小狗 / 铁面具）、游戏回合换算
  {
    const mk = (names, nRounds, acts) => ({ members: names.map((name, i) => ({ cid: String(i + 1), name })), rounds: Array.from({ length: nRounds }, (_, r) => names.map((_, i) => ({ cid: String(i + 1), order: i, act: acts?.[r]?.[i] ?? 'skill' }))) });
    const cases = [
      ['开格兰希特的先发制人', mk(['格兰希特', '泰瑞丝', '悠丝缇亚'], 3), o => o.preempt.map(p => p.name).join('、'), '格兰希特'],
      ['3回合，开神ut 3级爆发', mk(['神圣悠丝缇亚', '黎维塔', '布莱德'], 2), o => o.rounds[1].bursts.map(b => `${b.name}${b.level}`).join('、'), '神圣悠丝缇亚3'],
      ['第11回合，开莱维娅3级，罗安3级；剩0sp', mk(['拉菲娜', '莱维亚', '罗安'], 6), o => o.rounds[5].bursts.map(b => `${b.name}${b.level}`).join('、'), '莱维亚3、罗安3'],
      ['1回合，小狗（3号位）开3级爆发；剩2sp', mk(['马莫尼勒', '布莱德', '提尔'], 3), o => o.rounds[0].bursts.map(b => `${b.name}${b.level}`).join('、'), '提尔3'],
      ['第1回合，开铁面具（1号位）2级爆发，剩3sp\n第11回合，开莎拉（2号位）3级爆发，剩0sp', mk(['拉德尔', '莎赫拉查德', '格雷'], 6), o => [0, 5].map(r => o.rounds[r].bursts.map(b => `${b.name}${b.level}`).join('、')).join(' / '), '拉德尔2 / 莎赫拉查德3'],
    ];
    const bad = cases.map(([desc, { members, rounds }, get, want]) => [desc, guard(`tacticNotes ${desc}`, () => get(Axis.tacticNotes(desc, members, rounds))), want]).filter(([, got, want]) => got !== want).map(([desc, got, want]) => `「${desc.replace(/\n/g, ' ')}」应为 ${want}，实为 ${got}`);
    bad.length ? fail(`战术教材注释写法：${sample(bad)}`) : ok(`战术教材注释写法 ${cases.length} 句（先发制人、别名、号位、回合换算）解析正确`);
  }
}

// ---------- 7. 装备分析 ----------
head('装备分析（bd2-gearai.js）');
if (snap) {
  const AI = require(path.join(ROOT, 'bd2-gearai.js'));
  let prefs;
  try { globalThis.BD2GearPrefs = undefined; require(path.join(ROOT, 'captures', 'guides', 'gear-prefs.js')); prefs = globalThis.BD2GearPrefs; } catch { }
  let locks = {};
  try { locks = JSON.parse(fs.readFileSync(path.join(ACC, 'gear-locks.json'), 'utf8')); } catch { }
  const t0 = Date.now();
  const res = guard('AI.analyze', () => AI.analyze({ snapshot: snap, prefs, wikiRows: BD, locks, settings: {} }));
  if (res) {
    ok(`分析完成，用时 ${Date.now() - t0} ms`);
    const text = JSON.stringify(res, (k, v) => typeof v === 'number' && !Number.isFinite(v) ? `__BAD_${v}__` : v);
    const bad = (text.match(/__BAD_[^_]+__/g) ?? []).length;
    bad ? fail(`结果里有 ${bad} 个 NaN / Infinity`) : ok('结果里没有 NaN / Infinity');
    const lockKeys = Object.keys(locks.locks ?? locks);
    const gearInst = new Set(snap.gear.map(g => g.instance));
    const staleLocks = lockKeys.filter(k => /^\d+$/.test(k) && !gearInst.has(k));
    staleLocks.length ? warn(`${staleLocks.length} 条本地锁指向已不存在的装备（分解 / 合成过）`) : ok('本地锁都指向现有装备');
  }
  // 末日之书：每件装备只给一个人、部位对、专武不给错人；空格数 = 「还要造」件数；已同步给 F10 的计划仍指向现有装备
  const doom = guard('AI.doomLoadout', () => AI.doomLoadout(snap, AI.profiles(snap, BD, AI.loadPanels()), { ...AI.DEFAULTS }));
  if (doom) {
    const chars = new Map(snap.characters.map(c => [c.instance, c]));
    const seen = new Map(), problems = [];
    let empty = 0;
    for (const m of doom.members) m.slots.forEach((item, slot) => {
      if (!item) return void empty++;
      if (item.SlotType !== slot) problems.push(`${m.name} 部位 ${slot} 放了 ${item.name}`);
      const ch = chars.get(m.instance);
      if (item.PrivateUniqueCharId > 0 && ch && item.PrivateUniqueCharId !== ch.UniqueCharId) problems.push(`${m.name} 穿了别人的专武 ${item.name}`);
      if (seen.has(item.instance)) problems.push(`${item.name}#${item.instance} 同时给了 ${seen.get(item.instance)} 和 ${m.name}`);
      seen.set(item.instance, m.name);
    });
    problems.length ? fail(`末日之书配装有问题：${sample(problems, 8)}`) : ok(`末日之书 ${doom.members.length} 人配装：不重复、部位对、专武没给错人`);
    empty === doom.short ? ok(`末日之书还要锻造 ${doom.short} 件（与空格数一致），主 C：${doom.carries.map(c => c.name).join('、')}`) : fail(`末日之书空格 ${empty} 件与「还要造」${doom.short} 件对不上`);
    const plan = AI.doomPlanJson(doom);
    plan.members.length === doom.members.length && plan.members.every(m => m.char && m.slots.length === 5) ? ok('末日之书同步计划结构正确') : fail('末日之书同步计划缺角色或部位');
    // 末日装备分 = 游戏战力装备分（强化表 + 精炼位表，档位 0 截断）；有 economy 时必须用真实分，且没穿上的通用装备分数不能高过支援位穿着的通用装备
    const T = { growth: new Map([['32:9', 343], ['41:0', 321]]), ranks: new Map([['32:1', [16, 31, 47, 63]], ['32:2', [31, 63, 94, 126]], ['32:3', [47, 94, 141, 188]]]) };
    const pt = (Level, rank, g = 32) => AI.doomPoint({ GrowthGroupId: g, RankGroupId: g, Level, rank }, T);
    const ptBad = [[pt(9, [0, 0, 0]), 343], [pt(9, [3, 3, 3]), 625], [pt(9, [2, 0, 3]), 374], [pt(0, [0, 0, 0], 41), 321], [pt(5, [0, 0, 0]), null]].filter(([a, b]) => a !== b);
    ptBad.length ? fail(`末日装备分公式不对：${ptBad.map(([a, b]) => `${a}≠${b}`).join('、')}`) : ok('末日装备分公式：强化表 + 精炼位表，档位 0 截断，查不到返回 null');
    if (snap.economy?.growth?.length) {
      if (!doom.realScore) fail('快照有 economy 却没用真实末日装备分（有装备查不到强化 / 精炼表？）');
      else {
        const score = AI.doomScorer(snap), restWorn = new Set(), allWorn = new Set();
        for (const m of doom.members) m.slots.forEach(item => { if (!item) return; allWorn.add(item.instance); if (!m.carry && !(item.PrivateUniqueCharId > 0)) restWorn.add(item.instance); });
        const inv = [0, 1, 2, 3, 4].flatMap(slot => {
          const generic = snap.gear.filter(g => g.SlotType === slot && !(g.PrivateUniqueCharId > 0));
          const minWorn = Math.min(...generic.filter(g => restWorn.has(g.instance)).map(score));
          return generic.filter(g => !allWorn.has(g.instance) && score(g) > minWorn).map(g => `${AI.SLOT[slot]} ${g.name}+${g.Level}（${score(g)} > ${minWorn}）`);
        });
        inv.length ? fail(`末日之书有更高分的通用装备没穿上：${sample(inv, 5)}`) : ok(`末日之书用真实装备分：装备部分支援 bonus ≈ ${doom.support.toFixed(2)}%，没穿上的通用装备都不高过支援位`);
      }
      const old = AI.doomLoadout({ ...snap, economy: undefined }, AI.profiles(snap, BD, AI.loadPanels()), { ...AI.DEFAULTS });
      old.realScore === false && old.short === doom.short ? ok('旧快照（无 economy）退回代理排序，配装照常') : fail(`无 economy 时退回代理排序异常：realScore=${old.realScore}，空格 ${old.short}/${doom.short}`);
    }
  }
  let doomFile = null;
  try { doomFile = JSON.parse(fs.readFileSync(path.join(ACC, 'doom-plan.json'), 'utf8')); } catch { }
  if (doomFile) {
    const gearInst = new Set(snap.gear.map(g => g.instance));
    const lost = doomFile.members.flatMap(m => m.slots.filter(inst => inst && !gearInst.has(inst)).map(inst => `${m.name}:${inst}`));
    lost.length ? warn(`已同步的末日之书计划有 ${lost.length} 件装备已不存在（重新点「一键穿戴」会重算）：${sample(lost)}`) : ok(`已同步的末日之书计划（${doomFile.createdAt}）装备都还在`);
  }

  // 页面停住时由后台补算清单（tools/gear-ops-sync.mjs）：同一份快照和设置要算出和页面一样的清单
  if (fs.existsSync(path.join(ROOT, 'captures', 'app-state.json'))) {
    const run = spawnSync(process.execPath, [path.join(ROOT, 'tools', 'gear-ops-sync.mjs'), '--dry'], { encoding: 'utf8', windowsHide: true, maxBuffer: 1 << 26 });
    let mine = null; try { mine = JSON.parse(run.stdout); } catch { }
    let now = null; try { now = JSON.parse(fs.readFileSync(path.join(ACC, 'gear-ops.json'), 'utf8')); } catch { }
    const same = k => JSON.stringify(mine[k]) === JSON.stringify(now[k]);
    if (run.status !== 0) fail(`后台补算清单出错：${(run.stderr || run.stdout).trim().split('\n')[0]}`);
    else if (!mine) info(`后台补算清单：${run.stdout.trim()}`);
    else if (!now || now.snapshot !== snap.capturedAt) ok('后台补算清单能跑通（页面还没按这份快照同步，没法比对）');
    else { const diff = ['useful', 'dismantle', 'protect', 'hold'].filter(k => !same(k)); diff.length ? warn(`后台补算的清单和页面同步的不一样：${diff.join('、')}（改过算法、页面还没刷新时会这样）`) : ok('后台补算的清单和页面同步的逐项一样'); }
  }

  // 一键升级 / 精炼 / 分解（bd2-gearops.js）：有用的不进分解；游戏锁 / 本地锁 / 穿戴中的不进分解；等级目标在 0～满级
  const Ops = require(path.join(ROOT, 'bd2-gearops.js'));
  const lockMap = locks.locks ?? locks;
  const ops = res && guard('GearOps.plan', () => Ops.plan(res, snap, { locks: lockMap }));
  if (ops) {
    const json = guard('GearOps.toJson', () => Ops.toJson(ops));
    const problems = json ? Ops.check(json, snap, lockMap) : ['toJson 失败'];
    problems.length ? fail(`一键升级计划自查没通过：${sample(problems, 8)}`) : ok(`一键升级计划：${json.useful.length} 件强化 / 精炼、${json.dismantle.length} 件分解，自查通过`);
    // 精炼目标封顶（用户定 18 分）：任何一件都不能超过 refineCap；面板要更高的标成 cap
    const refineCap = res.settings.refineCap;
    const overCap = refineCap > 0 ? json.useful.filter(u => u.refineTo > refineCap).map(u => `${u.name} ${u.refineTo} 分`) : [];
    const capped = ops.useful.filter(u => u.goal?.from === 'cap');
    // 封顶的件只要面板原值高于上限；已经够分、只为强化进清单的（refineTo = 0）不要求等于上限
    const capWrong = capped.filter(u => !(u.goal.panel > refineCap && u.goal.score === refineCap && (u.refineTo === 0 || u.refineTo === refineCap))).map(u => `${u.item.name}（面板 ${u.goal.panel}、目标 ${u.refineTo}、现 ${u.score}）`);
    overCap.length || capWrong.length
      ? fail(`精炼目标超过上限 ${refineCap}：${sample(overCap)}；封顶标记不对：${sample(capWrong)}`)
      : ok(`精炼目标都不超过上限 ${refineCap} 分（毕业面板要更高、按上限封顶的 ${capped.length} 件）`);
    // 不靠 check 自己，直接对照分析结果和快照再查一遍
    const keepSet = new Set(res.rows.filter(r => r.keep.length).map(r => r.item.instance));
    const gearMap = new Map(snap.gear.map(g => [g.instance, g]));
    const leaks = json.dismantle.filter(d => keepSet.has(d.inst)).map(d => `${d.name}#${d.inst}`);
    leaks.length ? fail(`有用的装备被标成分解：${sample(leaks)}`) : ok(`有保留理由的 ${keepSet.size} 件都不在分解清单里`);
    const guarded = json.dismantle.filter(d => { const g = gearMap.get(d.inst); return !g || g.LockFlag || lockMap[d.inst] || (g.owner && g.owner !== '0'); }).map(d => `${d.name}#${d.inst}`);
    guarded.length ? fail(`游戏锁 / 本地锁 / 穿戴中 / 不存在的装备在分解清单里：${sample(guarded)}`) : ok('游戏锁、本地锁、穿戴中的装备都不在分解清单里');
    const unprotected = [...keepSet].filter(inst => !json.protect.includes(inst));
    unprotected.length ? fail(`${unprotected.length} 件有用装备没进保护名单（F10 分解前靠它再核对）`) : ok('有用装备全部进了保护名单');
    // 保留不投入：普通 / 高级、非专武、理由只有末日支援 / 魔兽抗性套 → 只保护，不强化不精炼不分解；末日主C、穿戴、锁都不算占位
    const pk = Ops.placeholderKeep;
    const ruleOk = pk({ kind: 'doom', text: '末日之书支援穿戴' }) && pk({ kind: 'monster', text: '魔兽魔抗套：某人' })
      && pk({ kind: 'doomSpare', text: '末日垫位：武器第 1 件' }) && !pk({ kind: 'doom', text: '末日主C：某人' }) && !pk({ kind: 'worn', text: '某人正在穿' }) && !pk({ kind: 'carry', text: '主C适配' }) && !pk({ kind: 'localLock' });
    ruleOk ? ok('占位理由判定：末日支援 / 魔兽抗性套 / 末日垫位算占位，末日主C / 穿戴 / 主C / 锁不算') : fail('占位理由判定不对（末日主C、穿戴、锁不该算占位）');
    const isHold = r => r.keep.length && !(r.item.PrivateUniqueCharId > 0) && r.keep.every(pk) && ((r.item.QualityType ?? 0) <= Ops.HOLD_QUALITY_MAX || r.keep.every(k => k.kind === 'doomSpare'));
    const holdSet = new Set((json.hold ?? []).map(x => x.inst));
    const holdBad = (ops.hold ?? []).filter(x => !isHold(x.row)).map(x => `${x.item.name}#${x.item.instance}`);
    const holdMiss = res.rows.filter(r => isHold(r) && !holdSet.has(r.item.instance)).map(r => `${r.item.name}#${r.item.instance}`);
    const holdLeak = [...json.useful, ...json.dismantle].filter(x => holdSet.has(x.inst)).map(x => `${x.name}#${x.inst}`);
    const holdOff = [...holdSet].filter(inst => !json.protect.includes(inst));
    holdBad.length || holdMiss.length || holdLeak.length || holdOff.length
      ? fail(`保留不投入有问题：不该留 ${sample(holdBad)}；漏了 ${sample(holdMiss)}；又进了强化或分解 ${sample(holdLeak)}；不在保护名单 ${holdOff.length} 件`)
      : ok(`保留不投入 ${holdSet.size} 件（普通 / 高级占位、末日垫位）：都在保护名单，不在强化 / 精炼和分解清单里`);
    // 材料绝版、停着：专用材料（不是金币 / 精炼粉末）单件就不够的，不进强化清单和资源合计、仍受保护
    const parked = ops.parked ?? [];
    const parkedSet = new Set(parked.map(x => x.item.instance));
    const parkBad = parked.filter(x => !x.gone?.length).map(x => x.item.name);
    const parkLeak = json.useful.filter(u => parkedSet.has(u.inst)).map(u => u.name);
    const parkOff = [...parkedSet].filter(inst => !json.protect.includes(inst));
    const usefulGone = ops.useful.filter(u => u.lack?.length && u.costs.some(c => c.key !== '4:0' && c.key !== '8:10' && c.Count > (ops.resources.find(r => r.key === c.key)?.stock ?? 0))).map(u => u.item.name);
    parkBad.length || parkLeak.length || parkOff.length || usefulGone.length
      ? fail(`材料绝版停着有问题：没写缺什么 ${sample(parkBad)}；又进了强化清单 ${sample(parkLeak)}；不在保护名单 ${parkOff.length} 件；强化清单里还有单件就缺专用材料的 ${sample(usefulGone)}`)
      : ok(`材料绝版、停着 ${parked.length} 件${parked.length ? `（${sample(parked.map(x => `${x.item.name} 缺${x.gone.join('、')}`), 3)}）` : ''}：不进强化清单和资源合计，仍在保护名单`);
    // 末日垫位：每部位只留没穿上的 SR 以上通用装备、不超过设置件数，且是这些装备里装备分最高的；全部只留不投入
    const doomWorn = new Set(res.doom.members.flatMap(m => m.slots.filter(Boolean).map(g => g.instance)));
    const spareScore = AI.doomScorer(snap), cap = res.settings.doomSpare;
    const spareBad = [0, 1, 2, 3, 4].flatMap(slot => {
      const reserved = res.rows.filter(r => r.item.SlotType === slot && r.keep.some(k => k.kind === 'doomSpare')).map(r => r.item);
      const wrong = reserved.filter(g => g.PrivateUniqueCharId > 0 || (g.Grade ?? 0) < 3 || doomWorn.has(g.instance)).map(g => `${AI.SLOT[slot]} ${g.name}#${g.instance} 不该当垫位`);
      if (reserved.length > cap) wrong.push(`${AI.SLOT[slot]} 留了 ${reserved.length} 件，超过 ${cap}`);
      const floor = Math.min(...reserved.map(spareScore));
      const better = snap.gear.filter(g => g.SlotType === slot && !(g.PrivateUniqueCharId > 0) && (g.Grade ?? 0) >= 3 && !doomWorn.has(g.instance) && !reserved.includes(g) && spareScore(g) > floor);
      return [...wrong, ...better.map(g => `${AI.SLOT[slot]} ${g.name}+${g.Level} 分更高却没留`)];
    });
    const spareInvest = res.rows.filter(r => r.keep.length && r.keep.every(k => k.kind === 'doomSpare') && !holdSet.has(r.item.instance)).map(r => `${r.item.name}#${r.item.instance}`);
    spareBad.length || spareInvest.length ? fail(`末日垫位有问题：${sample(spareBad)}；只为垫位却被投入 ${sample(spareInvest)}`)
      : ok(`末日垫位 ${res.doom.reserve} 件（每部位 ≤ ${cap}，${res.doom.perSlot.map(x => `${x.slot} ${x.reserve}`).join(' · ')}）：都是没穿上的 SR 以上通用装备里分最高的，只留不投入`);
    const range = [...json.useful.map(u => ({ inst: u.inst, lv: u.upgradeTo })), ...json.dismantle.map(d => ({ inst: d.inst, lv: d.to }))]
      .filter(x => { const g = gearMap.get(x.inst); const max = g ? Ops.maxLevelOf(g, snap) : 9; return !Number.isInteger(x.lv) || x.lv < 0 || x.lv > max; });
    range.length ? fail(`${range.length} 件等级目标不在 0～满级：${sample(range.map(x => `#${x.inst} +${x.lv}`))}`) : ok('强化 / 分解档位目标都在 0～满级之间');
    const nan = JSON.stringify(ops.resources).includes('null') || ops.resources.some(r => !Number.isFinite(r.need));
    nan ? fail('资源合计里有 NaN / Infinity') : info(`按期望：${ops.resources.filter(r => r.need).map(r => `${r.name} ${Math.round(r.need).toLocaleString()} / 库存 ${r.stock.toLocaleString()}`).join('；') || '没有要花的资源'}；库存够 ${ops.useful.filter(u => u.fits).length} / ${ops.useful.length} 件`);
  }
  let opsFile = null;
  try { opsFile = JSON.parse(fs.readFileSync(path.join(ACC, 'gear-ops.json'), 'utf8')); } catch { }
  if (opsFile) {
    const problems = Ops.check(opsFile, snap, lockMap);
    const hard = problems.filter(p => /被标成分解|不在保护名单/.test(p));
    hard.length ? fail(`已同步的一键升级计划里有用的装备被标成分解：${sample(hard)}`)
      : problems.length ? warn(`已同步的一键升级计划（${opsFile.createdAt}）和当前快照有 ${problems.length} 处对不上（F10 会按实时状态再核对；重新同步会重算）：${sample(problems)}`)
      : ok(`已同步的一键升级计划（${opsFile.createdAt}）和当前快照一致`);
  }
}

// ---------- 8. 配装计划 ----------
// --plans 目录：额外检查目录里的每个计划 JSON（配装端到端测试导出的），否则只查当前计划
const planArg = process.argv.indexOf('--plans');
const planFiles = planArg > 0 ? fs.readdirSync(process.argv[planArg + 1]).filter(f => f.endsWith('.json')).map(f => path.join(process.argv[planArg + 1], f)) : [path.join(ACC, 'gear-plan.json')];
for (const planFile of planFiles) {
  head(`配装计划（${path.relative(ROOT, planFile).split(path.sep).join('/')}）`);
  let plan = null;
  try { plan = JSON.parse(fs.readFileSync(planFile, 'utf8')); } catch { warn('还没有配装计划'); }
  if (plan && snap) {
    const gear = new Map(snap.gear.map(g => [g.instance, g]));
    const chars = new Map(snap.characters.map(c => [c.instance, c]));
    const wearing = new Set(snap.gear.filter(g => g.owner !== '0').map(g => `${g.owner}:${g.SlotType}`));
    info(`${plan.createdAt}，${plan.teams.length} 队，基于快照 ${plan.snapshot ?? '?'}`);
    const pvp = !!plan.pvp;
    const used = new Map();
    const problems = [], empties = [];
    plan.teams.forEach((t, ti) => {
      for (const m of t.members) {
        const ch = chars.get(m.char);
        if (!ch) { problems.push(`${t.label} ${m.name} 不在账号`); continue; }
        m.slots.forEach((inst, slot) => {
          // null = 不动：只有角色身上这一格本来就空、又没写原因时才算问题（F10 会提示「N 格空着」）
          if (!inst) { if (!(m.warn ?? []).length && !wearing.has(`${m.char}:${slot}`)) empties.push(`${t.label} ${m.name} 部位 ${slot}`); return; }
          const g = gear.get(inst);
          if (!g) return problems.push(`${m.name} 部位 ${slot} 的装备 ${inst} 已不存在`);
          if (g.SlotType !== slot) problems.push(`${m.name} 部位 ${slot} 放了 ${g.name}（部位 ${g.SlotType}）`);
          if (g.PrivateUniqueCharId > 0 && g.PrivateUniqueCharId !== ch.UniqueCharId) problems.push(`${m.name} 穿了别人的专武 ${g.name}`);
          const key = `${pvp ? ti : 0}:${inst}`;
          if (used.has(key)) problems.push(`${g.name}#${inst} 同时给了 ${used.get(key)} 和 ${m.name}`);
          used.set(key, m.name);
        });
      }
    });
    problems.length ? fail(`计划有问题：${sample(problems, 8)}`) : ok('计划里的装备都存在、部位对、专武没给错人、同组不重复');
    empties.length ? fail(`留空的部位没有说明：${sample(empties)}`) : ok('留空的部位都附了原因');
    for (const s of plan.pvp?.sides ?? []) {
      const pos = s.chars.map(c => c.pos);
      if (new Set(pos).size !== pos.length) fail(`PVP ${s.label} 站位重复：${pos.join(',')}`);
      if (s.chars.some(c => !chars.has(c.char))) fail(`PVP ${s.label} 有角色不在账号`);
    }
  }
}

// ---------- 9. 按轴配装（bd2-team.js：配队页「按此轴配装」「PVP 按这两套配装」） ----------
head('按轴配装（bd2-team.js）');
if (AX && snap) {
  globalThis.BD2Gear = require(path.join(ROOT, 'bd2-gear.js'));
  globalThis.BD2Guide = Guide;
  globalThis.BD2Outfit = Outfit;
  const Team = require(path.join(ROOT, 'bd2-team.js'));
  const tctx = Team.prepare(snap, BD);
  const bad = [], noData = [], missingSkin = new Set(), differ = new Set();
  const pickCtx = Axis.prepare(snap, BD, Outfit);
  let applied = 0, pvpN = 0, petPlan = null, lancelotSeen = 0;
  const lancelotBad = [];
  const t0 = Date.now();
  // 默认抽样（每种玩法前 2 篇、每篇前 4 条，PVP 3 组），约 10 秒；--full 全量（约 90 秒）
  const full = process.argv.includes('--full');
  for (const mode of ['fiend', 'guild', 'challenge', 'other', 'pvp']) for (const g of (AX.modes[mode] ?? []).slice(0, full ? Infinity : 2)) {
    const jobs = [];
    if (mode === 'pvp') { for (let a = 0; a < g.axes.length; a++) for (let d = 0; d < g.axes.length; d++) if (a !== d) jobs.push({ pvp: { attack: { index: g.axes[a].index, flip: a % 2 === 0 }, defense: { index: g.axes[d].index, flip: d % 2 === 1 } } }); jobs.length = Math.min(jobs.length, full ? 6 : 3); }
    else for (const a of g.axes.slice(0, full ? Infinity : 4)) jobs.push({ axis: a.index, hints: [], status: '' });
    for (const job of jobs) {
      const label = `${mode}「${g.title.slice(0, 16)}」${job.pvp ? `进攻 ${job.pvp.attack.index} / 防守 ${job.pvp.defense.index}` : `#${job.axis}`}`;
      let r;
      try { r = Team.build(tctx, g, job); } catch (e) { (/没有排轴数据|没有选/.test(e.message) ? noData : bad).push(`${label}：${e.message}`); continue; }
      applied++; if (job.pvp) pvpN++;
      const problems = Team.check(r.plan, snap);
      if (problems.length) bad.push(`${label}：${problems.slice(0, 3).join('；')}`);
      for (const t of r.plan.guide?.teams ?? []) for (const round of t.rounds) for (const a of round) if (a.costumeName === '缺服装') missingSkin.add(`${a.name}（${a.note}）`);
      if (!petPlan && r.plan.guide?.teams?.some(t => t.rounds.some(round => round.some(a => a.pet)))) petPlan = r.plan;
      // 配装认的技能服装要和选轴判定认的是同一套（12-10：马莫尼勒 698749-3「奇迹圣诞」选轴认不出，配装按序号错认成「奇迹海洋」）
      const src = job.pvp ? null : g.axes.find(a => a.index === job.axis);
      if (src && guard(`check ${label}`, () => Axis.check(src, pickCtx, { mode }))) {
        const instOf = new Map([...pickCtx.taken].map(([inst, c]) => [c, String(inst)]));
        for (const t of r.plan.guide?.teams ?? []) t.rounds.forEach((round, ri) => round.forEach((a, ai) => {
          const s = src.battle.teams[t.team - 1]?.rounds?.[ri]?.[ai];
          const want = s?.act === 'skill' && s.code ? instOf.get(s.code) : null;
          if (want && a.costume !== '0' && String(a.costume) !== want) differ.add(`${label} ${a.name} ${s.code}：配装用「${a.costumeName}」，选轴认的是「${pickCtx.costumes.get(s.code)?.skin ?? '?'}」`);
        }));
      }
      // 公会战兰斯洛特行动要原样带进计划（plan.guide.teams[].lancelot[回合]），F10 战斗页据此显示和选技能
      for (const [ti, t] of (src?.battle?.teams ?? []).entries()) {
        if (!t.union) continue;
        lancelotSeen++;
        const want = (t.rounds ?? []).map((_, ri) => t.union[ri]?.skill || '').join('|');
        const got = ((r.plan.guide?.teams ?? []).find(x => x.team === ti + 1)?.lancelot ?? []).map(x => x.skill).join('|');
        if (r.plan.guide?.lancelot !== 1) lancelotBad.push(`${label}：计划没有 lancelot 版本标记`);
        if (want !== got) lancelotBad.push(`${label} 第 ${ti + 1} 队：攻略 ${want}，计划 ${got || '无'}`);
      }
    }
  }
  lancelotBad.length ? fail(`兰斯洛特行动没带进计划：${sample(lancelotBad)}`) : lancelotSeen ? ok(`兰斯洛特行动带进计划（${lancelotSeen} 队，逐回合一致）`) : info('抽样的轴里没有兰斯洛特行动');
  differ.size ? fail(`配装用的技能服装和选轴判定认的不是同一套：${sample([...differ], 6)}`) : ok('配装用的技能服装和选轴判定认的是同一套');
  info(`${full ? '全量' : '抽样（--full 全量）'}配装 ${applied} 次（其中 PVP ${pvpN} 次），用时 ${((Date.now() - t0) / 1000).toFixed(1)} 秒`);
  bad.length ? fail(`按轴配装的计划有问题：${sample(bad, 6)}`) : ok('每条轴生成的计划：装备存在、部位对、专武没给错人、同组不重复、站位和服装都对');
  if (noData.length) info(`${noData.length} 条轴没有排轴数据，不能一键配装：${sample(noData, 3)}`);
  // 召唤物缺出手顺序 / 同回合两个单位同一顺序，自查要拦下来
  if (!petPlan) info('抽样里没有带召唤物的计划，跳过召唤物出手顺序自查用例');
  else {
    const broken = JSON.parse(JSON.stringify(petPlan));
    const round = broken.guide.teams.flatMap(t => t.rounds).find(rd => rd.some(a => a.pet));
    const pet = round.find(a => a.pet), other = round.find(a => !a.pet && Number.isInteger(a.order) && a.order >= 0);
    pet.order = -1;
    const p1 = Team.check(broken, snap);
    if (other) pet.order = other.order;
    const p2 = other ? Team.check(broken, snap) : ['出手顺序重复'];
    p1.some(x => /没有出手顺序/.test(x)) && p2.some(x => /出手顺序重复/.test(x)) ? ok('计划自查能拦下召唤物缺出手顺序、同回合出手顺序重复') : fail(`召唤物出手顺序自查没生效：${sample([...p1, ...p2])}`);
  }
  if (missingSkin.size) info(`计划里标「缺服装」的出手 ${missingSkin.size} 个：${sample([...missingSkin], 6)}`);
}

// ---------- C 服装（bd2-outfit.js isC：「C 服装」页逐套改定位） ----------
head('C 服装（逐套定位）');
guard('C 服装', () => {
  Outfit.setCOverrides({});
  const code = r => `${r[15]}-${r[16]}`;
  const wikiDefault = BD.filter(r => Outfit.isC(r) !== (r[3] === '输出' || r[3] === '生命c'));
  wikiDefault.length ? fail(`没改过时 isC 和 wiki 定位不一致：${sample(wikiDefault.map(r => `${r[0]}「${r[4]}」`))}`) : ok(`没改过时 ${BD.length} 套服装都跟 wiki 定位（输出 / 生命c 算 C）`);
  // 简述提示：「最厚盾辅」像辅助、「光物理主c」「自拐输出皮」像 C、「主c兼连击辅」两样都写不猜
  const hintCase = [['黛安娜', '反乌托邦', false], ['班塔纳', '白雪公主', true], ['尤里', '白雷', true], ['卢班希亚', '印鉴掠夺者', null], ['泰瑞丝', '海滨天使', false]];
  const hintBad = hintCase.filter(([who, skin, want]) => { const r = BD.find(x => x[0] === who && x[4] === skin); return r && Outfit.cHint(r) !== want; });
  hintBad.length ? fail(`定位简述提示不对：${hintBad.map(([w, s, v]) => `${w}「${s}」应为 ${v}`).join('；')}`) : ok('定位简述提示：盾辅 / 辅助像辅助，主c / 输出像 C，自拐不算辅助，两样都写不猜');
  if (!snap) return;
  const AI = require(path.join(ROOT, 'bd2-gearai.js'));
  globalThis.BD2Outfit = Outfit;
  const Team = require(path.join(ROOT, 'bd2-team.js'));
  const panels = AI.loadPanels();
  const matchedNow = Outfit.matchSnapshot(snap).outfits;
  const rowOf = new Map(BD.map(r => [code(r), r]));
  const ownedRows = Object.keys(matchedNow).map(k => rowOf.get(k)).filter(Boolean);
  // ① 把末日第三排第 1 个 C 的全部已拥有服装改成辅助：不再是主C、不进末日 4C、算进欲望之塔辅助抗性
  const actx = Axis.prepare(snap, BD, Outfit);
  const before = Axis.doomPlan(actx);
  const target = before.carry[0];
  if (!target) info('末日之书第三排没人，跳过「改成辅助」用例');
  else {
    const cid = String(target.row[15]);
    const mine = ownedRows.filter(r => String(r[15]) === cid);
    Outfit.setCOverrides(Object.fromEntries(mine.map(r => [code(r), false])));
    const after = Axis.doomPlan(actx);
    const people = AI.profiles(snap, BD, panels);
    const prof = [...people.values()].find(p => p.name === target.who);
    const resist = Axis.supportResist(actx).some(x => x.name === target.who);
    const probs = [after.carry.some(c => String(c.row[15]) === cid) ? '还在末日第三排' : '', prof && prof.role !== 'support' ? `装备分析定位还是 ${prof.role}` : '', prof?.outputs.length ? '还有 C 服装' : '', !resist ? '没进欲望之塔辅助抗性名单' : ''].filter(Boolean);
    probs.length ? fail(`把 ${target.who} 的 ${mine.length} 套服装改成辅助后：${probs.join('；')}`) : ok(`把 ${target.who} 的 ${mine.length} 套服装改成辅助：不再是主C、离开末日第三排、进了辅助抗性名单`);
  }
  // ② 把一套 wiki 写「辅助」的已拥有服装改成 C：装备分析算它主C（输出类），配队用这套时不按辅助配
  const sup = ownedRows.find(r => r[3] === '辅助');
  if (!sup) info('没有 wiki 写辅助的已拥有服装，跳过「改成 C」用例');
  else {
    Outfit.setCOverrides({ [code(sup)]: true });
    const prof = [...AI.profiles(snap, BD, panels).values()].find(p => p.name === sup[0]);
    const tctx = Team.prepare(snap, BD);
    const ch = tctx.charByName.get(sup[0]);
    const role = ch ? Team.defaultRole(tctx, ch, [sup[4]]) : null;
    const probs = [prof?.role !== 'output' ? `装备分析定位是 ${prof?.role}` : '', !prof?.outputs.some(o => o.kind === '输出') ? '没进 C 服装列表' : '', ch && ['support', 'shield'].includes(role) ? `配队还按 ${role} 配` : ''].filter(Boolean);
    probs.length ? fail(`把 ${sup[0]}「${sup[4]}」改成 C 后：${probs.join('；')}`) : ok(`把 ${sup[0]}「${sup[4]}」改成 C：装备分析算主C（输出），配队用这套时按 ${role ?? '—'} 配`);
  }
  // 选轴时 adopt() 会补进 wiki 没收录角色的服装（row 为空），辅助抗性名单要跳过它们（12-07 恶魔城页报错）
  const adopted = Axis.prepare(snap, BD, Outfit);
  adopted.costumes.set('adopt-test', { code: 'adopt-test', row: null, who: '测试', level: 0 });
  if (guard('supportResist（含 wiki 没收录的服装）', () => Axis.supportResist(adopted)) && guard('doomPlan（含 wiki 没收录的服装）', () => Axis.doomPlan(adopted))) ok('辅助抗性 / 末日阵容跳过 wiki 没收录的服装');
  // ③ 清空设定后回到 wiki 默认
  Outfit.setCOverrides({});
  const back = Axis.doomPlan(actx);
  JSON.stringify(back.carry.map(c => c.code)) === JSON.stringify(before.carry.map(c => c.code)) ? ok('清空设定后末日第三排回到原样') : fail('清空 C 服装设定后末日第三排和原来不一样');
});

// ---------- MOD 设置（bd2-modcfg.js + ui/modcfg-zh.js） ----------
head('MOD 设置（BepInEx 配置解析）');
guard('MOD 设置', () => {
  const M = require(path.join(ROOT, 'bd2-modcfg.js'));
  // 固定样例：残留键、空分组名、CRLF / LF 混用、范围与枚举
  const fixture = '## Settings file was created by plugin Demo v1.2\r\n## Plugin GUID: demo.guid\r\n\r\n[]\r\n\r\n# Setting type: Int32\r\n# Default value: 1\r\nVersion = 1\r\n\r\n[A]\r\n\r\n## 说明\r\n# Setting type: Int32\r\n# Default value: 30\r\n# Acceptable value range: From 5 to 60\r\nDelay = 30\r\n\r\n# Setting type: String\r\n# Default value: No\r\n# Acceptable values: Yes, No\r\nFlag = No\n\n[旧分组]\n旧键 = true\n\n[B]\n\n# Setting type: LogLevel\n# Default value: Error\n# Acceptable values: None, Error, Warning, All\n# Multiple values can be set at the same time by separating them with , (e.g. Debug, Warning)\nLevels = Error\n孤儿 = 1\n';
  const p = M.parse(fixture, 'demo.cfg');
  const delay = p.entries.find(e => e.key === 'Delay');
  const problems = [];
  if (p.guid !== 'demo.guid' || p.plugin !== 'Demo' || p.version !== '1.2') problems.push('文件头解析错');
  if (p.entries.length !== 4 || p.orphans.length !== 2) problems.push(`有效 ${p.entries.length} / 残留 ${p.orphans.length}，应为 4 / 2`);
  if (!delay || delay.desc !== '说明' || delay.range?.join() !== '5,60' || delay.def !== '30') problems.push('说明 / 范围 / 默认值解析错');
  if (M.apply(fixture, p.entries.map(e => ({ line: e.line, key: e.key, value: e.value }))) !== fixture) problems.push('原值写回不是逐字节一致');
  const changed = M.apply(fixture, [{ line: delay.line, key: 'Delay', value: '45' }]);
  if (changed.replace('Delay = 45', 'Delay = 30') !== fixture) problems.push('改值动到了别的行');
  let threw = false;
  try { M.apply(fixture, [{ line: delay.line + 1, key: 'Delay', value: '1' }]); } catch { threw = true; }
  if (!threw) problems.push('行号对不上时没有拒绝');
  const cleaned = M.removeOrphans(fixture, 'demo.cfg');
  const q = M.parse(cleaned.text, 'demo.cfg');
  if (cleaned.removed !== 2 || q.orphans.length || q.entries.length !== 4 || cleaned.text.includes('[旧分组]')) problems.push('清理残留结果不对');
  if (!M.normalize(delay, '61').error || M.normalize(delay, '45').value !== '45') problems.push('数字范围校验不对');
  const flag = p.entries.find(e => e.key === 'Flag'), levels = p.entries.find(e => e.key === 'Levels');
  if (!M.normalize(flag, 'Maybe').error || M.normalize(levels, 'Error,Warning').value !== 'Error, Warning') problems.push('枚举 / 多选校验不对');
  problems.length ? fail(`bd2-modcfg.js：${sample(problems)}`) : ok('解析、改值（只动一行）、清理残留、取值校验都正确');

  // 本机游戏配置（只读）：每份都能解析并原样写回；列出对照表没收录的选项
  let gameDir = process.env.BD2_GAME_DIR || '';
  if (!gameDir) { try { gameDir = JSON.parse(fs.readFileSync(path.join(ROOT, 'captures', 'account', 'assistant-status.json'), 'utf8')).gameDir || ''; } catch { } }
  const dir = gameDir && path.join(gameDir, 'BepInEx', 'config');
  if (!dir || !fs.existsSync(dir)) return info('没找到游戏配置目录，跳过真实配置检查');
  globalThis.BD2ModCfgZh = undefined;
  require(path.join(ROOT, 'ui', 'modcfg-zh.js'));
  const ZH = globalThis.BD2ModCfgZh;
  const missing = [], bad = [];
  let total = 0;
  for (const name of fs.readdirSync(dir).filter(f => f.endsWith('.cfg'))) {
    const text = fs.readFileSync(path.join(dir, name), 'utf8').replace(/^﻿/, '');
    const parsed = M.parse(text, name);
    total += parsed.entries.length;
    if (M.apply(text, parsed.entries.map(e => ({ line: e.line, key: e.key, value: e.value }))) !== text) bad.push(name);
    if (!ZH.plugins[parsed.guid]) missing.push(`插件 ${parsed.guid}`);
    for (const e of parsed.entries) {
      const hasZh = ZH.entries[`${parsed.guid}|${e.section}|${e.key}`] || (parsed.guid === 'lynesth.bd2.selectivetitlecall' && ZH.names[e.key]) || /[一-鿿]/.test(e.key);
      if (!hasZh) missing.push(`${parsed.guid} [${e.section}] ${e.key}`);
      else if (e.desc && !/[一-鿿]/.test(e.desc) && !ZH.entries[`${parsed.guid}|${e.section}|${e.key}`]?.desc) missing.push(`${parsed.guid} [${e.section}] ${e.key} 的说明`);
    }
  }
  bad.length ? fail(`这些配置写回后不一致：${sample(bad)}`) : ok(`本机 ${total} 个 MOD 选项都能解析并原样写回`);
  missing.length ? info(`对照表没收录（页面显示英文原文）：${sample(missing)}`) : ok('本机全部 MOD 选项都有中文名');
});

// ---------- 魂之盘记录（bd2-soul.js，助手 0.1.4 写的 captures/account/soul-wager.jsonl） ----------
head('魂之盘记录');
guard('魂之盘记录', () => {
  const SW = require(path.join(ROOT, 'bd2-soul.js'));
  const problems = [];
  let n = 0;
  const L = (e, o = {}) => JSON.stringify({ at: `2026-12-15T13:00:${String(n++).padStart(2, '0')}.000Z`, e, ...o });
  const item = (slot, type, id, o = {}) => [slot, type, id, o.price ?? 5, o.orig ?? 5, o.off ? 1 : 0, o.hold ? 1 : 0, 0];
  const shop1 = [item(1, 1, 10001), item(2, 0, 20001, { price: 2, orig: 4, off: 1 }), item(3, 2, 30001), item(4, 1, 10002)];
  const shop2 = [item(1, 1, 10003), item(2, 0, 20001, { price: 2, orig: 4, off: 1, hold: 1 }), item(3, 1, 10004), item(4, 1, 10005)];
  const play = { d: 11, s: 1, life: 5, coin: 25, season: 3, reload: 0, entered: false };
  const text = [
    L('open', { v: 1, assistant: '0.1.4', client: '1F4C8DDE' }),
    L('shop', { d: 9, s: 4, shop: shop1 }),                                          // 记录开始时已经打到一半的局
    L('giveup', { d: 9, s: 4 }),
    L('main', { regular: 0, reset: false, cleared: [12], play }),
    L('enter', { d: 11, s: 1, play, items: [], deck: [] }),
    L('shop', { d: 11, s: 1, shop: shop1 }), L('shop', { d: 11, s: 1, shop: shop1 }), // 同一家商店重新打开，不重复算
    L('reserve', { d: 11, s: 1, slot: 2, on: true }),
    L('refresh', { d: 11, s: 1, cost: 1, coin: 24, count: 1, shop: shop2 }),          // 锁定的地块留下来，不算新抽的
    L('buy', { d: 11, s: 1, slot: 1, item: [9, 1, 10003, 0], cost: 5, coin: 19 }),
    L('start', { d: 11, s: 1, seed: 77, mode: 1, blue: { deck: [], items: [] }, red: { deck: [], items: [] } }),
    L('fight', { d: 11, s: 1, group: 11, stage: 1, seed: 77, win: false, ticks: 2600, time: 26, blue: [0, 50], red: [6, 50], rng: 9, hp: [[0, 6]] }),
    L('end', { d: 11, s: 1, result: 2, life: 4, next: 1, gain: 10, coin: 29, cleared: false, first: false }),
    L('shop', { d: 11, s: 1, shop: [item(1, 1, 10006), item(2, 1, 10007), item(3, 1, 10008), item(4, 1, 10009)] }),
    L('start', { d: 11, s: 1, seed: 78, mode: 1, blue: { deck: [], items: [] }, red: { deck: [], items: [] } }),
    L('fight', { d: 11, s: 1, group: 11, stage: 1, seed: 78, win: true, ticks: 1200, time: 12, blue: [5, 50], red: [-3, 50], rng: 9, hp: [[5, -3]] }),
    L('end', { d: 11, s: 1, result: 1, life: 4, next: 2, gain: 14, coin: 43, cleared: false, first: false }),
    '{"at":"2026-12-15T13:01:00.000Z","e":"sta',                                       // 正写到一半的最后一行
  ].join('\n');
  const parsed = SW.parse(text);
  if (parsed.bad !== 1 || parsed.events.length !== 17) problems.push(`解析 ${parsed.events.length} 条、坏行 ${parsed.bad}，应为 17 条、1 行`);
  const keys = parsed.events.filter(x => x.e === 'start').map(x => x.at);
  const a = SW.analyze(parsed.events, { battles: { [keys[0]]: { ok: true }, [keys[1]]: { ok: false, note: '时长不同' } } });
  const s = a.stats, run = a.runs.at(-1);
  if (s.runs !== 2 || !a.runs[0].partial || a.runs[0].result !== 'giveup' || run.partial || run.result !== 'open' || run.stage !== 2 || run.life !== 4) problems.push('局的划分（中途开始、放弃、进行中）不对');
  if (s.battles !== 2 || s.wins !== 1 || run.wins !== 1 || run.losses !== 1 || run.refreshCost !== 1 || run.buys !== 1) problems.push('胜负或买卖计数不对');
  if (s.checked !== 2 || s.same !== 1) problems.push('模拟器核对结果没对上');
  if (s.draws !== 15 || s.byType.join() !== '2,11,2') problems.push(`商店抽样 ${s.draws} 件（地块 / 角色 / 装备 ${s.byType.join(' / ')}），应为 15 件、2 / 11 / 2`);
  if (a.losses.length !== 1 || !a.losses[0].sameStage || !a.losses[0].newShop) problems.push('输了之后是否重打同一关没判断对');
  if (!SW.older('0.1.2', SW.MIN_ASSISTANT) || SW.older('0.1.4', SW.MIN_ASSISTANT) || SW.older('0.2.0', SW.MIN_ASSISTANT)) problems.push('助手版本比较不对');
  // 插件写的每一种记录，解析这边都要认得（或明确不需要）
  const src = fs.readFileSync(path.join(ROOT, 'tools', 'SoulWager.cs'), 'utf8'), js = fs.readFileSync(path.join(ROOT, 'bd2-soul.js'), 'utf8');
  const kinds = [...new Set([...src.matchAll(/SoulAdd\("(\w+)"/g)].map(x => x[1]))];
  const unknown = kinds.filter(k => !['items', 'deck', 'save'].includes(k) && !js.includes(`case '${k}'`));
  if (kinds.length < 14 || unknown.length) problems.push(`插件写的记录种类解析没跟上：${unknown.join('、') || `只找到 ${kinds.length} 种`}`);
  const mainInfo = src.split('case "IbMainInfoRequest":')[1]?.split('case "')[0] ?? '';
  if (!mainInfo.includes('r.PvePlayInfo') || mainInfo.includes('r.PvpPlayInfo')) problems.push('魂之盘大厅应只读取 PVE 进度');
  if (/\.Send\(|SendMessage|\.Invoke\(/.test(src)) problems.push('SoulWager.cs 里出现了发送 / 调用游戏函数的代码，记录器必须只读');
  if (!fs.readFileSync(path.join(ROOT, 'tools', 'snapshot.ps1'), 'utf8').includes("'SoulWager.cs'")) problems.push('SoulWager.cs 没加进插件编译脚本');
  problems.length ? fail(`魂之盘记录：${sample(problems)}`) : ok(`局的划分、胜负、商店去重与锁定、重打判断、核对结果合并、坏行跳过都正确；插件 ${kinds.length} 种记录都认得，记录器不发请求`);
  const file = path.join(ACC, 'soul-wager.jsonl');
  if (!fs.existsSync(file)) return info('还没有 captures/account/soul-wager.jsonl：装上助手 0.1.4、打过魂之盘后再核对真实数据');
  const real = SW.parse(fs.readFileSync(file, 'utf8')), m = SW.analyze(real.events);
  real.bad > 1 ? warn(`魂之盘记录有 ${real.bad} 行读不了`) : ok(`真实记录 ${m.stats.runs} 局、${m.stats.battles} 场，胜 ${m.stats.wins} 场，商店抽样 ${m.stats.draws} 件`);
  const odd = m.battles.filter(b => b.reported != null && b.ticks != null && b.reported !== b.win);
  if (odd.length) fail(`有 ${odd.length} 场客户端算的胜负和上报给服务器的不一样，记录器读错了`);
});

// ---------- 魂之盘自动打（tools/SoulAutoCore.cs 流程、tools/SoulAuto.cs 游戏侧、tools/app/SoulDecide.cs 决策接力） ----------
// 整局流程和停手情形由离线用例测（要用游戏程序集，不在仓库里）；这里守住几条不能破的规矩，并核对页面显示
head('魂之盘自动打');
guard('魂之盘自动打', () => {
  const SW = require(path.join(ROOT, 'bd2-soul.js'));
  const problems = [];
  const tool = name => fs.readFileSync(path.join(ROOT, 'tools', name), 'utf8');
  const code = name => tool(name).replace(/\/\/.*$/gm, '');
  const core = code('SoulAutoCore.cs'), game = code('SoulAuto.cs');
  for (const name of ['SoulAutoCore.cs', 'SoulAuto.cs', 'SoulTables.cs']) if (!tool('snapshot.ps1').includes(`'${name}'`)) problems.push(`${name} 没加进插件编译脚本`);
  if (!tool('build-app.ps1').includes('SoulDecide.cs')) problems.push('SoulDecide.cs 没加进终端编译脚本');
  if (/[\u1f00-\u1fff]|UnityEngine|InventoryBattle|BepInEx/.test(core)) problems.push('SoulAutoCore.cs 引用了游戏类型，离线测试就编不了了');
  if (/new\s+Ib\w+Request|\.Send\(/.test(core + game)) problems.push('自动打里出现了自己拼请求的代码：必须走游戏自己的函数');
  if (/BattleResult\s*=(?!=)|OnBattleEnd|InventoryBattleSystem|PrepareBattle\(|TakeDamage/.test(core + game)) problems.push('自动打改了战斗或结算：胜负只能由游戏打完自己报，这里只许读');
  const starts = [...(game + code('DailyRunner.cs') + code('GearAssistant.cs')).matchAll(/StartSoulAuto\(/g)].length;
  // 开始、接着打、放弃、指定大关、从头重打（新开、接着、重新开始）
  const buttons = [...game.matchAll(/GUILayout\.Button\([^\n]*\) StartSoulAuto\("\w*"(?:, SoulAutoCore\.\w+(?:, \w+)*)?\);/g)].length;
  if (buttons !== 7 || starts !== buttons + 3) problems.push(`自动打只能由玩家点按钮开始：找到 ${buttons} 个按钮、${starts} 处调用（含定义一处、终端指令两处）`);
  // 终端按钮的指令：编号用过的、超过 60 秒的都不认，先检查再开始
  const poll = game.slice(game.indexOf('void PollSoulRun()'), game.indexOf('StartSoulAuto("", goal'));
  if (!/nonce == "" \|\| nonce == soulRunNonce\) return;/.test(poll) || !/TotalSeconds\) > 60\) return;/.test(poll) || !poll.includes('"soul-run"')) problems.push('终端指令没有先核对类型、编号和时间');
  // 已通关的大关只有玩家指定大关、从头重打时才再进；不认识的目标不能当普通开始
  if (!/goal != "" && goal != SoulAutoCore\.Pick && goal != SoulAutoCore\.Redo\) \{ soulAuto\.Refuse\(/.test(poll)) problems.push('终端发来不认识的目标时要拒绝');
  if (!/block = soulAuto\.GoalBlock\(goal, group\);\s*if \(block != ""\) \{ soulAuto\.Refuse\(block\); return; \}/.test(game)) problems.push('开始之前没有先查选定的大关能不能打');
  if (!/again && button == [^\n]*\.Rechallenge\)\) throw new SoulHalt/.test(game) || [...core.matchAll(/game\.Enter\(/g)].length !== 1 || !/bool again = Goal != "" && /.test(core)) problems.push('重新挑战已通关的大关只能由玩家指定');
  if (!/case "\/api\/soul-run": if \(request\.Method == "POST"\)/.test(fs.readFileSync(path.join(ROOT, 'tools/app/LocalServer.cs'), 'utf8'))) problems.push('终端没有 /api/soul-run');
  // 去魂之盘只有一条路：先过 TravelBlock，再走游戏自己的 EnterPack，而且只有一处
  if ([...game.matchAll(/\.EnterPack\(/g)].length !== 1 || [...core.matchAll(/game\.Travel\(\)/g)].length !== 1 || !/TravelBlock\(\);\s*if \(why != ""\) throw[\s\S]{0,200}game\.Travel\(\)/.test(core)) problems.push('去魂之盘之前没有先做安全检查，或者不止一处会切地图');
  // 服装破度（强化上限）每次问决策都现读，读不到就整个不带，让决策程序退回 own.txt
  if (!/if \(own != null\) question\["own"\] = own;/.test(core) || !game.includes('JObject CostumeLevels(')) problems.push('问决策时没带上服装破度');
  if (!/var popup = ConfirmPopup\(\);[^\n]*\n\s*return popup != null \? /.test(game)) problems.push('打的过程中弹提示窗时没有停手');
  for (const name of ['GameFieldDefaultUI', 'ConfirmPopup', 'IsHiddenPack', 'BlockBattle']) if (!game.slice(game.indexOf('string TravelBlock()'), game.indexOf('void Travel()')).includes(name)) problems.push(`安全检查里没有 ${name}`);
  // 页面用到的状态字段，插件都要写
  const beat = core.slice(core.indexOf('public JObject Beat()')), used = ['running', 'stopping', 'choice', 'status', 'step', 'level', 'limit', 'done', 'startedAt', 'endedAt', 'play', 'win', 'runs', 'total', 'season', 'session', 'goal', 'group', 'goalText', 'choices', 'redo', 'goals'];
  const lost = used.filter(k => !beat.includes(`"${k}"`));
  if (lost.length) problems.push(`插件心跳没有写：${lost.join('、')}`);
  for (const k of ['hook', 'block', 'nonce']) if (!game.includes(`beat["${k}"]`)) problems.push(`插件心跳没有写：${k}`);
  const at = '2026-12-15T13:00:00.000Z', now = Date.parse(at) + 5000, base = { status: '状态', step: '买第 1 格', level: 0, limit: 5, done: 1, play: { d: 13, s: 4, life: 3, coin: 12 }, win: 0.7, runs: [{ end: at, d: 11, s: 5, how: '通关', wins: 5, losses: 0 }, { end: at, d: 12, s: 3, how: '命用完', wins: 2, losses: 5 }], total: 2 };
  const label = (o, t = now) => SW.auto({ at, soulAuto: { ...base, ...o } }, t);
  const cases = [[{ running: true }, '正在自动打'], [{ running: true, stopping: true }, '正在停止'], [{ choice: true, level: 1 }, '等你选'], [{ level: 2 }, '出问题停了'], [{}, '没在打'], [{ status: '' }, '没开过'], [{ level: 1 }, '停下了'], [{ status: '当前赛季的 5 个大关全部通关' }, '全部通关']];
  for (const [o, want] of cases) if (label(o).label !== want) problems.push(`状态「${label(o).label}」应为「${want}」`);
  const stale = label({ running: true }, now + 120000);
  if (stale.running || stale.label !== '没有更新' || !stale.text.includes('买第 1 格')) problems.push('游戏关掉之后不能还显示正在打');
  if (SW.auto({ at, soulAuto: null }) !== null || SW.auto(null) !== null) problems.push('没有决策程序时不该显示自动打');
  // 停手汇总：每个大关的结果、停在哪
  const tally = { runs: 3, clear: 0, dead: 2, giveup: 1, best: 7, wins: 20, losses: 12 };
  const over = label({ season: { id: 3, groups: [[11, 1], [12, 0], [13, 0]] }, session: { end: at, done: 4, status: '状态', stopped: '第 12 组第 4 关', groups: { 11: { ...tally, clear: 1 }, 12: tally } } });
  if (over.groups.map(g => g.state).join() !== '这次通关,这次没通关,还没打' || over.stopped?.at !== '第 12 组第 4 关' || over.stopped.done !== 4) problems.push(`停手汇总不对：${over.groups.map(g => g.state).join()}`);
  // 以前的通关不能算成这次的；从头重打的进度另外一列；换季后没有名单时不拿上一次的结果来列
  const again = label({ goal: 'redo', goalText: '从头重打', running: true, season: { id: 3, groups: [[11, 1, 1], [12, 1, 1], [13, 1, 1]] }, redo: { groups: [11, 12, 13], done: [11] }, goals: { redo: '', trip: '进度', note: '说明', pick: [[11, ''], [12, '原因']] }, session: { at, done: 2, groups: { 11: { ...tally, clear: 1, again: 1 }, 12: tally } } });
  if (again.groups.map(g => `${g.state}/${g.before ? 1 : 0}/${g.trip}`).join() !== '这次重新通关/0/done,这次没通关/1/left,正在打/1/now') problems.push(`重打的汇总不对：${again.groups.map(g => `${g.state}/${g.before ? 1 : 0}/${g.trip}`).join()}`);
  if (again.goals.pick.get(12) !== '原因' || again.trip.text !== '进度' || !again.trip.open || again.goalText !== '从头重打') problems.push('指定大关和从头重打的状态没读对');
  if (label({ season: null, session: { end: at, groups: { 11: tally } } }).groups.length) problems.push('没有赛季名单时不能拿上一次的结果列大关');
  const before = label({});
  if (before.goals !== null || before.trip !== null || before.choices[0] !== '接着打这一局') problems.push('旧助手没有报的项目要有默认值');
  // 按钮：不能开始时要说得出原因
  const app = { game: { running: true }, plugin: { state: 'on' }, soulDecider: { ready: true, problem: '' } };
  const beatOf = (o = {}, plugin = '助手 0.1.6') => ({ at, plugin, soulAuto: { ...base, block: '', ...o } });
  const controls = [[app, beatOf(), '', true], [null, beatOf(), '本地服务', false], [{ ...app, soulDecider: undefined }, beatOf(), '决策程序', false], [{ ...app, soulDecider: { ready: false, problem: '本机的决策程序不在' } }, beatOf(), '决策程序不在', false],
    [{ ...app, game: { running: false } }, beatOf(), '游戏没开', false], [{ ...app, plugin: { state: 'off' } }, beatOf(), '没连上', false], [app, beatOf({}, '助手 0.1.5'), '0.1.5', false], [{ ...app, soulDecider: { ready: true, problem: '', tables: false } }, beatOf({ block: '正在读' }), '数据表', false], [{ ...app, soulDecider: { ready: true, problem: '', tables: true, info: '/runtime/soul/' } }, beatOf({}, '助手 0.1.10'), '', true],
    [app, beatOf({ block: '现在不在魂之盘赛季时间里' }), '赛季', false], [app, beatOf({ running: true }), '', false]];
  for (const [a, b, want, can] of controls) {
    const c = SW.control(a, b, now);
    if (c.canStart !== can || (want ? !c.reason.includes(want) : c.reason !== '')) problems.push(`按钮状态不对：应${can ? '能' : '不能'}开始、原因含「${want}」，得到「${c.reason}」`);
  }
  if (!SW.control(app, beatOf({ running: true }), now).canStop) problems.push('正在打时应能停止');
  if (SW.control({ ...app, soulDecider: null }, { at, plugin: '助手 0.1.6', soulAuto: null }, now).show) problems.push('没有决策文件夹时整块不该出现');
  // 打法名：几成 = 胜局 / 总局，读不懂就照说读不到；网络没用上时写退回预演（终端日志的同一套规则在 SoulDecide.cs）
  const info = { groups: { 11: { kind: 'sim', round: 0, wins: 60, games: 100 }, 12: { kind: 'net', round: 1, wins: null, games: 0 }, 13: { kind: 'net', round: 2, wins: 188, games: 200 }, 14: { kind: 'net', round: 2, wins: 199.5, games: 200 }, 15: { kind: 'net', round: 3, wins: 1999, games: 2000 }, 16: { kind: 'sim', round: 0, wins: 100, games: 100 } } };
  const names = [[11, null, '预演 · 6 成'], [12, null, '第 1 轮 · 未测'], [13, null, '第 2 轮 · 9.4 成'], [13, { used: { 13: 'brain:a.bin' }, broken: {} }, '第 2 轮 · 9.4 成'], [13, { used: {}, broken: { 13: '文件坏了' } }, '预演（第 2 轮加载失败）'], [13, { used: { 13: 'sim' }, broken: {} }, '预演（第 2 轮没用上）'],
    [14, null, '打法信息读不到'], [15, null, '第 3 轮 · 9.9 成'], [16, null, '预演 · 10 成'], [17, null, '打法信息读不到']];
  for (const [d, live, want] of names) { const got = SW.policy(info, d, live).name; if (got !== want) problems.push(`第 ${d} 组的打法名「${got}」应为「${want}」`); }
  const some = (...d) => SW.listed({ groups: Object.fromEntries(d.map(x => [x, {}])) }).join();
  if (some(13, 11, 12) !== '11,12,13' || some(1, 5, 11) !== '' || SW.listed(null).length || SW.listed({}).length) problems.push('不知道是哪一季时，打法文件里不止一季就不能列大关（「第 1 大关」会出现两次）');
  for (const broken of [null, {}, { groups: [] }, '坏']) if (SW.policy(broken, 13).name !== '打法信息读不到') problems.push('打法文件读不到时不能猜');
  // 赛季那行的关卡组：核对文件是旧赛季的就不能用，第 4 季要写 16～20；开发机上的打法文件里第 16～20 组也要读得出打法名
  const old3 = { season: 3, seasonGroups: [11, 12, 13, 14, 15] };
  if (SW.seasonGroups(4, old3).join() !== '16,17,18,19,20' || SW.seasonGroups(3, old3).join() !== '11,12,13,14,15' || SW.seasonGroups(4, old3, { season: 4, groups: [16, 17, 18, 19, 20].map(d => ({ d })) }).join() !== '16,17,18,19,20' || SW.seasonGroups(0, old3).length) problems.push('赛季那行的关卡组不对（第 4 季应为 16～20）');
  const devInfo = path.join(ROOT, 'captures', 'soulwager', 'fast', 'out', 'policy-info.json');
  if (fs.existsSync(devInfo)) { const di = JSON.parse(fs.readFileSync(devInfo, 'utf8')); for (const d of [16, 17, 18, 19, 20]) if (SW.policy(di, d).lost) problems.push(`开发版打法文件里第 ${d} 组读不出打法名`); }
  if (SW.gateText('第 13 组第 4 关') !== '第 3 大关第 4 关' || [1, 5, 6, 11, 15].map(SW.gate).join() !== '1,5,1,1,5') problems.push('大关的叫法不对');
  // 赛季表登录后才下发，没到就读，游戏会弹错误窗（try/catch 拦不住）：读它的只有 SoulAuto.cs 那两处，而且流程里都先看过界面
  const plugin = fs.readdirSync(path.join(ROOT, 'tools')).filter(f => f.endsWith('.cs')).map(f => [f, fs.readFileSync(path.join(ROOT, 'tools', f), 'utf8')]);
  const uses = re => plugin.flatMap(([f, text]) => (text.match(re) ?? []).map(() => f)).join();
  if (uses(/\.(?:SeasonState|CurrentSeason)\(/g) !== 'SoulAuto.cs,SoulAuto.cs') problems.push(`读赛季表的地方变了：${uses(/\.(?:SeasonState|CurrentSeason)\(/g)}`);
  if (uses(/\.OffSeason\(\)/g) !== 'SoulAutoCore.cs,SoulAutoCore.cs') problems.push(`查休赛的地方变了：${uses(/\.OffSeason\(\)/g)}`);
  const flow = plugin.find(([f]) => f === 'SoulAutoCore.cs')[1];
  // 定时自己跑的两处：先确认登录，再计时、查数据、写文件
  for (const [f, name, reset] of [['GachaLog.cs', 'TickGacha', 'GachaNotReady'], ['Friendship.cs', 'TickFriendship', 'FriendshipNotReady']]) {
    const head = plugin.find(([x]) => x === f)[1].split(`void ${name}()`)[1]?.split('Time.realtimeSinceStartup')[0] ?? '';
    if (!head.includes('!LoggedIn()') || !head.includes(`${reset}(); return;`)) problems.push(`${name} 要先确认登录再计时`);
  }
  if (!/string block = game\.StartBlock\(\);\s*if \(block != ""\) return block;\s*if \(game\.OffSeason\(\)\) return OffSeasonText;\s*Notice\(\);/.test(flow)) problems.push('Block 要先看界面再查赛季');
  if ([...flow.matchAll(/game\.SeasonNow\(\)/g)].length !== 1 || [...flow.matchAll(/\bNotice\(\);/g)].length !== 1) problems.push('查第几季只能在 Block 看过界面之后');
  // 数据表从玩家自己的游戏里导出：登录后才读，先写临时文件再换名
  const tables = code('SoulTables.cs'), tick = tables.split('void TickSoulTables()')[1]?.split('GetTableList')[0] ?? '';
  if (!tick.includes('LoggedIn()') || !tables.includes('WriteAtomic(') || !code('GearAssistant.cs').includes('TickSoulTables')) problems.push('魂之盘数据表要登录后才导出，而且先写临时文件再换名');
  const decide = fs.readFileSync(path.join(ROOT, 'tools/app/SoulDecide.cs'), 'utf8');
  // 玩家看得到的提示里不写开发机才有的路径；打包要带上决策程序，并且过一遍自查（游戏数据表、研究用的文件不能进包）
  const strings = text => (text.replace(/\/\/.*$/gm, '').replace(/'(?:[^'\\]|\\.)'/g, '').match(/"(?:[^"\\]|\\.)*"/g) ?? []).filter(x => /[\u4e00-\u9fff]/.test(x)).join('\n');
  if (/fast|captures[\\/]+soulwager/.test(strings(decide) + strings(tool('SoulAuto.cs')) + strings(tool('SoulTables.cs')))) problems.push('给玩家看的提示里写了开发机才有的路径');
  const pack = tool('package-release.ps1');
  if (!pack.includes('package-check.ps1') || !/tools\\soul\\build\.ps1|'soul\\build\.ps1'|soul\\build\.ps1/.test(pack) || !tool('package-check.ps1').includes('soul-decide.exe')) problems.push('打包脚本没有带上魂之盘决策程序，或没有跑 package-check.ps1');
  for (const text of ['加载失败，第 (\\\\d+|\\\\*) 组改用 sim', '打法信息读不到', '"未测"', '没用上']) if (!decide.includes(text)) problems.push(`终端的打法名规则里没有「${text}」`);
  if (label({}).runs.map(r => r.how + r.cls).join() !== '命用完bad,通关good') problems.push('每局结束方式的顺序或颜色不对');
  problems.length ? fail(`魂之盘自动打：${sample(problems)}`) : ok('自动打只能由玩家点按钮开始（游戏里或终端）、切地图前先查安全、不自己拼请求、不碰结算上报；数据表登录后才导，打包带决策程序并过自查；页面状态、汇总、按钮原因和打法名都对');
});

// ---------- 珍藏集（bd2-collection.js，快照 collection 段） ----------
head('珍藏集');
guard('珍藏集', () => {
  const CL = require(path.join(ROOT, 'bd2-collection.js'));
  const problems = [];
  // 固定样例：增益两满一未满；装备缺 3（商店 / 限时 / 无途径），收集品缺 1（自带途径说明），食谱全齐；角色 / 服装分类不该出现
  const fixture = { generator: '1.3.3', characters: [{ UniqueCharId: 1, name: '甲' }], gear: [], collection: { loaded: true, errors: [],
    buffs: [{ stat: 'AttackPercent', current: 10, max: 10 }, { stat: 'CriticalDamagePercent', current: 5, max: 5 }, { stat: 'HealthPercent', current: 7.025, max: 10 }],
    categories: [
      { key: 'equipment', total: 10, owned: 7, ownedRaw: 7, missing: [
        { Id: 1, refId: 101, name: '短剑', grade: 1, slot: 0, exclusive: 0, sources: [{ title: '公会商店', desc: '公会商店兑换' }] },
        { Id: 2, refId: 102, name: '纪念戒指', grade: 3, slot: 3, exclusive: 1, sources: [{ title: '限时活动', desc: '' }] },
        { Id: 3, refId: 103, name: '旧盔', grade: 2, slot: 2, exclusive: 0, sources: [] }] },
      { key: 'item', total: 4, owned: 3, ownedRaw: 3, missing: [{ Id: 9, refId: 900, Category: 0, name: '古钱币', acquireText: '主线第 3 章', sources: [] }] },
      { key: 'cooking', total: 5, owned: 5, ownedRaw: 5, missing: [] },
      { key: 'character', total: 1, owned: 0, ownedRaw: 0, missing: [{ Id: 1 }] },
    ] } };
  const a = CL.analyze(fixture);
  const eq = a.cats.find(c => c.key === 'equipment');
  if (!a.available) problems.push('样例被判为不可用');
  if (a.cats.some(c => c.key === 'character')) problems.push('角色分类不该出现');
  if (a.cats.map(c => c.key).join() !== 'equipment,item,cooking') problems.push(`分类顺序 ${a.cats.map(c => c.key).join()}`);
  if (Math.abs(eq.pct - 70) > 1e-9 || eq.missing.length !== 3) problems.push('装备百分比 / 缺口数不对');
  if (eq.missing.map(m => m.route).join() !== 'shop,event,unknown') problems.push(`途径分类 ${eq.missing.map(m => m.route).join()}`);
  if (!eq.missing[1].notes.some(n => n.includes('甲专武'))) problems.push('专武没标出角色名');
  if (a.cats.find(c => c.key === 'item').groups[0].key !== '主线第 3 章') problems.push('收集品没按自带途径说明分组');
  if (!a.tips[0]?.text.includes('生命值%') || a.tips[0].text.includes('攻击力%（')) problems.push('增益建议没只提未满的生命值');
  if (CL.pctText(70.8449) !== '70.84%' || CL.pctText(100) !== '100%') problems.push('百分比显示格式（游戏是截断到两位）不对');
  if (CL.analyze({ generator: '1.3.2' }).available || CL.analyze({ collection: { loaded: false } }).available) problems.push('旧快照 / 未加载时没有回退');
  problems.length ? fail(`bd2-collection.js：${sample(problems)}`) : ok('分类、百分比、途径分组、专武标注、增益建议、旧快照回退都正确');

  if (!snap?.collection) return info(`当前快照（采集器 ${snap?.generator ?? '无'}）没有珍藏集数据：装上 1.3.3 插件并重开游戏后再核对`);
  const real = CL.analyze(snap);
  if (!real.available) return warn(`快照里的珍藏集不可用：${real.reason}`);
  const bad = real.cats.filter(c => !(c.total > 0) || c.owned > c.total || c.missing.length !== Math.max(0, c.total - (snap.collection.categories.find(x => x.key === c.key)?.owned ?? 0)));
  bad.length ? fail(`珍藏集计数对不上：${bad.map(c => `${c.name} ${c.owned}/${c.total} 缺 ${c.missing.length}`).join('；')}`) : ok(`珍藏集 ${real.cats.map(c => `${c.name} ${CL.pctText(c.pct)}（差 ${c.missing.length}）`).join('、')}`);
  const noName = real.cats.flatMap(c => c.missing.filter(m => /^#/.test(m.name)).map(m => `${c.name}${m.name}`));
  noName.length ? warn(`没取到名称的条目：${sample(noName)}`) : ok('缺口条目都有名称');
  if (real.errors.length) warn(`采集时的部分失败：${sample(real.errors)}`);
});

// ---------- 抽卡记录（bd2-gacha.js，助手 0.5.5 写的 captures/account/gacha-log.json） ----------
head('抽卡记录');
guard('抽卡记录', () => {
  const GA = require(path.join(ROOT, 'bd2-gacha.js'));
  const problems = [];
  const binom = (n, p, k) => { let c = 1; for (let i = 0; i < k; i++) c = c * (n - i) / (i + 1); return c * p ** k * (1 - p) ** (n - k); };
  // 概率：同概率分两组 = 一组二项分布；不同概率和暴力卷积比
  const r1 = GA.luckOf([{ n: 60, p: 0.03 }, { n: 40, p: 0.03 }], 3);
  if (Math.abs(r1.below - (binom(100, .03, 0) + binom(100, .03, 1) + binom(100, .03, 2))) > 1e-9 || Math.abs(r1.at - binom(100, .03, 3)) > 1e-9) problems.push('同概率分组后和二项分布不一致');
  let pmf = [1];
  for (const [n, p] of [[30, .03], [20, .05]]) {
    const b = [...Array(n + 1)].map((_, j) => binom(n, p, j)), next = Array(pmf.length + n).fill(0);
    pmf.forEach((a, i) => b.forEach((c, j) => { next[i + j] += a * c; }));
    pmf = next;
  }
  const r2 = GA.luckOf([{ n: 30, p: .03 }, { n: 20, p: .05 }], 2);
  if (Math.abs(r2.below - pmf[0] - pmf[1]) > 1e-9 || Math.abs(r2.at - pmf[2]) > 1e-9) problems.push('不同概率合成和暴力卷积不一致');
  const lucky = GA.summarize([{ n: 200, k: 12, p: .03 }]).verdict.text, unlucky = GA.summarize([{ n: 200, k: 2, p: .03 }]).verdict.text;
  if (lucky !== '超级欧皇' || unlucky !== '大非酋') problems.push(`档位：200 抽 12 金 = ${lucky}，2 金 = ${unlucky}`);
  { const v = GA.summarize([{ n: 10, k: 0, p: .03 }]).verdict; if (v.text !== '样本太少' || !v.few) problems.push('期望不到 1 个又没出时应只说样本太少（few 标记让页面不报百分比）'); }

  // 固定样例：UP 池当期 2 次十连（1 金 UP + 1 金歪，十连里 1 个 4★ 是保底给的），开期前 1 抽；装备池十连 UR 是保底给的；没有概率的卡池；已结束的卡池
  const now = 1764700000, day = 86400;
  const c = (id, grade, extra = {}) => ({ type: 11, id, name: `服装${id}`, char: `角色${id}`, grade, ...extra });
  const e = (id, grade, egrade, extra = {}) => ({ type: 10, id, name: `装备${id}`, grade, egrade, ...extra });
  const threes = n => Array.from({ length: n }, (_, i) => c(900 + i, 3));
  const fixture = { kind: 'gacha-log', at: '2026-12-03T12:00:00Z', assistant: '0.5.5', now, mileage: 120,
    active: [{ group: 101, start: now - 3 * day, end: now + 5 * day }, { group: 999, start: now - 20 * day, end: now - day }],
    pools: {
      101: { id: 101, name: '限定招募', type: 1, pickup: 5001, pickupName: '圣诞', pickupChar: '甲', pickupGrade: 5, rates: { c3: .785, c4: .185, c5: .03 }, rateUp: .015, ten: { count: 10 }, pityMax: { c4: 10, c5: 0 }, pityNow: { c4: 3 }, points: 150, exchange: 200 },
      102: { id: 102, name: '装备招募', type: 2, rates: { e33: .88, e44: .1, e54: .02 } },
      103: { id: 103, name: '不明招募', type: 1 },
      999: { id: 999, name: '已结束', type: 1, rates: { c5: .03 } },
    },
    totals: [{ logType: 0, c5p: 3, c5: 2, c4: 30, c3: 165 }, { logType: 3 }],
    logs: [
      { key: 'b', t: now - 7200, group: 101, count: 10, buy: 0, items: [c(6001, 5), ...threes(9)] },
      { key: 'a', t: now - 3600, group: 101, count: 10, buy: 1, cost: [{ name: '钻石', count: 3000 }], items: [{ ...c(5001, 5), name: '圣诞', char: '甲', pickup: true, new: true }, c(4001, 4, { fixed: 'c4' }), ...threes(8)] },
      { key: 'c', t: now - 10 * day, group: 101, count: 1, buy: 1, items: threes(1) },
      { key: 'd', t: now - 5000, group: 102, count: 10, buy: 1, items: [e(7001, 5, 4, { fixed: 'eUR' }), ...Array.from({ length: 9 }, (_, i) => e(7100 + i, 3, 3))] },
      { key: 'x', t: now - 9000, group: 103, count: 10, buy: 1, items: threes(10) },
    ] };
  const a = GA.analyze(fixture, { now });
  const act = a.active?.[0];
  if (!a.available) problems.push('样例被判为不可用');
  else {
    if (a.logs.map(r => r.key).join() !== 'a,d,b,x,c') problems.push(`记录没按时间倒序：${a.logs.map(r => r.key).join()}`);
    if (a.active.length !== 1 || act.group !== 101) problems.push(`当期卡池应只有 101（999 已结束）：${a.active.map(x => x.group).join()}`);
    else {
      if (act.pulls !== 20 || act.topCount !== 2 || act.upCount !== 1 || act.offRate !== 1) problems.push(`当期截取：抽 ${act.pulls} 金 ${act.topCount} UP ${act.upCount} 歪 ${act.offRate}（应 20 / 2 / 1 / 1）`);
      if (act.pity.length !== 0) problems.push('保底上限不超过一次十连时不该显示保底进度');
      if (act.exchangeLeft !== 50 || act.free !== 10) problems.push(`点数 / 免费：还差 ${act.exchangeLeft}、免费 ${act.free}`);
    }
    const cs = a.overall.costume.top;
    if (cs.n !== 20 || cs.k !== 2 || Math.abs(cs.expected - .6) > 1e-9 || cs.skipped !== 10) problems.push(`服装自然抽：n ${cs.n} k ${cs.k} 期望 ${cs.expected} 跳过 ${cs.skipped}（应 20 / 2 / 0.6 / 10：保底那抽不算、没概率的卡池跳过）`);
    const up = a.overall.costume.up;
    if (!up || up.n !== 20 || up.k !== 1 || Math.abs(up.expected - .3) > 1e-9) problems.push(`UP：n ${up?.n} k ${up?.k}`);
    const eq = a.overall.equip;
    if (eq.topCount !== 1 || eq.forcedTops !== 1 || eq.top.n !== 9 || eq.top.k !== 0 || eq.top.verdict.text !== '样本太少') problems.push(`装备：金 ${eq.topCount} 保底 ${eq.forcedTops} 自然 ${eq.top.n}/${eq.top.k} ${eq.top.verdict.text}`);
    const life = a.lifetime;
    if (life.length !== 1 || life[0].n !== 200 || life[0].top !== 5 || life[0].rate !== .03 || Math.abs(life[0].actual - .025) > 1e-12) problems.push(`生涯统计：${JSON.stringify(life.map(x => [x.n, x.top, x.rate, x.actual]))}`);
    if (GA.itemLabel(fixture.logs[1].items[0]) !== '甲·圣诞' || GA.tierOf(e(1, 5, 4)) !== 5 || GA.tierOf(e(1, 3, 3)) !== 4) problems.push('显示名 / 星级档不对');
  }
  if (GA.analyze(null).available || GA.analyze({ kind: 'friendship' }).available) problems.push('没有文件 / 类型不对时没有回退');
  // 游戏真实文件的时间是毫秒（LogTime / 日程 StartTime、EndTime），now 是秒：两种单位混着也要截对当期（12-03 的 bug：当期卡池全被当成没开）
  {
    const msFix = { ...fixture, active: [...fixture.active.map(x => ({ ...x, start: x.start * 1000, end: x.end * 1000 })), { group: 998, start: 0, end: 0 }],
      pools: { ...fixture.pools, 998: { id: 998, name: '（不使用）', type: 1 } }, logs: fixture.logs.map(l => ({ ...l, t: l.t * 1000 })) };
    for (const nowArg of [now, now * 1000]) {
      const m = GA.analyze(msFix, { now: nowArg });
      const x = m.active?.[0];
      if (m.active?.length !== 1 || x.group !== 101 || x.pulls !== 20 || Math.abs(x.leftDays - 5) > 1e-6) problems.push(`毫秒时间（now=${nowArg}）：当期 ${m.active?.map(y => `${y.group}:${y.pulls}`).join()} 剩 ${x?.leftDays} 天（应只有 101、20 抽、剩 5 天；「（不使用）」不算）`);
    }
  }
  // 出金时间线：101 先是开期前的 c（1 抽，没出）→ b（十连第 1 抽出金，按保底计数口径接着 c 数，隔 2 抽）→ a（下一个十连第 1 抽出 UP），之后垫了 9 抽；装备池那一金是保底给的
  if (act) {
    const tl = act.timeline;
    if (tl.nodes.map(n => n.n).join() !== '10,2' || !tl.nodes[0].up || !tl.nodes[0].isNew || tl.pending !== 9 || tl.blocks.some(b => b.multi)) problems.push(`时间线（当期）：${tl.nodes.map(n => n.n).join()} 已垫 ${tl.pending}（应 10,2、已垫 9、最新一金是 UP + NEW）`);
    const eqTl = a.pools.find(p => p.group === 102)?.timeline;
    if (!eqTl || eqTl.nodes.length !== 1 || !eqTl.nodes[0].forced || eqTl.nodes[0].verdict.text !== '保底' || eqTl.nodes[0].luck != null) problems.push('时间线：保底给的金应标「保底」、不评欧非');
  }
  {
    // 一次十连出两金：物品顺序以 sort 为准（列表里倒着放），间隔 13 抽、5 抽，后面垫 2 抽，归成「十连二金」
    const ten = [c(801, 5, { sort: 7 }), c(802, 5, { sort: 2 }), ...threes(8).map((it, i) => ({ ...it, sort: [0, 1, 3, 4, 5, 6, 8, 9][i] }))];
    const m = GA.analyze({ kind: 'gacha-log', active: [], pools: { 105: { id: 105, name: '双金', type: 1, rates: { c5: .03 } } },
      logs: [{ t: now - 100, group: 105, count: 10, buy: 1, items: ten }, { t: now - 200, group: 105, count: 10, buy: 1, items: threes(10) }] }, { now });
    const tl = m.pools[0]?.timeline;
    const gl = (n, p) => (1 - p) ** n + p * (1 - p) ** (n - 1) / 2;
    if (!tl || tl.nodes.map(n => `${n.item.id}:${n.n}`).join() !== '801:5,802:13' || tl.pending !== 2 || tl.blocks.length !== 1 || tl.blocks[0].label !== '十连二彩')
      problems.push(`时间线（十连二金）：${tl?.nodes.map(n => `${n.item.id}:${n.n}`).join()} 已垫 ${tl?.pending} 组 ${tl?.blocks.map(b => b.label ?? '-').join()}`);
    else if (Math.abs(tl.nodes[1].luck - gl(13, .03)) > 1e-12 || tl.nodes[0].verdict.text !== '欧皇') problems.push(`单金运气：13 抽 ${tl.nodes[1].luck}、5 抽判 ${tl.nodes[0].verdict.text}（应 ${gl(13, .03)}、欧皇）`);
    if (GA.gapLuck(1, .03) < .95 || GA.gapLuck(100, .03) >= .05 || Math.abs(GA.gapLuck(33, .03) - gl(33, .03)) > 1e-12) problems.push('单金运气：1 抽应超级欧皇、100 抽应大非酋');
  }
  {
    // 0.0.3：每日免费招募同一时刻抽完所有卡池，服务器给的先后是乱的；保底计数同一张保底表（fixedId）下同类卡池共用，免费抽也算。
    // 卡池列表顺序 202、301、201、302 → 真实先后：服装 202→201，装备 301→302。文件里同一时刻的顺序故意排成「照旧算法倒过来就错」的样子
    const P = (id, type, extra = {}) => ({ id, name: `池${id}`, type, fixedId: 1, rates: type === 2 ? { e54: .03 } : { c5: .03 }, ...extra });
    const pools = { 201: P(201, 1, { pickup: 1 }), 202: P(202, 1), 301: P(301, 2), 302: P(302, 2), 401: { id: 401, name: '券池', type: 1, rates: { c5: .5 } } };
    const T0 = (now - 3 * day) * 1000, T1 = (now - day) * 1000, Tm = (now - 2 * day) * 1000;
    const one = (t, group, item, extra = {}) => ({ t, group, count: 1, buy: 0, items: [item], ...extra });
    const batch = (t, s = {}) => [one(t, 202, c(1, 3), s[202]), one(t, 201, c(2, 5), s[201]), one(t, 301, e(3, 3, 3), s[301]), one(t, 302, e(4, 5, 4), s[302])];
    const paid = { t: T0, group: 201, count: 10, buy: 1, items: threes(10) };
    const run = (logs, active) => GA.analyze({ kind: 'gacha-log', active: active.map(group => ({ group, start: 0, end: 0 })), pools, logs }, { now });
    const gaps = m => ['costume', 'equip'].map(k => `${m.chains[k]?.timeline.nodes.map(n => n.n).join('/')}+${m.chains[k]?.timeline.pending}`).join(' ');
    const byList = run([...batch(T1), paid], [202, 301, 201, 302]);
    if (gaps(byList) !== '12+0 2+0' || byList.order.inferred !== 1) problems.push(`同秒免费抽按卡池列表排：${gaps(byList)}（应 12+0 2+0：服装 202 先、201 后出彩隔 12 抽；装备 301 先、302 后隔 2 抽）`);
    const bySeq = run([...batch(T1, { 201: { seq: 0 }, 202: { seq: 1 }, 302: { seq: 2 }, 301: { seq: 3 } }), paid], [202, 301, 201, 302]);
    if (gaps(bySeq) !== '11+1 1+1' || bySeq.order.exact !== 1) problems.push(`有 seq 时按 seq：${gaps(bySeq)}（应 11+1 1+1）`);
    // 202 已下架（不在卡池列表里）：从有 seq 的那一批学到它排在 201 后面
    const quiet = [one(Tm, 201, c(5, 3), { seq: 0 }), one(Tm, 202, c(6, 3), { seq: 1 }), one(Tm, 301, e(7, 3, 3), { seq: 2 }), one(Tm, 302, e(8, 3, 3), { seq: 3 })];
    const learned = run([...batch(T1), ...quiet, paid], [201, 301, 302]);
    if (gaps(learned) !== '13+1 4+0' || learned.order.unsure) problems.push(`下架卡池按别的批次推：${gaps(learned)}（应 13+1 4+0、不算推不出；装备那批 301、302 两抽也算进计数）`);
    const lost = run([...batch(T1), paid], [201, 301, 302]);
    if (lost.order.unsure !== 1 || lost.order.unsureAt[0] !== T1) problems.push(`推不出位置又出过彩的批次应记「先后不确定」：${JSON.stringify(lost.order)}`);
    // 各卡池自己的时间线也按链上的间隔（201 那一彩隔 12 抽，含 202 的免费抽）；共用的链不给单个卡池「已垫」；券池（没有保底表）各数各的
    const p201 = byList.pools.find(p => p.group === 201)?.timeline;
    if (p201?.nodes.map(n => n.n).join() !== '12' || p201.pending !== 0 || !p201.shared) problems.push(`卡池时间线按链数：${p201?.nodes.map(n => n.n).join()} 已垫 ${p201?.pending}（应 12、0、shared）`);
    if (GA.chainKey(pools[401], 1, 401) !== 'g401' || GA.chainKey(pools[201], 1, 201) !== GA.chainKey(pools[202], 1, 202) || GA.chainKey(pools[201], 1, 201) === GA.chainKey(pools[301], 2, 301)) problems.push('保底链：券池应各数各的，同保底表同类共用，服装和装备分开');
  }
  problems.length ? fail(`bd2-gacha.js：${sample(problems)}`) : ok('概率（与二项分布、暴力卷积一致）、欧非档位、保底排除、当期截取（秒 / 毫秒都对，「（不使用）」不算）、出金时间线（每金间隔、十连多金成组、保底不评）、同秒免费抽的先后（seq / 卡池列表 / 下架卡池按别的批次推）与跨卡池连数、UP / 歪、生涯统计、无概率卡池跳过都正确');

  // 这期抽不抽：攻略写法 → 目标件数；兑换点数 + 二项分布的把握；各种账号情况下的判定
  const adv = [];
  const T = GA.planTarget;
  for (const [text, min, goal, optional] of [['抽到+3', 3, 3, false], ['+1，+4', 1, 4, false], ['必开图鉴', 0, 0, false], ['不抽或+3', 3, 3, true], ['+0，+2，+4', 0, 4, false]]) {
    const t = T(text);
    if (t.min !== min || t.goal !== goal || t.optional !== optional) adv.push(`「${text}」解析成 ${JSON.stringify(t)}`);
  }
  const pu = .015;
  if (Math.abs(GA.reachProb(1, 100, pu, 0, 0, 1) - (1 - (1 - pu) ** 100)) > 1e-12) adv.push('没有兑换时 1 件的把握应等于 1-(1-p)^n');
  if (GA.reachProb(1, 64, pu, 136, 200, 1) !== 1 || GA.pullsFor(4, pu, 136, 200, 1).sure !== 664) adv.push('兑换保底：136 点再 64 抽应必得、4 件保底应 664 抽');
  { const sparks = 1, k = 3, n = 120; let below = 0; for (let j = 0; j < k; j++) below += binom(n, pu, j); if (Math.abs(GA.reachProb(4, n, pu, 136, 200, 1) - (1 - below)) > 1e-9) adv.push(`120 抽到 4 件：应 = 兑换 ${sparks} 件 + 自然 ≥ 3 件的概率`); }
  const upPool = { id: 3101, name: '限定', type: 1, pickup: 64705, pickupName: '奇迹圣诞', pickupChar: '卡森', rateUp: pu, rates: { c5: .03 }, exchange: 200, points: 136,
    ten: { count: 10, price: 3000, priceType: 3, tickets: [1000] }, one: { count: 1, price: 300, priceType: 3, tickets: [1000] } };
  const eqPool = { id: 4101, name: '专武', type: 2, pickup: 933608, pickupName: '玫瑰精选', pickupChar: '卡森', rateUp: pu, rates: { e54: .03 }, exchange: 100, points: 0, ten: { count: 10, price: 3000, priceType: 3 } };
  const advData = GA.analyze({ kind: 'gacha-log', active: [{ group: 3101, start: 0, end: 0 }, { group: 4101, start: 0, end: 0 }], pools: { 3101: upPool, 4101: eqPool }, logs: [] });
  const wikiRow = ['卡森', '水', '物', '输出', '奇迹圣诞', 'T0', '', '', '', '', '必抽', '+3', '', '3/3/3/3/3/3/3', '3/3/3/3/3/3/3', 700001, 5];
  const planOf = text => ({ id: 1, title: '规划', author: '甲', items: [], note: '值得抽取的专武是卡森专武。', byCode: new Map(text ? [['700001-5', { advice: text, ...T(text) }]] : []) });
  const acct = (diamonds, tickets, level, gear = []) => ({ capturedAt: 'x', resources: { balances: { 免费钻石: diamonds, 付费钻石: 0 }, stacks: [{ Type: 8, Id: 1000, Count: tickets, name: '抽抽乐券' }] },
    costumes: level == null ? [] : [{ Id: 64705, Level: level }], characters: [{ name: '卡森', UniqueCharId: 647 }], gear: gear.map(Id => ({ Id })) });
  const kinds = (account, plan, rows = [wikiRow]) => GA.advise(advData, GA.adviceContext({ snapshot: account, rows, plan })).items.map(x => x.kind).join('/');
  for (const [label, got, want] of [
    ['资源够保底', kinds(acct(300000, 0, null), planOf('抽到+3')), 'pull/maybe'],
    ['资源不够', kinds(acct(30000, 20, null), planOf('抽到+3')), 'try/maybe'],
    ['已到目标、专武已有', kinds(acct(300000, 0, 3, [933608]), planOf('抽到+3')), 'done/done'],
    ['一抽都不够', kinds(acct(0, 0, null), planOf('抽到+3')), 'save/maybe'],
    ['攻略可不抽', kinds(acct(300000, 0, null), planOf('不抽或+3')), 'maybe/maybe'],
    ['谁都没提', kinds(acct(300000, 0, null), { ...planOf(''), note: '' }, []), 'skip/skip'],
  ]) if (got !== want) adv.push(`${label}：${got}（应 ${want}）`);
  const b = GA.budgetOf(upPool, GA.walletOf(acct(30000, 20, null)));
  if (b.total !== 120 || b.ticketPulls !== 20 || b.perPull !== 300) adv.push(`可抽数：${b.total}（券 ${b.ticketPulls}、每抽 ${b.perPull}，应 120 / 20 / 300）`);
  {
    // 券池：手上有对应的券 → 用券；没有 → 不花钻石
    const tPool = { id: 5101, name: '5★服装必得', type: 1, ticket: true, pickup: 0, one: { count: 1, price: 0, priceType: 0, tickets: [1111] }, ten: { count: 10, price: 0, priceType: 0, tickets: [1111] } };
    const tData = GA.analyze({ kind: 'gacha-log', active: [{ group: 5101, start: 0, end: 0 }], pools: { 5101: tPool }, logs: [] });
    const withTicket = n => { const s = acct(0, 0, null); s.resources.stacks.push({ Type: 8, Id: 1111, Count: n, name: '必得券' }); return GA.advise(tData, GA.adviceContext({ snapshot: s, rows: [], plan: null })).items[0]; };
    const t7 = withTicket(7), t0 = withTicket(0);
    if (t7?.kind !== 'ticket' || !/必得券 7 张/.test(t7.text) || t0?.kind !== 'none') adv.push(`券池：有 7 张 → ${t7?.kind}「${t7?.text}」，没有 → ${t0?.kind}（应 ticket / none）`);
  }
  adv.length ? fail(`抽不抽建议：${sample(adv)}`) : ok('抽不抽建议：攻略写法解析、兑换保底与把握、可抽数、各种账号情况的判定都正确');

  // 真实攻略库：最新的抽卡规划文章能不能解析
  try {
    const LIBDIR = path.join(ROOT, 'captures', 'guides', 'lib');
    const pick = GA.pickPlanArticle(JSON.parse(fs.readFileSync(path.join(LIBDIR, 'index.json'), 'utf8')).articles);
    if (!pick) warn('攻略库里没找到抽卡规划文章：抽不抽建议只按 wiki 和本期轴');
    else {
      const plan = GA.parsePlan(JSON.parse(fs.readFileSync(path.join(LIBDIR, `a-${pick.id}.json`), 'utf8')));
      const inWiki = (plan?.items ?? []).filter(x => BD.some(r => `${r[15]}-${r[16]}` === x.code)).length;
      plan?.items.length ? ok(`抽卡规划《${String(pick.title).replace(/\s+/g, ' ')}》：${plan.items.length} 件服装建议（wiki 表收录 ${inWiki} 件，其余是新服装）${plan.note ? '，含专武建议' : ''}`)
        : warn(`抽卡规划《${pick.title}》没解析出服装建议（文章格式变了？）`);
    }
  } catch (e) { warn(`读攻略库抽卡规划出错：${e.message}`); }

  const file = path.join(ACC, 'gacha-log.json');
  if (!fs.existsSync(file)) return info('还没有 captures/account/gacha-log.json：关游戏装上助手 0.5.5、进游戏约 30 秒后再核对真实数据');
  const real = GA.analyze(JSON.parse(fs.readFileSync(file, 'utf8')));
  if (!real.available) return fail(`gacha-log.json 读不了：${real.reason}`);
  ok(`真实记录 ${real.logs.length} 次招募、${real.pullCount} 抽；当期卡池 ${real.active.length} 个；服装 ${real.overall.costume.top.verdict.text}、装备 ${real.overall.equip.top.verdict.text}`);
  const badSum = real.pools.filter(p => p.pool.rateSum != null && Math.abs(p.pool.rateSum - 1) > 0.001).map(p => `${p.pool.name}=${p.pool.rateSum}`);
  badSum.length ? warn(`这些卡池的概率加起来不是 1（奖励表展开可能有问题）：${sample(badSum)}`) : ok('各卡池概率加起来都是 1');
  const noRate = real.pools.filter(p => p.rate == null && p.pulls > 0).map(p => p.pool.name || `#${p.group}`);
  if (noRate.length) warn(`没有出金概率的卡池（不进欧非）：${sample(noRate)}`);
  // 记录按先后连起来数出来的「已垫」应该和游戏自己的保底计数一样；不一样 = 漏了记录，或同秒免费抽排错了（跑 node tools/gacha-reorder.mjs 补先后）
  {
    const lines = [], bad = [];
    for (const [k, label] of [['costume', '服装'], ['equip', '装备']]) {
      const ch = real.chains?.[k];
      if (!ch?.pity) continue;
      (ch.timeline.pending === ch.pity.now ? lines : bad).push(`${label}已垫 ${ch.timeline.pending}${ch.timeline.pending === ch.pity.now ? '' : `（游戏计数 ${ch.pity.now}）`}`);
    }
    const ord = real.order ? `；同秒免费抽 ${real.order.exact} 批有确切先后、${real.order.inferred} 批按卡池列表推、${real.order.unsure} 批推不出` : '';
    if (bad.length) warn(`抽卡记录数出来的已垫和游戏保底计数对不上：${bad.join('、')}${ord}（漏了记录时正常；先后问题跑 node tools/gacha-reorder.mjs）`);
    else if (lines.length) ok(`抽卡记录按先后连起来数，和游戏保底计数一致：${lines.join('、')}${ord}`);
  }
  const noName = real.logs.flatMap(r => r.results.filter(it => !it.name || it.grade == null).map(it => `${it.type}-${it.id}`));
  noName.length ? warn(`没取到名字或星级的出货：${sample([...new Set(noName)])}`) : ok('出货都有名字和星级');
  // 真实快照 + 攻略规划下的当期建议（体检里没有本期选轴结果，只看攻略 / wiki / 资源）
  if (snap && real.active.length) {
    let plan = null;
    try {
      const LIBDIR = path.join(ROOT, 'captures', 'guides', 'lib');
      const pick = GA.pickPlanArticle(JSON.parse(fs.readFileSync(path.join(LIBDIR, 'index.json'), 'utf8')).articles);
      if (pick) plan = GA.parsePlan(JSON.parse(fs.readFileSync(path.join(LIBDIR, `a-${pick.id}.json`), 'utf8')));
    } catch { }
    const advice = GA.advise(real, GA.adviceContext({ snapshot: snap, rows: BD, plan, cidNames: names }));
    const byLabel = new Map();
    for (const x of advice.items) byLabel.set(x.label, (byLabel.get(x.label) ?? 0) + 1);
    const act = advice.items.filter(x => !['done', 'none', 'skip'].includes(x.kind));
    info(`当期建议：${[...byLabel].map(([k, n]) => `${k} ${n}`).join('、')}${act.length ? `；要拿主意的：${act.map(x => `${x.active.pool.name || x.active.group}「${x.label}」可抽 ${x.budget?.total ?? '—'}`).join('；')}` : ''}`);
    const noTickets = advice.items.filter(x => x.active.pool.pickup > 0 && !x.budget?.ticketsKnown).map(x => x.active.pool.name);
    if (noTickets.length) warn(`这些 UP 池没有「能用的招募券」（助手 0.5.5 早期版本写的？）：${sample(noTickets)}`);
  }
});

// ---------- 锻造清单（bd2-craft.js：珍藏集缺口 + 末日空格 → 每件装备搓几次 → 材料对比库存） ----------
head('锻造清单');
guard('锻造清单', () => {
  const CR = require(path.join(ROOT, 'bd2-craft.js'));
  const problems = [];
  const near = (a, b) => Math.abs(a - b) < 1e-9;
  // 概率：单件 5% 期望 20、九成把握 45；两件各 50% 期望 3；四档品质全缺 = 不等概率集卡
  if (!near(CR.expectedDraws([.05]), 20) || !near(CR.expectedDraws([.5, .5]), 3) || CR.quantileDraws([.05], .9) !== 45 || CR.quantileDraws([.05], .5) !== 14) problems.push('集卡期望 / 分位数算错');
  if (CR.expectedDraws([0, .5]) !== Infinity) problems.push('出率为 0 时没返回无穷');
  // 固定样例：UR 盔甲 Y 缺顶级 + 传说，SR 盔甲 X 缺高级，专武 1 件（不详影子，不能锻造）；末日盔甲空 3 格、手部空 5 格
  const rw = (base, probs, grade, slot, name) => probs.map((p, q) => ({ Type: 10, Id: base + q, Count: 1, prob: p, name: `${['', '高级', '顶级', '传说'][q]}${name}`, grade, quality: q, slot, exclusive: 0 }));
  const leather = (id, n, name) => ({ Type: 8, Id: id, Count: n, name });
  const fixture = { generator: '1.3.4', resources: { balances: { 金币: 1e6 }, stacks: [leather(301, 600, '普通皮革'), leather(301, 400, '普通皮革'), leather(311, 10, '高级皮革'), leather(321, 5, '顶级皮革')].map(s => ({ ...s })) },
    collection: { loaded: true, categories: [{ key: 'equipment', missing: [
      { refId: 4103, name: '传说Y', grade: 4, quality: 3, slot: 1, exclusive: 0, sources: [{ title: '', desc: '装备制作' }] },
      { refId: 4102, name: '顶级Y', grade: 4, quality: 2, slot: 1, exclusive: 0, sources: [{ title: '', desc: '装备制作' }] },
      { refId: 3101, name: '高级X', grade: 3, quality: 1, slot: 1, exclusive: 0, sources: [{ title: '', desc: '装备制作' }] },
      { refId: 9001, name: '某专武', grade: 4, quality: 3, slot: 0, exclusive: 7, sources: [{ title: '', desc: '不详影子' }] }] }] },
    crafting: { errors: [], recipes: [
      { Id: 1, name: '', talentLevel: 3, sortOrder: 1, result: { Count: 1 }, dropCount: 1, costs: [leather(311, 2, '高级皮革')], rewards: rw(3100, [.5, .3, .15, .05], 3, 1, 'X') },
      { Id: 2, name: '', talentLevel: 4, sortOrder: 2, result: { Count: 1 }, dropCount: 1, costs: [leather(321, 7, '顶级皮革')], rewards: rw(4100, [.4, .35, .2, .05], 4, 1, 'Y') },
      { Id: 3, name: '', talentLevel: 3, sortOrder: 3, result: { Count: 1 }, dropCount: 1, costs: [leather(311, 2, '高级皮革')], rewards: rw(3400, [.5, .3, .15, .05], 3, 4, 'Z') }],
      alchemy: [
        { Id: 11, costs: [leather(311, 3, '高级皮革')], result: { Type: 8, Id: 321, Count: 1, name: '顶级皮革' } },
        { Id: 12, costs: [leather(301, 5, '普通皮革')], result: { Type: 8, Id: 311, Count: 1, name: '高级皮革' } }] } };
  const doom = { perSlot: [0, 3, 0, 0, 5].map(short => ({ short })) };
  const p = CR.plan(fixture, doom, { basis: 'mean', fillGrade: 3 });
  const row = name => p.rows.find(r => r.name === name);
  if (!p.full) problems.push('完整配方被当成旧快照');
  if (!row('Y') || row('Y').mean !== 21 || row('Y').min !== 2 || row('Y').items.length !== 2) problems.push(`Y 缺顶级 + 传说应期望 21 次（1/.2 + 1/.05 − 1/.25），实际 ${row('Y')?.mean}`);
  if (!row('X') || row('X').mean !== 4 || row('X').doom !== 0) problems.push(`X 缺高级（30%）应期望 4 次，实际 ${row('X')?.mean}`);
  if (!row('Z') || row('Z').doom !== 5 || row('Z').crafts !== 5 || row('Z').items.length) problems.push('手部末日空 5 格应由 SR 配方 Z 补位 5 次');
  if (p.slots[1].extra !== 0 || p.slots[1].fromCollect !== 25) problems.push('盔甲空格应被补珍藏集顺带搓出的 25 件填满');
  if (p.uncraftable.length !== 1 || p.uncraftable[0].sources[0] !== '不详影子') problems.push('专武没归到不能锻造');
  if (p.totals.crafts !== 30) problems.push(`总次数应为 21 + 4 + 5 = 30，实际 ${p.totals.crafts}`);
  // 材料：顶级皮革需 147、有 5 → 缺 142，用 1000 普通皮革最多炼 66 个（66×3 高级 × 5 普通 = 990）→ 仍缺 76；高级皮革需 18、有 10、剩 10 普通皮革再炼 2 → 仍缺 6
  const mat = id => p.materials.find(m => m.Id === id);
  if (mat(321)?.need !== 147 || mat(321)?.short !== 142 || mat(321)?.alchemy?.made !== 66 || mat(321)?.deficit !== 76) problems.push(`顶级皮革炼金补算错：${JSON.stringify({ need: mat(321)?.need, short: mat(321)?.short, made: mat(321)?.alchemy?.made, deficit: mat(321)?.deficit })}`);
  if (mat(311)?.need !== 18 || mat(311)?.alchemy?.made !== 2 || mat(311)?.deficit !== 6) problems.push(`高级皮革算错：${JSON.stringify({ need: mat(311)?.need, made: mat(311)?.alchemy?.made, deficit: mat(311)?.deficit })}`);
  // 直接库存覆盖率 / 炼金补足统计（#10）
  if (p.totals.directShort !== 2 || p.totals.needAlchemy !== 2) problems.push(`directShort / needAlchemy 算错：${JSON.stringify({ directShort: p.totals.directShort, needAlchemy: p.totals.needAlchemy })}`);
  if (!near(p.totals.directCoverage, 5 / 147) || !near(p.totals.coverage, 71 / 147)) problems.push(`directCoverage / coverage 算错：${JSON.stringify({ directCoverage: p.totals.directCoverage, coverage: p.totals.coverage })}`);
  // 炼金后刚好够的情况：directShort > 0, short === 0, coverage === 1, directCoverage < 1
  const alFull = CR.plan({ ...fixture, resources: { balances: { 金币: 1e6 }, stacks: [leather(301, 5000, '普通皮革'), leather(311, 10, '高级皮革'), leather(321, 5, '顶级皮革')] } }, doom, { basis: 'mean', fillGrade: 3 });
  if (alFull.totals.short !== 0 || alFull.totals.directShort !== 2 || alFull.totals.needAlchemy !== 2 || !near(alFull.totals.coverage, 1) || !(alFull.totals.directCoverage < 1)) problems.push(`炼金后可补足口径不对：${JSON.stringify({ short: alFull.totals.short, directShort: alFull.totals.directShort, needAlchemy: alFull.totals.needAlchemy, directCoverage: alFull.totals.directCoverage, coverage: alFull.totals.coverage })}`);
  const p90 = CR.plan(fixture, doom, { basis: 'p90', fillGrade: 3 });
  if (!(p90.totals.crafts > p.totals.crafts)) problems.push('九成把握的次数没比期望多');
  // 旧快照：只有 catalog 的 UR 传说出率，其他品质挂到同名配方上但不计次数
  const old = CR.plan({ generator: '1.3.3', resources: { stacks: [], balances: {} }, catalog: [{ Id: 4103, Grade: 4, QualityType: 3, SlotType: 1, name: '传说Y', recipeId: 2, craftOdds: { prob: .05 }, costs: [leather(321, 7, '顶级皮革')] }],
    collection: fixture.collection }, { perSlot: [] }, {});
  if (old.full || old.rows[0]?.mean !== 20 || old.rows[0]?.unknownItems.length !== 1 || old.unknown.length !== 1) problems.push('旧快照回退不对（应只算传说 20 次，顶级 Y 挂配方待采集，X 列入待采集）');
  // 补装备图鉴：便宜的先做、按上限封顶、材料按顺序扣、天赋等级不够的锁住；计划带上图鉴行号，插件据此集齐就停
  const book = structuredClone(fixture);
  book.collection.categories[0].missing.forEach((m, i) => { m.Id = 700 + i; });
  book.crafting.talent = { level: 4, name: '测试', catalyst: [3, 5, 10, 18, 28], batch: 10 };
  const cx = CR.codex(book, {});
  const [cX, cY] = cx.rows;
  if (cx.rows.map(r => r.name).join() !== 'X,Y') problems.push(`补图鉴应先做便宜的 X 再做 Y：${cx.rows.map(r => r.name)}`);
  if (cX?.want !== 7 || cX?.can !== 5 || cX?.potion !== 10) problems.push(`X 九成把握应 7 次、库存够 5 次、每次 10 个天赋神药：${cX?.want} / ${cX?.can} / ${cX?.potion}`);
  if (cY?.can !== 0 || cY?.lack[0]?.short !== 2 || cx.totals.blocked !== 1) problems.push(`Y 差 2 张顶级皮革做不了：${JSON.stringify(cY?.lack)}`);
  if (cx.totals.potion !== 7 * 10 + cY.want * 18) problems.push(`天赋神药合计不对：${cx.totals.potion}`);
  if (CR.codex(book, { grades: [4] }).rows.filter(r => r.on).map(r => r.name).join() !== 'Y' || CR.codex(book, { off: [2] }).rows.find(r => r.name === 'Y').on) problems.push('补图鉴的品阶 / 勾选没生效');
  book.crafting.talent.level = 3;
  const low = CR.codex(book, {});
  if (!low.rows.find(r => r.name === 'Y').locked || low.totals.recipes !== 1) problems.push('锻造天赋不够的配方没锁住');
  const cp = CR.codexPlan(cx, 'T');
  if (cp.kind !== 'craft-codex' || cp.items.length !== 2 || cp.items[1].targets.map(x => x.book).sort().join() !== '700,701') problems.push(`补图鉴计划不对：${JSON.stringify(cp).slice(0, 200)}`);
  const rare = CR.codex({ ...book, crafting: { ...book.crafting, recipes: book.crafting.recipes.map(r => ({ ...r, rewards: r.rewards.map(w => ({ ...w, prob: w.prob / 50 })) })) } }, {});
  if (rare.rows.some(r => r.want > CR.CODEX_CAP) || !rare.rows.some(r => r.capped)) problems.push('补图鉴没按上限封顶');
  // 自定义装备制作（装备分析 → 装备制作）：保留门槛、预计次数、材料汇总、impossible 过滤、customPlanJson
  const customSnap = structuredClone(fixture);
  customSnap.crafting.talent = { level: 4, name: '测试', catalyst: [3, 5, 10, 18, 28], batch: 10 };
  customSnap.crafting.recipes.push({ Id: 9, name: '', talentLevel: 1, sortOrder: 9, result: { Count: 1 }, dropCount: 1, costs: [leather(301, 2, '普通皮革')], rewards: rw(2100, [.6, .4], 2, 1, 'R盾') });
  const cAll = CR.customPlan(customSnap, { items: [{ recipeId: 2, count: 10 }], keepQuality: -1, batchSize: 10 });
  if (cAll.rows.length !== 1 || cAll.rows[0].hitProb !== 1 || cAll.rows[0].estCrafts !== 10 || cAll.totals.estCrafts !== 10 || cAll.totals.targetKept !== 10) problems.push(`customPlan 全保留算错：${JSON.stringify(cAll.totals)}`);
  const cAllJson = CR.customPlanJson(cAll, { keepQuality: -1, batchSize: 10 }, 'T1');
  if (cAllJson.kind !== 'craft-plan' || cAllJson.mode !== 'custom' || cAllJson.keepQuality !== -1 || cAllJson.batchSize !== 10 || cAllJson.items[0]?.crafts !== 10 || cAllJson.items[0]?.targetKept !== 10) problems.push(`customPlanJson 全保留格式不对：${JSON.stringify(cAllJson)}`);
  const cLeg = CR.customPlan(customSnap, { items: [{ recipeId: 2, count: 10 }, { recipeId: 9, count: 5 }], keepQuality: 3, batchSize: 10 });
  const rY = cLeg.rows.find(r => r.recipe.id === 2), rLow = cLeg.rows.find(r => r.recipe.id === 9);
  if (!rY || !near(rY.hitProb, 0.05) || rY.estCrafts !== 200 || rY.impossible) problems.push(`customPlan 仅传说 Y 概率/次数错：${JSON.stringify({ hitProb: rY?.hitProb, estCrafts: rY?.estCrafts, impossible: rY?.impossible })}`);
  if (!rLow || !rLow.impossible || rLow.estCrafts !== 0) problems.push(`customPlan 仅传说下最高高级 R盾 应标 impossible：${JSON.stringify({ impossible: rLow?.impossible, estCrafts: rLow?.estCrafts })}`);
  const cLegMat = cLeg.materials.find(m => m.Id === 321);
  if (cLegMat?.need !== 1400 || cLeg.totals.recipes !== 1 || cLeg.totals.targetKept !== 10 || cLeg.totals.estCrafts !== 200) problems.push(`customPlan 材料/统计不对：${JSON.stringify({ need: cLegMat?.need, totals: cLeg.totals })}`);
  const cLegJson = CR.customPlanJson(cLeg, { keepQuality: 3, batchSize: 10 }, 'T2');
  if (cLegJson.keepQuality !== 3 || cLegJson.batchSize !== 10 || cLegJson.items.length !== 1 || cLegJson.items[0].recipeId !== 2 || cLegJson.items[0].targetKept !== 10) problems.push(`customPlanJson 应过滤 impossible：${JSON.stringify(cLegJson)}`);
  // 配方按品质统计背包已有件数与穿戴数（含重复 reward Id 去重）
  const ownSnap = { gear: [{ Id: 4102, owner: '1' }, { Id: 4102, owner: '0' }, { Id: 4103, owner: '2' }, { Id: 3101, owner: '0' }] };
  const ownIdx = CR.ownedIndex(ownSnap);
  const ownY = CR.recipeOwned(ownIdx, cLeg.allRecipes.find(r => r.id === 2));
  if (ownY.total !== 3 || ownY.worn !== 2 || ownY.byQuality.find(q => q.quality === 2)?.count !== 2 || ownY.byQuality.find(q => q.quality === 3)?.count !== 1) problems.push(`recipeOwned 统计错：${JSON.stringify(ownY)}`);
  // #gear/craft 路由与重定向、view-doom 移除 craft
  const appJs = fs.readFileSync(path.join(ROOT, 'ui', 'app.js'), 'utf8');
  const doomJs = fs.readFileSync(path.join(ROOT, 'ui', 'view-doom.js'), 'utf8');
  const colJs = fs.readFileSync(path.join(ROOT, 'ui', 'view-collection.js'), 'utf8');
  if (!/'doom\/craft': 'gear\/craft'/.test(appJs) || !/'gear\/doom-craft': 'gear\/craft'/.test(appJs)) problems.push('ui/app.js 缺少 doom/craft 或 gear/doom-craft 到 gear/craft 的重定向');
  if (/\['craft',/.test(doomJs) || /craft-status\.json/.test(doomJs)) problems.push('ui/view-doom.js 仍残留 craft 子页签或轮询');
  if (!/装备分析 → 装备制作/.test(colJs)) problems.push('ui/view-collection.js 未更新说明文案为「装备分析 → 装备制作」');
  // 插件 DailyCraft.cs 保留门槛、单次个数与自动分解安全校验
  const craftCs = fs.readFileSync(path.join(ROOT, 'tools', 'DailyCraft.cs'), 'utf8');
  if (!/int craftKeepQuality = -1/.test(craftCs) || !/int craftBatchSize = 0/.test(craftCs)) problems.push('DailyCraft.cs 缺少 craftKeepQuality 或 craftBatchSize 字段');
  if (!/IEnumerator CraftFilterAndBreak\(/.test(craftCs) || !/!beforeGear\.Contains\(g\.InvenIndex\)/.test(craftCs) || !/table\.PrivateUniqueCharId != 0/.test(craftCs) || !/g\.LockFlag == 0 && g\.KeepFlag != 1 && g\.UseChar == 0/.test(craftCs) || !/meltSelfSend = true/.test(craftCs)) problems.push('DailyCraft.cs CraftFilterAndBreak 缺少新增过滤或专武/锁定/meltSelfSend 安全校验');
  if (!/craftKeepQuality >= 0/.test(craftCs) || !/return item\.Kept >= item\.Want;/.test(craftCs)) problems.push('DailyCraft.cs CraftDone 未按达标件数 item.Kept >= item.Want 停止');
  // 旧助手不认 craft-codex（不会把上限当要做的次数）；本地服务和新助手都认
  const serverCs = fs.readFileSync(path.join(ROOT, 'tools', 'app', 'LocalServer.cs'), 'utf8');
  if (!craftCs.includes('CraftBook(false).Count == 0')) problems.push('读不到装备图鉴时没停下（会一直做到上限）');
  if (!craftCs.includes('"craft-codex"') || !serverCs.includes('"craft-codex"')) problems.push('插件或本地服务不认 craft-codex');
  problems.length ? fail(`bd2-craft.js：${sample(problems)}`) : ok('集卡期望 / 分位数、配方选择、末日补位、材料与多层炼金、旧快照回退、补装备图鉴、自定义制作与自动分解安全校验都正确');

  if (!snap?.collection?.loaded) return info('当前快照没有珍藏集数据，跳过真实数据核对');
  const AI = require(path.join(ROOT, 'bd2-gearai.js'));
  const realDoom = AI.doomLoadout(snap, AI.profiles(snap, BD, AI.loadPanels()), { ...AI.DEFAULTS });
  const real = CR.plan(snap, realDoom, { basis: 'mean' });
  const text = JSON.stringify(real.totals) + JSON.stringify(real.materials.map(m => [m.need, m.have, m.short, m.deficit]));
  /NaN|null/.test(text) ? fail(`锻造清单结果里有 NaN：${text.slice(0, 200)}`) : ok(`锻造清单（${real.full ? '完整配方' : '旧快照只有 UR 传说'}）：共 ${real.totals.crafts} 次（珍藏集 ${real.totals.collect}、末日 ${real.totals.doom}），缺 ${real.totals.short} 种材料，不能锻造 ${real.totals.uncraftable} 件，待采集 ${real.totals.partial} 件`);
  const sum = real.materials.reduce((s, m) => s + m.need, 0), expect = real.rows.reduce((s, r) => s + r.crafts * r.recipe.costs.reduce((x, c) => x + c.Count, 0), 0);
  sum === expect ? ok('材料总量 = Σ 次数 × 单次材料') : fail(`材料总量 ${sum} 与按配方算的 ${expect} 对不上`);
  if (!real.full) return info(`快照（采集器 ${snap.generator}）没有完整锻造配方：装上 1.3.4 插件、重开游戏后再核对出率`);
  const odd = (snap.crafting.recipes ?? []).filter(r => (r.rewards ?? []).length && Math.abs(r.rewards.reduce((s, w) => s + w.prob, 0) - 1) > 1e-6).map(r => `${r.Id}`);
  odd.length ? warn(`这些配方出率加起来不是 100%（可能一次出多件，次数会算多）：${sample(odd)}`) : ok(`${snap.crafting.recipes.length} 个锻造配方出率都合计 100%`);
  const lost = real.uncraftable.filter(i => i.sources.some(s => /制作|锻造/.test(s))).map(i => i.name);
  lost.length ? warn(`标着「装备制作」却没找到配方的缺口：${sample(lost)}`) : ok('标着「装备制作」的缺口都找到了配方');
  if (real.errors.length) warn(`锻造配方采集时的问题：${sample(real.errors)}`);
});

// ---------- 跑商 / 跑图：标题界面不读账号数据（12-19 实机：标题弹「Data not found exception. (UserInfo, id:0)」） ----------
// 游戏的 GetPackState 对没拥有的卡带会查 ContentOpen（断言 UserInfo），没登录时弹错误窗；定时读取要先过 TradeCanRead（已载入 + 已登录 + 在野外）
head('跑商标题界面守卫');
guard('跑商标题界面守卫', () => {
  const read = f => fs.readFileSync(path.join(ROOT, 'tools', f), 'utf8');
  const runner = read('TradeRunner.cs'), map = read('MapRun.cs'), game = read('TradeGame.cs'), problems = [];
  for (const [f, src] of [['TradeRunner.cs', runner], ['MapRun.cs', map], ['TradeGame.cs', game], ['TradeTalent.cs', read('TradeTalent.cs')], ['TradeData.cs', read('TradeData.cs')]])
    if (/ὣὨὭὫὠὮὯὥὤὬὢ\(/.test(src)) problems.push(`${f} 还在调游戏的 GetPackState（标题界面会弹窗），改用 TradePackMovable`);
  if (!/bool TradeCanRead\(\) \{ return gameReady && LoggedIn\(\) && TradeData\.GameReady\(\); \}/.test(game)) problems.push('TradeCanRead 不再同时要求 已载入 + 已登录 + 在野外');
  if (!/if \(!tradeRunning && TradeCanRead\(\) && now >= tradeNextPreview\)/.test(runner)) problems.push('30 秒预览没先过 TradeCanRead');
  if (!/void MapPreview\(\)\s*\{\s*if \(!TradeCanRead\(\)\) return;/.test(map)) problems.push('MapPreview 开头没先过 TradeCanRead');
  if (/gameReady \? Trade(Crystal|Gold|ServerNow)\(\)/.test(runner)) problems.push('状态文件还在只看 gameReady 就读结晶 / 金币 / 服务器时间');
  if (!/if \(!tradeStatusSeeded\) TradeSeedStatus\(\);/.test(runner)) problems.push('启动后没先接上旧状态（会用空值覆盖上次的好数据）');
  if (!/t\.Year < 2020 \? ""/.test(map)) problems.push('MapWeek 没挡住没登录时的 1970 年');
  problems.length ? fail(`标题界面会读账号数据：${sample(problems)}`) : ok('跑商 / 跑图的定时读取先确认已登录、在野外；不再调 GetPackState；状态文件不被空值覆盖');
});

// ---------- 卡带库：助手自己临时打开没进过的卡带库（12-19，0.1.31），不再要主人一张张进卡带 ----------
head('卡带库自动读取');
guard('卡带库自动读取', () => {
  const read = f => fs.readFileSync(path.join(ROOT, f), 'utf8');
  const data = read('tools/TradeData.cs'), map = read('tools/MapRun.cs'), runner = read('tools/TradeRunner.cs'), view = read('ui/view-trade.js'), problems = [];
  const w = data.match(/internal static string WithPack\(int packId, Action read\)([\s\S]*?)\n    \}/)?.[1] ?? '';
  if (!w) problems.push('TradeData.cs 没有 WithPack');
  else {
    const exists = w.indexOf('File.Exists(file)'), load = w.indexOf('ὨὬὤὠὨὮὢὢὣὭὫ.ὣὠὨὢὣὨὪὥὡὡὠ(packId, null)');
    if (exists < 0 || load < 0 || exists > load) problems.push('WithPack 没在打开前先确认库文件在（文件不在时 SQLite 会新建空库）');
    if (!/finally[\s\S]*DisconnectionDB\(name\)[\s\S]*dict\.Remove\(name\)/.test(w)) problems.push('WithPack 读完没关库、没从连接表删掉（游戏状态和读之前不一样）');
    if (!/ServerGameData/.test(w)) problems.push('WithPack 没确认游戏从补丁目录读数据');
    if (/yield/.test(w)) problems.push('WithPack 里不能等帧（开库到关库要在同一帧）');
  }
  if (/进过对应卡带后自动补上/.test(data)) problems.push('还在写「进过对应卡带后自动补上」');
  const cache = read('tools/PackCache.cs');
  if (!/TradeData\.WithPack\(pack, \(\) => \{ scanned = Scan\(pack, maps\); \}\)/.test(cache)) problems.push('PackCache 扫描没走 WithPack');
  const get = cache.match(/internal static JObject Get\([\s\S]*?\n    \}/)?.[0] ?? '';
  if (!/if \(e != null \|\| why == "未解锁"\) return e;/.test(get)) problems.push('PackCache.Get 对未解锁卡带没直接返回（会打开未解锁卡带的库）');
  if (!/Application\.version/.test(cache) || !/LastWriteTimeUtc/.test(cache) || !/MaxAgeDays = 7/.test(cache)) problems.push('缓存的数据版本标识不全（游戏版本 / 库文件名 / 大小 / 修改时间）或不是 7 天重扫');
  const absorbPart = data.match(/var absorbOut = new List<object>\(\);([\s\S]*?)吸收 \/ 偷窃表读取失败/)?.[1] ?? '';
  if (!absorbPart || /WithPack|ὣὠὨὢὣὨὪὥὡὡὠ|PackCache\.Get\(/.test(absorbPart)) problems.push('TradeData 的采集里还在直接开卡带库（应只读缓存）');
  if (!/PackCache\.Peek\(packId, out why\)/.test(data)) problems.push('吸收 / 偷窃表没改用缓存');
  if (!/PackCache\.Peek\(pack, out why\)/.test(map) || /TradeData\.WithPack/.test(map)) problems.push('跑图进度没改用缓存（或还在直接开库）');
  if (!/if \(!PackCache\.Unlocked\(pid\)\) continue;/.test(runner) || !/PackCache\.Get\(pid, null, out why\)/.test(runner)) problems.push('偷窃 NPC（TradeStealPacks）没跳过未解锁 / 没改用缓存');
  if (!/try \{ MapPackTick\(\); \}/.test(runner)) problems.push('没接上每秒扫一张卡带');
  // 12-19 实机：扫描只遍历跑图目标里的卡带，停在 33 张，另外 46 张已解锁卡带的图要扫过才知道（鸡生蛋）
  const tick = map.match(/void MapPackTick\(\)([\s\S]*?)\n    \}/)?.[1] ?? '';
  if (!/var all = PackCache\.AllPacks\(\);/.test(tick) || !/foreach \(int p in all\)/.test(tick) || /targets\.Select\(t => t\.Pack\)\.Distinct\(\)/.test(tick)) problems.push('扫描没遍历全部已解锁卡带（跑图目标外的已解锁卡带不会被扫）');
  if (!/foreach \(var e in PackCache\.Cached\(\)\)/.test(map)) problems.push('跑图目标没用扫出来的图补全');
  if (!/mapTargetsChanges == PackCache\.Changes/.test(map)) problems.push('扫到新卡带后跑图目标不会刷新');
  if (!/scanned\["empty"\] =/.test(cache) || !/无材料 "/.test(map)) problems.push('没有「无材料」记录或全部扫完的日志');
  if (!/PackCache\.Stats\(PackCache\.AllPacks\(\)\)/.test(map)) problems.push('跑图页的卡带统计没按全部卡带算');
  // 12-19 主人：「扫描几个之后自动更新, 或者换成进度条, 看着太丑了」
  const tv = fs.readFileSync(path.join(ROOT, 'ui', 'view-trade.js'), 'utf8');
  if (!/function packScanLine/.test(tv) || !/卡带材料扫描中/.test(tv) || !/App\.watch\(\['trade-data\.json'/.test(tv)) problems.push('扫描中没有进度条或不会自动刷新');
  if (/已解锁卡带的材料还没扫到/.test(data)) problems.push('扫描进度又写进了 errors（页面会出一大段编号）');
  if (!/failed\.Add\(new \{ pack = packId/.test(data)) problems.push('扫失败的卡带没有单独列出');
  // 随机价种子只由服务器在开商店时给：按服务器日期存档，同日重开沿用
  if (!/shop-seed\.json/.test(data) || !/savedSeedDay == day/.test(data)) problems.push('当天种子没有存档沿用');
  if (!/'PackCache\.cs'/.test(read('tools/snapshot.ps1'))) problems.push('PackCache.cs 没加进编译清单');
  if (!/return readOpen \? new\[\] \{ co, ct, oo, ot, wo, wt \} : new\[\] \{ -1, ct, -1, ot, -1, wt \};/.test(cache)) problems.push('别的卡带的已开 / 已拿 / 已激活传送点不该读（不发请求读到的是空表），要返回 -1 沿用旧值');
  if (!/PackCache\.Progress\(entry, pack, map, current\)/.test(map) || !/"openKnown"\] == false\) return -1;/.test(map)) problems.push('跑图进度没区分当前卡带 / 别的卡带的已开数（会用 0 覆盖真实进度）');
  if ((cache.match(/HasTable\(/g) ?? []).length < 5) problems.push('扫描前没探测表在不在（缺表时游戏查询会弹窗）');
  if (/ὫὩὦὮὠὩὠὣὮὯὪ/.test(cache.replace(/\/\/.*$/gm, ''))) problems.push('还在用会断言的调查表单行查询');
  if (!/if \(lastWhy\.TryGetValue\(pack, out failed\) && failed != ""\) return null;/.test(cache)) problems.push('扫失败的卡带会反复重开库');
  if (!/packScanLine\(data\.packDbs\)/.test(view) || !/ms\.packCache/.test(view)) problems.push('终端跑商页没显示卡带缓存情况');
  problems.length ? fail(`卡带库自动读取有缺口：${sample(problems)}`) : ok('卡带材料：未解锁不扫；已解锁的扫一次固化到本机（版本 / 7 天重扫），扫描先确认文件在、同一帧读完关上；进度实时读不开库');
});

// ---------- 出售日历：月历网格（周一开头）、出售设置判定（12-19 主人：「做成左手真日历,点击对应日子右手出现对应的信息」） ----------
head('出售日历月历');
guard('出售日历月历', () => {
  const TR = require(path.join(ROOT, 'bd2-trade.js')), problems = [];
  const g = TR.monthGrid('2026-12-19');
  if (g.days !== 31 || g.today !== 19 || g.weeks[0][0] !== null || g.weeks[0][1]?.day !== 1 || g.weeks.length !== 5) problems.push(`2026-12 月历不对：${JSON.stringify({ days: g.days, today: g.today, first: g.weeks[0].map(c => c?.day ?? 0), weeks: g.weeks.length })}`);
  const f = TR.monthGrid('2027-02-10');
  if (f.days !== 28 || f.weeks.flat().filter(Boolean).length !== 28 || f.weeks.some(w => w.length !== 7)) problems.push('2027-02 月历天数 / 每行 7 格不对');
  const v = (cat, owned, st) => TR.sellVerdict({ category: cat, owned, type: 5, itemId: 9 }, st).why;
  if (v('ingredient', 5, {}) !== '原材料不卖') problems.push('原材料开关关着时原材料应标「原材料不卖」');
  if (v('dish', 3, {}) !== '会卖') problems.push('料理成品默认应「会卖」');
  if (v('ingredient', 5, { sellRaw: true }) !== '会卖') problems.push('打开原材料开关后食材应「会卖」');
  if (v('dish', 3, { keep: { '5:9': 3 } }) !== '全留（保留 3）') problems.push('保留量 ≥ 拥有时应「全留」');
  if (v('dish', 0, {}) !== '没有') problems.push('没有的应标「没有」');
  const view = fs.readFileSync(path.join(ROOT, 'ui', 'view-trade.js'), 'utf8'), css = fs.readFileSync(path.join(ROOT, 'ui', 'app.css'), 'utf8');
  if (!/data-act="trade-cal-day"/.test(view) || !/name === 'trade-cal-day'/.test(view)) problems.push('日历格子点了不会切换右边');
  if (!/data-trade-cal-owned/.test(view)) problems.push('没有「只看我有的」筛选');
  if (!/@media \(max-width: 1180px\) \{ \.cal-wrap \{ grid-template-columns: minmax\(0, 1fr\); \}/.test(css)) problems.push('窄窗口没改上下排');
  problems.length ? fail(`出售日历：${sample(problems)}`) : ok('出售日历：月历周一开头、天数对，点日子切换右边详情；出售判定（原材料不卖 / 会卖 / 全留 / 没有）正确，窄窗口上下排');
});

// ---------- 页面自动刷新（12-19 主人：「我进入商店不手动点更新不显示已算价格, 不手动点,不显示同步了多少」） ----------
head('页面自动刷新');
guard('页面自动刷新', () => {
  const problems = [];
  const server = fs.readFileSync(path.join(ROOT, 'tools', 'app', 'LocalServer.cs'), 'utf8');
  const dev = fs.readFileSync(path.join(ROOT, 'tools', 'gear-server.mjs'), 'utf8');
  const app = fs.readFileSync(path.join(ROOT, 'ui', 'app.js'), 'utf8');
  const tv = fs.readFileSync(path.join(ROOT, 'ui', 'view-trade.js'), 'utf8');
  if (!/case "\/api\/files": FileRevisions\(stream\)/.test(server) || !/LastWriteTimeUtc/.test(server)) problems.push('宿主没有 /api/files（文件修改时间）');
  if (!/reqUrl\.pathname === '\/api\/files'/.test(dev)) problems.push('开发服务器没有 /api/files，预览里不会自动刷新');
  // 快照里的资源名改过（天赋药 → 天赋神药）：页面和计算读资源时要用新名字，旧名字只能当后备
  const oldKey = ['bd2-gearai.js', 'bd2-craft.js', ...fs.readdirSync(path.join(ROOT, 'ui')).filter(n => n.endsWith('.js')).map(n => `ui/${n}`)].filter(n => /\['天赋药'\]/.test(fs.readFileSync(path.join(ROOT, n), 'utf8').replace(/\['天赋神药'\] \?\? b\['天赋药'\]/g, '')));
  if (oldKey.length) problems.push(`还在按旧名字「天赋药」读资源：${oldKey.join('、')}`);
  // 12-19 主人：「官方名称天赋神药」——插件里给人看的文案不再出现「天赋药」「结晶」
  const oldName = fs.readdirSync(path.join(ROOT, 'tools')).filter(n => n.endsWith('.cs')).filter(n => /天赋药|结晶/.test(fs.readFileSync(path.join(ROOT, 'tools', n), 'utf8')));
  if (oldName.length) problems.push(`插件里还有旧叫法「天赋药 / 结晶」：${oldName.join('、')}`);
  if (!/App\.watch = \(names, fn\)/.test(app) || !/setInterval\(pollFiles, 3000\)/.test(app)) problems.push('页面没有文件订阅或没定时查');
  if (!/App\.softRender = view/.test(app) || !/d\.open = folds\.get\(k\)/.test(app) || !/softPending\.add\(view\)/.test(app)) problems.push('自动重画会打断（展开状态 / 输入中）');
  if (!/App\.watch\(\['trade-data\.json', 'trade-status\.json', 'trade-buy-sheet\.json', 'trade-income\.json'\]/.test(tv)) problems.push('跑商页没订阅 trade-data / trade-status / 采购单 / 进账');
  if (/tab !== 'run' \|\| sample\) return;/.test(tv)) problems.push('跑商页还只在「自动跑商」子页刷新');
  if (!/更新\$\{Date\.now\(\) - freshAt/.test(tv)) problems.push('顶部没有「数据 hh:mm:ss 更新」');
  problems.length ? fail(`页面自动刷新：${sample(problems)}`) : ok('页面自动刷新：宿主 /api/files 每 3 秒查修改时间，跑商页订阅三份文件，不打断地重画并显示更新时间');
});

// ---------- 一键日常：F10 与终端的分组一致（12-09） ----------
// 两边都按 daily-plan.json 的 order 排；只要分组相同，列出来的先后就相同。这里核对两边的分组规则和组名没有各改各的
head('一键日常分组');
guard('一键日常分组', () => {
  const cs = fs.readFileSync(path.join(ROOT, 'tools', 'DailyRunner.cs'), 'utf8');
  const js = fs.readFileSync(path.join(ROOT, 'ui', 'view-daily.js'), 'utf8');
  const problems = [];
  const csNames = (cs.match(/static readonly string\[\] DailySections = \{([^}]*)\}/)?.[1] ?? '').match(/"[^"]*"/g)?.map(s => s.slice(1, -1)) ?? [];
  const defs = js.match(/const SECTION_DEFS = \{([\s\S]*?)\n {2}\};/)?.[1] ?? '';
  const jsNames = ['main', 'todo'].map(key => defs.match(new RegExp(`'${key}': \\{ title: '([^']*)'`))?.[1]);
  if (!csNames.length) problems.push('DailyRunner.cs 里找不到 DailySections');
  else if (JSON.stringify(csNames) !== JSON.stringify(jsNames)) problems.push(`组名不同：F10 ${csNames.join(' / ')}，终端 ${jsNames.join(' / ')}`);
  if (!/const groupOf = t => \(t\.ready === true \? 'main' : 'todo'\);/.test(js)) problems.push('终端 groupOf 不再只按 ready 分组');
  const tab = cs.match(/void DrawDailyTab\(\)([\s\S]*?)Card\(sCard, "好感"/)?.[1] ?? '';
  if (!tab) problems.push('DailyRunner.cs 里找不到 DrawDailyTab 的「项目」卡片');
  else if (!/dailyTasks\.Where\(task => !task\.Hidden && \(section == 0\) == task\.Ready\)/.test(tab) || /Untested/.test(tab)) problems.push('F10 分组不再只按 Ready 分组');
  problems.length ? fail(`F10 日常页和终端日常页的分组对不上（两边要一起改）：${sample(problems)}`) : ok(`F10 和终端日常页分组相同（${csNames.join(' / ')}），都按 daily-plan.json 的顺序列出`);
});

// ---------- 问题反馈：终端（Feedback.cs）和页面（view-feedback.js）的问题类型一致，编译脚本、页面入口都接上了（12-10） ----------
head('问题反馈');
guard('问题反馈', () => {
  const cs = fs.readFileSync(path.join(ROOT, 'tools', 'app', 'Feedback.cs'), 'utf8');
  const js = fs.readFileSync(path.join(ROOT, 'ui', 'view-feedback.js'), 'utf8');
  const server = fs.readFileSync(path.join(ROOT, 'tools', 'app', 'LocalServer.cs'), 'utf8');
  const build = fs.readFileSync(path.join(ROOT, 'tools', 'build-app.ps1'), 'utf8');
  const html = fs.readFileSync(path.join(ROOT, 'ui', 'index.html'), 'utf8');
  const pageTest = fs.readFileSync(path.join(ROOT, 'tools', 'selftest-page.js'), 'utf8');
  const problems = [];
  const csKinds = [...(cs.match(/FeedbackKinds =\s*\{([\s\S]*?)\};/)?.[1] ?? '').matchAll(/new\[\] \{ "([^"]+)", "([^"]+)" \}/g)].map(m => `${m[1]}=${m[2]}`);
  const jsKinds = [...(js.match(/const KINDS = \[([\s\S]*?)\n {2}\];/)?.[1] ?? '').matchAll(/\['([^']+)', '([^']+)',/g)].map(m => `${m[1]}=${m[2]}`);
  if (!csKinds.length) problems.push('Feedback.cs 里找不到 FeedbackKinds');
  else if (JSON.stringify(csKinds) !== JSON.stringify(jsKinds)) problems.push(`问题类型对不上：终端 ${csKinds.join('、')}；页面 ${jsKinds.join('、')}`);
  if (!/partial class LocalServer/.test(server) || !/case "\/api\/feedback": Feedback\(stream, request\)/.test(server)) problems.push('LocalServer.cs 没接上 /api/feedback（类要是 partial）');
  if (!/app\\Feedback\.cs/.test(build) || !/System\.IO\.Compression\.dll/.test(build)) problems.push('build-app.ps1 没编进 Feedback.cs 或没引用 System.IO.Compression.dll');
  if (!/data-view="feedback"/.test(html) || !/id="view-feedback"/.test(html) || !/\/ui\/view-feedback\.js/.test(html)) problems.push('index.html 缺问题反馈的导航、页面容器或脚本');
  if (!/__glupyErrors/.test(html)) problems.push('index.html 开头没挂页面报错收集（__glupyErrors）');
  if (!/'feedback'\]/.test(pageTest)) problems.push('tools/selftest-page.js 的路由表没有 feedback');
  if (!/needsData: false/.test(js)) problems.push('问题反馈页没设 needsData: false（没快照时打不开）');
  problems.length ? fail(`问题反馈：${sample(problems)}`) : ok(`问题反馈：${csKinds.length} 种问题类型终端和页面一致，接口、编译、页面入口都接上了`);
});

// ---------- 自动更新：Updater.cs 认的发布包名 / exe 名 / 插件路径和打包脚本一致，编译、接口、入口、页面都接上了（12-11） ----------
head('自动更新');
guard('自动更新', () => {
  const read = (...p) => fs.readFileSync(path.join(ROOT, ...p), 'utf8');
  const cs = read('tools', 'app', 'Updater.cs');
  const app = read('tools', 'app', 'BD2App.cs');
  const server = read('tools', 'app', 'LocalServer.cs');
  const feedback = read('tools', 'app', 'Feedback.cs');
  const build = read('tools', 'build-app.ps1');
  const pack = read('tools', 'package-release.ps1');
  const settings = read('ui', 'view-settings.js');
  const appJs = read('ui', 'app.js');
  const problems = [];
  const constOf = name => cs.match(new RegExp(`const string ${name} = @?"([^"]+)"`))?.[1];
  const asset = constOf('AssetName'), exe = constOf('ExeName'), plugin = constOf('PluginRel'), repo = constOf('Repo');
  if (!asset || !pack.includes(`'${asset}'`)) problems.push(`发布包名 ${asset} 和 package-release.ps1 对不上`);
  if (!exe || !pack.includes(`'${exe}'`)) problems.push(`exe 名 ${exe} 和 package-release.ps1 对不上`);
  if (!plugin || !pack.includes(`'${plugin}'`)) problems.push(`插件路径 ${plugin} 和 package-release.ps1 对不上`);
  if (!repo || !feedback.includes(`"https://github.com/${repo}"`)) problems.push(`仓库 ${repo} 和 Feedback.cs 的 RepoUrl 对不上`);
  if (!/app\\Updater\.cs/.test(build)) problems.push('build-app.ps1 没编进 Updater.cs');
  if (!/case "\/api\/update": UpdateApi\(stream, request\)/.test(server)) problems.push('LocalServer.cs 没接上 /api/update');
  if (!/UpdateTick\(/.test(server)) problems.push('Watch() 没调 UpdateTick（不会定时检查）');
  if (!/result\["update"\]/.test(server)) problems.push('app-status 没带 update（状态栏看不到新版本）');
  const applyAt = app.indexOf('"--apply-update"'), mutexAt = app.indexOf('new Mutex(');
  if (applyAt < 0 || mutexAt < 0 || applyAt > mutexAt) problems.push('BD2App.cs 要在单实例锁之前处理 --apply-update（更新助手不能占锁）');
  if (!/UpdateCore\.StartupApply\(/.test(app)) problems.push('BD2App.cs 启动时没先装已下载好的更新');
  if (!/ApplyOnExitWanted\(\)/.test(app) || !/UpdateRestartRequested/.test(app)) problems.push('BD2App.cs 没接上退出时更新 / 重启更新');
  if (/\?\.|\$"|out var /.test(cs.replace(/\/\/.*$/gm, '').replace(/"(?:[^"\\]|\\.)*"/g, '""'))) problems.push('Updater.cs 用了 C# 5 不支持的语法（?. / $"" / out var）');
  if (!/id="update"/.test(settings) || !/upd-apply/.test(settings)) problems.push('设置页没有「自动更新」卡片');
  if (!/'update-apply'/.test(appJs) || !/App\.applyUpdate = /.test(appJs)) problems.push('状态栏没接上「重启更新」按钮');
  if (!/Mode\(string root\)[\s\S]{0,200}: "auto"/.test(cs)) problems.push('updateMode 默认值不是 auto（要求默认开启）');
  // 0.1.1：启动时缺 BepInEx / 插件就装（EnsureAssistant），BepInEx 用发布包自带的那份
  const bepRel = constOf('BepInExRel'), bepSha = constOf('BepInExSha');
  const installer = read('tools', 'install-plugin.ps1');
  if (!bepRel || !bepSha) problems.push('Updater.cs 没有 BepInExRel / BepInExSha');
  else {
    if (!pack.includes(`'${bepRel.split('\\').pop()}'`) || !pack.includes(`'${bepSha}'`)) problems.push('package-release.ps1 打进包的 BepInEx 和 Updater.cs 的 BepInExRel / BepInExSha 对不上');
    if (!installer.includes(bepRel) || !installer.includes(`'${bepSha}'`)) problems.push('install-plugin.ps1 自带 BepInEx 的路径 / 哈希和 Updater.cs 对不上');
  }
  if (!/EnsureAssistant\(Root, [^;]*UpdateCore\.AutoInstall\(Root\)/.test(cs)) problems.push('PluginStartupTick 没按「自动安装游戏内助手」开关调 EnsureAssistant');
  if (!/AutoInstall\(string root\)[\s\S]{0,300}return !\(/.test(cs)) problems.push('assistantAutoInstall 默认值不是开');
  if (!/upd-autoinstall/.test(settings)) problems.push('设置页没有「自动安装游戏内助手」开关');
  if (!/up\?\.assistant/.test(appJs)) problems.push('状态栏没显示游戏内助手的安装结果');
  // 快照目录归正在运行的终端：每分钟核对，原来那个终端在运行才不抢；游戏开着时改了要提示重启游戏
  if (!/SnapshotDirTick\(now\);/.test(cs) || !/void SnapshotDirTick\(DateTime now\)/.test(cs)) problems.push('UpdateTick 没调 SnapshotDirTick（快照目录不会自动改到正在运行的终端）');
  if (!/"busy" : "claim"/.test(cs) || !/TerminalRunning\(dir\.Other\)/.test(cs)) problems.push('SnapshotDirState 没按「原来那个终端在不在运行」决定接管');
  if (!/up\?\.dirRestart/.test(appJs) || !/s\.dirRestart/.test(settings)) problems.push('状态栏 / 设置页没提示「快照目录已改到本终端，重启游戏后生效」');
  problems.length ? fail(`自动更新：${sample(problems)}`) : ok(`自动更新：发布包 ${asset}、${exe}、${plugin} 和打包脚本一致，默认开启，接口 / 入口 / 页面都接上了`);
});

// 状态轮询发现新快照就载入：页面还没有快照时（新玩家第一次进游戏），第一份快照也要自动载入，不用按 F5
guard('快照自动载入', () => {
  const appJs = fs.readFileSync(path.join(ROOT, 'ui', 'app.js'), 'utf8');
  const cond = appJs.match(/\n\s*if \((s\.snapshot\?\.at && [^\n]*?)\) \{\s*\n\s*const first = !App\.snapshot;/)?.[1];
  if (!cond) return fail('快照自动载入：app.js 里找不到状态轮询载入新快照的判断');
  const decide = new Function('s', 'lastSnapAt', 'App', `return !!(${cond});`);
  const cases = [
    ['页面没快照、第一份快照出来', { snapshot: { at: 'T1' } }, null, { snapshot: null }, true],
    ['页面打开时已载入快照、第一次轮询', { snapshot: { at: 'T1' } }, null, { snapshot: {} }, false],
    ['快照时间变了', { snapshot: { at: 'T2' } }, 'T1', { snapshot: {} }, true],
    ['快照时间没变', { snapshot: { at: 'T1' } }, 'T1', { snapshot: {} }, false],
    ['还没有快照', { snapshot: { at: null } }, null, { snapshot: null }, false],
  ];
  const wrong = cases.filter(([, s, last, app, want]) => decide(s, last, app) !== want).map(([name]) => name);
  wrong.length ? fail(`快照自动载入：判断不对：${wrong.join('、')}`) : ok(`快照自动载入：${cases.length} 种情况都对（含新玩家第一份快照）`);
});

// ---------- 同步脚本在中文 / 空格路径下能找到自己的文件夹（12-15，玩家「攻略库同步出错：Node.js v26.15.0」） ----------
// ---------- 跑商（bd2-trade.js：出售日历、今天卖什么、保留量、料理利润；数据 captures/account/trade-data.json，插件 0.1.20 起） ----------
head('跑商');
guard('跑商', () => {
  const TR = require(path.join(ROOT, 'bd2-trade.js'));
  const problems = [];
  const S = (id, type, itemId, cat, price, day, shop, owned) => ({ id, type, itemId, unit: 1, name: `物${id}`, category: cat, listed: true, price, highDay: day, highRate: 20, highShop: shop, owned, premium: 15, discount: 15 });
  const d = { serverDay: 18, seedKnown: false, packs: [{ id: 1, tag: '剧情 1' }], shops: [{ id: 101, packId: 1, npc: '大叔' }],
    sell: [S(1, 5, 9001, 'dish', 1000, 18, 101, 10), S(2, 5, 8001, 'ingredient', 50, 18, 101, 800), S(3, 8, 7001, 'gear-mat', 10, 18, 101, 99),
      S(4001, 8, 7101, 'slime', 30, 18, 101, 5000), S(5001, 8, 7201, 'contract', 500, 18, 101, 45), S(5002, 8, 7202, 'contract', 5000, 18, 101, 6), S(5003, 8, 7203, 'contract', 50000, 18, 101, 1),
      { ...S(9, 5, 9009, 'dish', 100, 0, 0, 5), listed: false }],
    products: [{ shop: 101, type: 5, itemId: 8001, unit: 1, price: 40, priceType: 4 }],
    recipes: [{ id: 1, resultId: 9001, resultCount: 1, materials: [{ type: 5, id: 8001, count: 5, owned: 800 }, { type: 5, id: 8003, count: 1, owned: 2 }] }],
    mapRewards: [{ packId: 1, mapId: 11, acquire: [3], items: [{ type: 5, id: 8003, count: 1 }] }] };
  const t = TR.today(d, { sellRaw: 1, keep: { '5:8001': 300 }, contractRecruits: 0, sellCats: { contract: true } });
  const it = id => t.items.find(x => x.id === id);
  if (it(1)?.sell !== 10 || it(1)?.income !== 12000) problems.push(`料理出售日 120%：应卖 10 进账 12000，实际 ${it(1)?.sell}/${it(1)?.income}`);
  if (it(2)?.sell !== 500) problems.push(`食材扣保留 300 应卖 500，实际 ${it(2)?.sell}`);
  if (it(3)?.sell !== 0) problems.push('装备材料默认不该卖');
  if (it(4001)?.sell !== 0) problems.push('史莱姆没设保留量不该卖');
  // 招募契约书永远不卖（12-22 主人）：两个开关都开、旧设置还留着「留够 0 个」也不列、不写进计划；插件同一条
  if (t.items.some(x => x.category === 'contract') || 'contract' in TR.DEFAULT_SELL || TR.sellCatsOf({ sellRaw: 1, sellCats: { contract: true } }).contract) problems.push('招募契约书还在出售范围里');
  if (TR.sellVerdict(d.sell.find(s => s.id === 5003), { sellRaw: 1, sellCats: { contract: true } }).sell) problems.push('出售日历把招募契约书标成会卖');
  { const p = TR.plan({ sellCats: { contract: true, slime: true }, contractRecruits: 0 }); if ('contract' in p.sellCats || !p.sellCats.slime || 'contractRecruits' in p) problems.push('trade-plan 还带着契约书的出售设置'); }
  { const cs = fs.readFileSync(path.join(ROOT, 'tools/TradeRunner.cs'), 'utf8'); if (!cs.includes('if (cat == "contract") return false;') || !cs.includes('if (line.Category == "contract") continue;')) problems.push('插件没挡住出售招募契约书'); }
  // 今天已进账：按服务器日（北京 23:00 换天）取，按步骤从多到少
  {
    const book = { days: { '2026-12-22': { got: { sell: 100, map: 300, steal: 200 }, spent: 50 }, '2026-12-23': { got: { sell: 7 }, spent: 0 } } };
    const a = TR.incomeToday(book, Date.parse('2026-12-22T22:59:00+08:00')), b = TR.incomeToday(book, Date.parse('2026-12-22T23:00:00+08:00')), c = TR.incomeToday(null);
    if (a.total !== 600 || a.spent !== 50 || a.parts.map(p => p.name).join() !== '跑图,偷窃,出售' || b.total !== 7 || c.total !== 0) problems.push(`今天已进账算错：${JSON.stringify([a, b, c])}`);
    // 今天收益：动作按物品 / 地图 / NPC 汇总，素材按出售日价估、买来的不算拿到的，中间夹着升星的偷窃算一段，没名字的进账留成合计
    const at = m => Date.parse('2026-12-22T10:00:00+08:00') + m * 60e3;
    const acts = [
      { t: at(0), k: 'buy', name: '收藏一键买', cost: 40, items: { '5:8003': 4 } }, { t: at(1), k: 'cook', name: '物1', n: 2, potion: 14, items: { '5:9001': 2, '5:8001': -10 } },
      { t: at(2), k: 'sell', name: '物1', id: '5:9001', cat: 'dish', rate: 120, n: 2, gold: 80 }, { t: at(3), k: 'sell', name: '物2', id: '5:8001', cat: 'ingredient', rate: 120, n: 1, gold: 20 },
      { t: at(4), k: 'steal', name: '甲', gold: 150 }, { t: at(5), k: 'up', name: '乙', from: 'God', to: 'X', cost: 10 }, { t: at(6), k: 'steal', name: '甲', gold: 50, items: { '5:8001': 3 } },
      { t: at(7), k: 'map', name: '郊外', pack: '剧情 1', gold: 100, absorb: 1, items: { '5:8001': 10, '8:7001': 5 } }, { t: at(8), k: 'map', name: '郊外', pack: '剧情 1', gold: 50, picked: 2 }, { t: at(9), k: 'map', name: '', gold: 150 }];
    const x = TR.incomeReport({ days: { '2026-12-22': { got: { sell: 100, map: 300, steal: 200 }, spent: 50, acts } } }, d, at(60));
    const bad = [];
    if (x.net !== 550 || x.sources.map(q => q.key + q.gold).join() !== 'map300,steal200,sell100') bad.push('来源');
    if (x.sold.length !== 2 || x.sold[0].gold !== 80 || !x.sold[0].dish || x.sold[1].dish) bad.push('卖了什么');
    if (x.maps.length !== 1 || x.maps[0].gold !== 150 || x.maps[0].picked !== 2 || x.maps[0].value !== 10 * 60 + 5 * 12 || x.mapLoose !== 150) bad.push('跑图');
    if (x.stolen.length !== 1 || x.stolen[0].n !== 2 || x.stolen[0].gold !== 200) bad.push('偷窃');
    if (x.loot.find(q => q.key === '5:8001')?.n !== 13 || x.loot.some(q => ['5:8003', '5:9001'].includes(q.key))) bad.push('素材');
    if (x.line.map(q => q.k).join() !== 'buy,cook,sell,steal,up,map' || x.line[3].n !== 2 || x.line[5].gold !== 300) bad.push('时间线');
    if (TR.incomeReport(null, d).acts.length) bad.push('没有账本');
    if (bad.length) problems.push(`今天收益汇总错：${bad.join('、')} ${JSON.stringify(x).slice(0, 600)}`);
    const cs = ['TradeRunner', 'TradeGame', 'MapRun'].map(f => fs.readFileSync(path.join(ROOT, `tools/${f}.cs`), 'utf8')).join('');
    const kinds = ['sell', 'cook', 'buy', 'steal', 'up', 'map', 'bargain'].filter(k => !cs.includes(`TradeAct("${k}"`));
    if (kinds.length) problems.push(`插件没记这些动作：${kinds.join('、')}`);
  }
  if (TR.calendar(d).length !== 1 || TR.calendar(d)[0].items.length !== 7) problems.push('出售日历分组错（不在价目表的行不该进日历）');
  const r = TR.recipes(d)[0];
  if (r?.income !== 1200 || r?.cost !== 200 || r?.profit !== 1000 || r?.makeable !== 2 || r?.free?.length !== 1) problems.push(`料理利润算错：${JSON.stringify([r?.income, r?.cost, r?.profit, r?.makeable, r?.free])}`);
  // 天赋等级一律显示中文名（12-22 主人要的）；旧插件写的英文名显示前换掉；插件和终端叫法一致
  {
    const bad = [], names = ['初级', '进阶', '高手', '达人', '传说'];
    if (TR.TALENT_LEVEL.slice(1).join() !== names.join()) bad.push(`等级名不对：${TR.TALENT_LEVEL}`);
    if (TR.zhLevel('甲 Maestro → God') !== '甲 达人 → 传说') bad.push(`英文名没换掉：${TR.zhLevel('甲 Maestro → God')}`);
    const t = TR.talents({ talents: [{ relevant: true, usable: true, classType: 7, best: 1, holders: [{ charId: 1, owned: true, level: 4, levelName: 'Maestro' }], levels: [{ level: 5, levelName: 'God' }] }] });
    if (t.rows[0]?.bestHolder?.levelName !== '达人' || t.rows[0]?.next?.levelName !== '传说') bad.push('天赋体检表还是英文');
    const cs = fs.readFileSync(path.join(ROOT, 'tools/TradeTalent.cs'), 'utf8');
    if (names.some((n, i) => !cs.includes(`case ${i + 1}: return "${n}";`))) bad.push('插件的等级名和终端不一样');
    for (const f of ['ui/view-trade.js', 'tools/TradeTalent.cs', 'tools/TradeRunner.cs', 'tools/AssistantUI.cs']) if (/["'`> ](Novice|Maestro)\b/.test(fs.readFileSync(path.join(ROOT, f), 'utf8'))) bad.push(`${f} 还有英文等级名`);
    problems.push(...bad.map(x => `天赋等级：${x}`));
  }
  // 食谱页签：wiki 数据 59 张编号不重、来源认得出；有没有按插件名单 / 快照图鉴；没学会的不给它留素材
  {
    const W = require(path.join(ROOT, 'data', 'recipes.js')), bad = [];
    const ways = { search: 1, story: 1, talent: 0, start: 0, meet: 1, '': 0 };
    if (new Set(W.recipes.map(r => r.id)).size !== W.recipes.length || W.recipes.length < 59) bad.push(`recipes.js 编号重复或少了（${W.recipes.length} 张）`);
    const odd = W.recipes.filter(r => !(r.way in ways) || (ways[r.way] && !(r.pack > 0)) || (r.cid && !r.way) || (r.way === 'meet' && !r.where) || /使用搜索|点击调查|第.章/.test(r.where));
    if (odd.length) bad.push(`recipes.js 来源不对：${odd.map(r => r.id).join('、')}`);
    const dish = (id, listed) => ({ ...S(id, 5, id, listed ? 'dish' : 'other', 100, 5, 101, 0), listed });
    const rec = (id, more) => ({ id, name: `谱${id}`, result: `菜${id}`, resultId: id, resultCount: 1, talentLevel: id === 3 ? 5 : 1, materials: [{ type: 5, id: 8001, count: 1, owned: 800 }], ...more });
    const base = { ...d, packs: [{ id: 1, name: '血骑士', tag: '剧情 1' }], sell: [dish(1, true), dish(2, true), dish(3, true), dish(4, false)] };
    const wiki = { recipes: [{ id: 1, way: 'start', pack: 0, where: '' }, { id: 2, way: 'search', pack: 1, where: '酒馆' }, { id: 3, way: '', pack: 0, where: '' }, { id: 4, way: '', pack: 0, where: '' }] };
    const snap = { loaded: true, categories: [{ key: 'cooking', missing: [{ refId: 2 }, { refId: 3 }] }] };
    const names = gs => gs.map(g => `${g.name}:${g.items.map(r => r.id).join('+')}`).join(' ');
    const a = TR.recipeBook({ ...base, recipes: [1, 2, 3, 4].map(id => rec(id)) }, wiki, snap);
    if (a.source !== 'snapshot' || names(a.lack) !== '血骑士:2 来源没写:3' || names(a.have) !== '建号就有:1' || a.nNone !== 1) bad.push(`按快照分错：${names(a.lack)} / ${names(a.have)} / ${a.nNone}`);
    const b = TR.recipeBook({ ...base, recipes: [rec(1, { learned: false }), rec(2, { learned: true }), rec(3, { learned: false, meet: { who: '甲', costume: '泳装', have: 4, need: 10 } }), rec(4, { learned: true })] }, wiki, snap);
    if (b.source !== 'plugin' || names(b.lack) !== '格鲁菲餐厅:3 建号就有:1' || names(b.have) !== '血骑士:2 来源没写:4' || b.lack[0].items[0].have !== 4) bad.push(`按插件名单分错：${names(b.lack)} / ${names(b.have)}`);
    if (TR.recipeBook({ ...base, recipes: [rec(1)] }, null, null).source !== '') bad.push('没有名单时不该说有没有');
    const cook = learned => TR.cookAlloc({ ...d, recipes: d.recipes.map(r => ({ ...r, learned })) }, { cook: { on: true, buy: 0 } }).length;
    if (cook(false) !== 0 || cook(true) !== 1 || cook(undefined) !== 1) bad.push(`没学会的食谱还在分素材：${cook(false)}/${cook(true)}/${cook(undefined)}`);
    if (!fs.readFileSync(path.join(ROOT, 'tools/TradeRunner.cs'), 'utf8').includes('if (TradeData.RecipeLearned(row.Id) == false) continue;')) bad.push('插件给没学会的食谱留素材');
    if (!fs.readFileSync(path.join(ROOT, 'ui/index.html'), 'utf8').includes('/data/recipes.js')) bad.push('页面没载入 recipes.js');
    problems.push(...bad.map(x => `食谱：${x}`));
  }
  if (TR.mapMaterials(d)[0]?.maps[0]?.items[0]?.acquire[0] !== '普通调查物') problems.push('各图材料没对上获取方式');
  // 吸收推荐（0.1.21）：缺盐（10 份要 10，有 2）→ 能出盐的卡带排前面；各图材料里吸收显示「吸收」
  const da = { ...d, absorbRewards: [{ packId: 1, mapId: 11, map: '郊外', normal: 3, hidden: 1, items: [{ type: 5, id: 8003, name: '盐', boxes: 2, count: 1 }] }, { packId: 2, mapId: 21, normal: 9, hidden: 0, items: [] }] };
  const ab = TR.absorbSuggest(da, 10);
  if (ab.gaps.length !== 1 || ab.gaps[0].short !== 8 || ab.packs[0]?.packId !== 1 || ab.packs[0]?.covers.length !== 1) problems.push(`吸收推荐算错：${JSON.stringify([ab.gaps, ab.packs.map(p => [p.packId, p.covers.length])])}`);
  if (!TR.mapMaterials(da)[0]?.maps.some(m => m.items.some(x => x.acquire.includes('吸收')))) problems.push('各图材料没并进吸收物件');
  const pl = TR.plan({ cook: { on: true }, crystalFloor: '12' });
  if (pl.kind !== 'trade-plan' || pl.cook.max !== 0 || pl.cook.reserve !== 1 || pl.cook.on !== true || pl.crystalFloor !== 12 || pl.talentUp !== 1 || TR.plan({ talentUp: 0 }).talentUp !== 0 || pl.sell !== true || pl.buy.on !== false || pl.buy.takeover !== 1 || pl.buy.potion !== 1) problems.push(`跑商设置补默认值错：${JSON.stringify(pl)}`);
  // 采购单（12-19）：同一食材三家店，今天价 80 / 90 / 120、限购 5 / 3 / 10；料理缺 7 → 最便宜那家买满 5，再去第二便宜那家买 2，最贵那家不去
  const offers = [
    { shop: 3, product: 31, itemId: 7001, unit: 1, price: 100, rate: 120, left: 10 },
    { shop: 1, product: 11, itemId: 7001, unit: 1, price: 100, rate: 80, left: 5 },
    { shop: 2, product: 21, itemId: 7001, unit: 1, price: 100, rate: 90, left: 3, noBargain: 1 },
  ];
  const pc = TR.procure([{ item: 7001, name: '面粉', cook: 7, cookCap: 130, sellUnit: 0 }], offers, 0);
  const pcs = pc.lots.map(l => [l.shop, l.units, l.whole]);
  if (JSON.stringify(pcs) !== JSON.stringify([[1, 5, true], [2, 2, false]]) || !/限购买满/.test(pc.lots[1]?.why)) problems.push(`采购单超过最便宜那家限购时没接着去第二便宜那家：${JSON.stringify(pcs)}`);
  const ps = TR.procure([{ item: 7001, name: '面粉', cook: 0, cookCap: 0, sellUnit: 100 }], offers, 0);
  if (JSON.stringify(ps.lots.map(l => [l.shop, l.units, l.whole])) !== JSON.stringify([[1, 5, true], [2, 3, true]])) problems.push(`直接高价卖的采购单错（卖 100，120 那家不该买）：${JSON.stringify(ps.lots)}`);
  const pb = TR.procure([{ item: 7001, name: '面粉', cook: 0, cookCap: 0, sellUnit: 100 }], offers, 20);
  if (JSON.stringify(pb.lots.map(l => [l.shop, l.packPrice])) !== JSON.stringify([[1, 80], [3, 80]])) problems.push(`砍价后的采购单错（应替换当天倍率、跳过不可砍价的）：${JSON.stringify(pb.lots.map(l => [l.shop, l.packPrice]))}`);
  const pm = TR.procure([{ item: 7001, name: '面粉', cook: 0, cookCap: 0, sellUnit: 100 }], offers, 0, 450);
  if (pm.cost > 450 || pm.lots.length !== 1) problems.push(`采购单超了金币预算：${JSON.stringify(pm)}`);
  // 天赋体检（12-19）：经验满等手动升级的排第一，没有角色的写名字，砍价没满级给出折扣对比和攻略出处
  const sd = JSON.parse(fs.readFileSync(path.join(ROOT, 'captures', 'test', 'trade-data.sample.json'), 'utf8'));
  const tl = TR.talents(sd);
  if (!sd.talents) problems.push('样例数据里没有 talents');
  else if (!tl.known || tl.rows.length !== 3 || !/示例法师.*材料还不够.*自动升级/.test(tl.advice[0]?.text) || !tl.advice.some(a => /用不了：没有 示例盗贼/.test(a.text)) || !tl.advice.some(a => /10% → 20%.*出处未核实/.test(a.text))) problems.push(`天赋体检建议错：${JSON.stringify(tl.advice)}`);
  if (TR.talents({}).known) problems.push('没有 talents 时不该当成已体检');
  // 同一个商品 Id 出现在两家店（12-19 实机：游戏表第 0 列不是唯一 id，按 Id 建字典会撞键丢整张表）：两家都要算进采购单
  const dupOffers = [{ shop: 101, product: 1, itemId: 8001, unit: 1, price: 40, rate: 104, left: 50 }, { shop: 108, product: 1, itemId: 8001, unit: 1, price: 40, rate: 90, left: 50 }];
  const dp = TR.procure([{ item: 8001, name: '面粉', cook: 0, cookCap: 0, sellUnit: 100 }], dupOffers, 0);
  if (JSON.stringify(dp.lots.map(l => [l.shop, l.product])) !== JSON.stringify([[108, 1], [101, 1]])) problems.push(`重复商品 Id 的两家店没都进采购单：${JSON.stringify(dp.lots)}`);
  // 出售前给料理留素材（12-19 实机：出售日把杏仁 / 蜂蜜 / 哈密瓜全卖了）：学会的、做菜更赚的配方各留 cook.max 份的素材
  {
    const cookT = { classType: 7, key: 'cooking', relevant: true, usable: true, holders: [{ charId: 1, name: 'A', owned: true, usable: true, level: 2 }] };
    const potato = (d, st) => TR.today(d, { sellRaw: 1, ...st }).items.find(i => i.itemId === 8001);
    const saltP = { id: 99, shop: 101, type: 5, itemId: 8003, unit: 1, name: '盐', priceType: 4, price: 1, buyMax: 0, bought: -1, premium: 0 };
    const lv2 = potato({ ...sd, products: [...sd.products, saltP], talents: [...sd.talents, cookT] }, { cook: { on: true, max: 10 } });
    if (!lv2 || lv2.keep !== 50 || lv2.sell !== 750 || lv2.keepFor !== '土豆汤 10 份（11 号卖，卡在份数上限 cook.max）') problems.push(`料理留素材（天赋 2 级只够土豆汤，上限 10 份）不对：${JSON.stringify(lv2 && [lv2.keep, lv2.sell, lv2.keepFor])}`);
    // 做满（cook.max 默认 0 不限）：土豆 800 / 5 = 160 份，但盐只有 3 个 → 3 份，留 15 个土豆，写明卡在盐
    const full = potato({ ...sd, talents: [...sd.talents, cookT] }, {});
    if (!full || full.keep !== 15 || !/土豆汤 3 份.*卡在盐/.test(full.keepFor)) problems.push(`做满时按最紧缺素材算份数不对：${JSON.stringify(full && [full.keep, full.keepFor])}`);
    // 能买素材（cook.on）：盐从商人补买，土豆还能买 90 个（两家各限购 50 减已买），份数变成被土豆卡住的 (800 + 90) / 5 = 178 份
    const salt = { id: 99, shop: 101, type: 5, itemId: 8003, unit: 1, name: '盐', priceType: 4, price: 1, buyMax: 0, bought: -1, premium: 0 };
    const bought = potato({ ...sd, products: [...sd.products, salt], talents: [...sd.talents, cookT] }, { cook: { on: true } });
    if (!bought || bought.keep !== 800 || !/土豆汤 178 份.*卡在土豆/.test(bought.keepFor)) problems.push(`能买的素材没算进可得量：${JSON.stringify(bought && [bought.keep, bought.keepFor])}`);
    // 共用素材：每份利润高的先分，几道菜从背包拿的合计不超过背包（鲜鱼被烤鱼、鱼汤共用）
    {
      const al = TR.cookAlloc({ ...sd, talents: undefined }, {});
      const sorted = al.every((x, i) => i === 0 || al[i - 1].profit >= x.profit);
      const fishUsed = al.reduce((t, x) => t + (x.fromBag.get(8002) ?? 0), 0);
      if (!sorted || fishUsed > 120 || al.length < 2) problems.push(`共用素材分配不对：${JSON.stringify(al.map(x => [x.name, x.portions, Math.round(x.profit), x.fromBag.get(8002) ?? 0]))}`);
    }
    // 每份利润相同时先给素材存量多的那道（不按编号）；吸收推荐按做满口径给出卡住份数的素材
    {
      const tie = JSON.parse(JSON.stringify(sd));
      tie.recipes = [
        { id: 1, name: 'A', resultId: 9101, resultCount: 1, result: 'A', talentLevel: 1, materials: [{ type: 5, id: 8101, count: 2, name: '白糖', owned: 10 }] },
        { id: 2, name: 'B', resultId: 9102, resultCount: 1, result: 'B', talentLevel: 1, materials: [{ type: 5, id: 8101, count: 2, name: '白糖', owned: 10 }, { type: 5, id: 8102, count: 3, name: '哈密瓜', owned: 900 }] }];
      const row = (id, itemId, price, cat) => ({ id, type: 5, itemId, unit: 1, name: String(itemId), category: cat, listed: true, price, highDay: 1, highRate: 0, highShop: 1, owned: 0 });
      tie.sell = [row(1, 9101, 120, 'dish'), row(2, 9102, 210, 'dish'), row(3, 8101, 10, 'ingredient'), row(4, 8102, 30, 'ingredient')];
      tie.products = [];
      const al = TR.cookAlloc({ ...tie, talents: undefined }, {});
      if (JSON.stringify(al.filter(x => x.portions > 0).map(x => [x.name, x.portions])) !== JSON.stringify([['B', 5]])) problems.push(`利润相同时没先给存量多的那道：${JSON.stringify(al.map(x => [x.name, x.portions]))}`);
      const ab2 = TR.absorbSuggest({ ...tie, talents: undefined }, {});
      if (!ab2.gaps.some(g => g.name === '白糖' && g.short > 0)) problems.push(`做满口径的吸收推荐没给出卡住份数的白糖：${JSON.stringify(ab2.gaps)}`);
    }
    // 天赋药：存货够的份数按免费；再做要拿金币买药、每份不赚时停在存货够的份数（烤鱼每份 1836 < 药 100000 × 50）
    const cookT2 = { ...cookT, holders: [{ ...cookT.holders[0], catalyst: 100000 }] };
    const pot = { id: 98, shop: 101, type: 12, itemId: 0, unit: 1, name: '天赋神药', priceType: 4, price: 50, buyMax: 0, bought: -1 };
    const fish = crystal => TR.cookAlloc({ ...sd, crystal, products: [...sd.products, pot], talents: [...sd.talents, cookT2] }, {}).map(a => [a.name, a.portions]);
    if (JSON.stringify(fish(300000)) !== JSON.stringify([['烤鱼', 3]])) problems.push(`天赋药存货够 3 份时该做 3 份：${JSON.stringify(fish(300000))}`);
    if (JSON.stringify(fish(100000)) !== JSON.stringify([['烤鱼', 1]])) problems.push(`天赋药存货只够 1 份、买药不赚时该停在 1 份：${JSON.stringify(fish(100000))}`);
    if (fish(undefined)[0]?.[1] !== 40) problems.push(`没有天赋药数量时当够用（烤鱼被鲜鱼 120 / 3 卡住 40 份）：${JSON.stringify(fish(undefined))}`);
    const none = potato(sd, {});
    if (!none || none.keep !== 0) problems.push(`没有能用的料理天赋时不该留素材：${none && none.keep}`);
    const off = potato({ ...sd, talents: [...sd.talents, cookT] }, { cook: { max: 10, reserve: 0 } });
    if (!off || off.keep !== 0) problems.push(`cook.reserve = 0 时不该留素材：${off && off.keep}`);
    const big = potato({ ...sd, talents: [...sd.talents, cookT] }, { cook: { max: 10 }, keep: { '5:8001': 600 } });
    if (!big || big.keep !== 600) problems.push(`手动保留量比料理留量大时要取大：${big && big.keep}`);
    const cheap = JSON.parse(JSON.stringify(sd)); cheap.sell.find(x => x.itemId === 9001).price = 100;   // 土豆汤卖不过 5 个土豆
    const nope = potato({ ...cheap, talents: [...sd.talents, cookT] }, { cook: { max: 10 } });
    if (!nope || nope.keep !== 0) problems.push(`做成菜不赚时不该留素材：${nope && nope.keep}`);
  }
  const sdDup = (sd.products ?? []).filter(p => p.id === 1).map(p => p.shop);
  if (sdDup.length !== 2 || !TR.buySheet(sd, { sellRaw: 1 }).lots.some(l => l.shop === 108 && l.product === 1)) problems.push(`样例里重复 Id 的商品被丢了：${JSON.stringify(sdDup)}`);
  // 去不了的店不买不卖；今天买了几个：店读到过、没记录 = 0，店没读到 = 不知道（按没买过算但标出来）
  {
    const at108 = x => TR.buySheet(x, { sellRaw: 1 }).lots.filter(l => l.shop === 108 && l.product === 1);
    const with108 = patch => { const x = JSON.parse(JSON.stringify(sd)); Object.assign(x.shops.find(s => s.id === 108), patch); x.products.filter(p => p.shop === 108).forEach(p => { p.bought = -1; p.buyMax = p.buyMax || 10; }); return x; };
    if (at108(with108({ reach: false })).length) problems.push('去不了的店还排进了采购单');
    if (at108(with108({ cached: true }))[0]?.unknown !== false) problems.push('店读到过、没有购买记录应当作今天没买过，不该标不知道');
    if (at108(with108({ cached: false }))[0]?.unknown !== true) problems.push('店还没读到时应标出不知道今天买了几个');
    const base = TR.today(d, { sellRaw: 1 }), it = base.items.find(i => i.sell > 0);
    const shut = JSON.parse(JSON.stringify(d)); shut.shops = [...(shut.shops ?? []).filter(s => s.id !== it.highShop), { id: it.highShop, reach: false }];
    if (TR.today(shut, { sellRaw: 1 }).items.some(i => i.highShop === it.highShop && i.sell > 0)) problems.push('去不了的店还算进了今天能卖');
  }
  problems.length ? fail(`bd2-trade.js：${sample(problems)}`) : ok('出售日价、去不了的店、已买数、天赋体检、保留量、契约书不卖、今天已进账、今天收益、食谱页签、默认不卖资源类、日历、料理利润、各图材料、吸收推荐、跑商设置、采购单挑店都正确');
  const real = path.join(ROOT, 'captures', 'account', 'trade-data.json');
  if (!fs.existsSync(real)) return info('还没有 trade-data.json（插件 0.1.20 进游戏登录后才写），跳过真实数据核对');
  const rd = JSON.parse(fs.readFileSync(real, 'utf8'));
  // 「允许出售多余原材料」默认关：出售列表里只有料理成品，没有任何原材料；采购单不算高价转卖
  {
    const off = TR.today(d, { sellCats: { contract: true, 'gear-mat': true }, contractRecruits: 0 });
    const rawIn = off.items.filter(i => i.category !== 'dish');
    if (rawIn.length || off.shops.some(g => g.items.some(i => i.category !== 'dish'))) problems.push(`原材料开关关着，出售列表里还有原材料：${rawIn.map(i => i.name).join('、')}`);
    const on = TR.today(d, { sellRaw: 1 });
    if (!on.items.some(i => i.category !== 'dish' && i.sell > 0)) problems.push('原材料开关打开后应能卖原材料');
    if (TR.buySheet(sd, {}).lots.some(l => l.shop === 108 && l.product === 1)) problems.push('原材料开关关着，采购单不该再为高价转卖买素材');
    const pl = TR.plan({});
    if (pl.sellRaw !== 0) problems.push(`trade-plan 默认 sellRaw 应为 0，实际 ${pl.sellRaw}`);
  }
  // 跑图顺序：拿完的不跑、料理缺口在前、剩得多 / 没读到的在前、按卡带归拢；默认不自动跑图
  {
    const m = (pack, map, left, gap = false) => ({ pack, map, left, gap, open: true, name: `${pack}-${map}` });
    const order = TR.mapOrder([m(1, 11, 3), m(1, 12, 0), m(2, 21, -1), m(3, 31, 5, true), m(2, 22, 9), m(1, 13, 8), { ...m(4, 41, 7), open: false }]).map(x => x.name);
    const want = ['3-31', '2-21', '2-22', '1-13', '1-11'];
    if (JSON.stringify(order) !== JSON.stringify(want)) problems.push(`跑图顺序不对：${JSON.stringify(order)}，应为 ${JSON.stringify(want)}`);
    // 12-22：有价值时最值钱的几张（= 今天剩的吸收次数）排最前，其余再按卡带归拢
    const v = (pack, map, value) => ({ ...m(pack, map, 5), value });
    const byValue = TR.mapOrder([v(1, 11, 100), v(1, 12, 900), v(2, 21, 800), v(2, 22, 50), v(3, 31, 700)], 2).map(x => x.name);
    if (JSON.stringify(byValue) !== JSON.stringify(['1-12', '2-21', '3-31', '1-11', '2-22'])) problems.push(`按价值排的跑图顺序不对：${JSON.stringify(byValue)}`);
    // 12-22：按账号的吸收次数定今天跑几张。满级三个角色 / 只有一个一级 / 一个都没有 / 最后一天 / 关掉走过去开
    const q = (left, uses, daily, days, walk) => { const r = TR.mapQuota({ left, uses, daily, days, walk }); return [r.absorb, r.future, r.walk, r.later].join(','); };
    for (const [got, exp] of [[q(79, 21, 21, 6), '21,58,0,58'], [q(79, 3, 3, 6), '3,18,9,67'], [q(79, 0, 0, 6), '0,0,12,67'], [q(50, 7, 7, 0), '7,0,43,0'], [q(79, 3, 3, 6, 0), '3,18,0,76'], [q(5, 21, 21, 6), '5,0,0,0'], [q(0, 21, 21, 6), '0,0,0,0']])
      if (got !== exp) problems.push(`跑图配额不对：${got}，应为 ${exp}`);
    {
      // 每天照配额跑，周重置前一定跑完（吸收 + 走过去开），也不会有哪天比第一天多走
      for (const daily of [0, 3, 6, 7, 14, 21]) {
        let left = 79, first = -1;
        for (let days = 6; days >= 0; days--) { const r = TR.mapQuota({ left, uses: daily, daily, days }); if (first < 0) first = r.walk; if (r.walk > first) problems.push(`每天吸收 ${daily} 次：剩 ${days} 天时要走 ${r.walk} 张，比第一天 ${first} 多`); left -= r.absorb + r.walk; }
        if (left !== 0) problems.push(`每天吸收 ${daily} 次：一周后还剩 ${left} 张没跑`);
      }
      const o = TR.mapOrder([v(1, 11, 900), v(1, 12, 800), v(2, 21, 700), v(2, 22, 600), v(3, 31, 500), v(3, 32, 0)], TR.mapQuota({ left: 5, uses: 1, daily: 1, days: 1 })).map(x => x.name);
      if (JSON.stringify(o) !== JSON.stringify(['1-11', '2-21', '2-22', '3-32', '1-12', '3-31'])) problems.push(`按配额排的跑图顺序不对：${JSON.stringify(o)}`);
    }
    const cs = fs.readFileSync(path.join(ROOT, 'tools', 'MapRun.cs'), 'utf8');
    if (!cs.includes('q.Future = (int)Math.Min(rest, (long)q.Days * q.Daily);') || !cs.includes('(rest - q.Future + q.Days) / (q.Days + 1)')) problems.push('插件 MapQuotaOf 的算法和终端 mapQuota 对不上了，两边一起改');
    const pm = TR.plan({});
    if (pm.map?.on !== false || pm.map?.walk !== 1 || pm.map?.collect !== 1 || pm.map?.talents !== 1 || pm.map?.way !== 1 || pm.map?.speed !== 1 || pm.map?.hide !== 1 || pm.map?.spread !== 1 || pm.map?.max !== 0) problems.push(`trade-plan 跑图默认值不对：${JSON.stringify(pm.map)}`);
  }
  const text = JSON.stringify([TR.today(rd, {}).income, TR.recipes(rd).map(x => x.profit)]);
  /NaN/.test(text) ? fail('跑商真实数据算出 NaN') : ok(`跑商真实数据：出售 ${rd.sell?.length ?? 0} 行、商品 ${rd.products?.length ?? 0}、料理 ${rd.recipes?.length ?? 0}、种子${rd.seedKnown ? '已读到' : '未读到'}`);
});

head('安装路径');
guard('安装路径', () => {
  const tools = path.join(ROOT, 'tools');
  const bad = fs.readdirSync(tools).filter(f => f.endsWith('.mjs') && /import\.meta\.url\)\.path/.test(fs.readFileSync(path.join(tools, f), 'utf8')));
  if (bad.length) return fail(`这些脚本直接用网址的 pathname 当路径，中文 / 空格文件夹里会跑错位置，改用 fileURLToPath：${bad.join('、')}`);
  // 真的放进带中文和空格的文件夹跑一次：锁文件刚写过时 guide-sync 会直接退出，不联网
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'bd2 路径-'));
  try {
    fs.mkdirSync(path.join(dir, 'tools')); fs.mkdirSync(path.join(dir, 'captures', 'guides'), { recursive: true });
    for (const f of ['guide-sync.mjs', 'gk-fetch.mjs', 'script-output.mjs']) fs.copyFileSync(path.join(tools, f), path.join(dir, 'tools', f));
    fs.writeFileSync(path.join(dir, 'captures', 'guides', 'sync.lock'), '0');
    const r = spawnSync(process.execPath, [path.join(dir, 'tools', 'guide-sync.mjs')], { encoding: 'utf8', timeout: 20000, windowsHide: true });
    /已有同步在运行/.test(r.stdout) ? ok('安装在带中文和空格的文件夹里，同步脚本能找对位置') : fail(`带中文和空格的文件夹里同步脚本找错位置：${(r.stdout + r.stderr).trim().slice(0, 200)}`);
  } finally { fs.rmSync(dir, { recursive: true, force: true }); }
});

// ---------- 攻略库脚本抓 GameKee：先直连，连不上改走终端中转，两条路都不通时说清原因（12-16，issue #5） ----------
head('GameKee 连接');
try {
  const tools = path.join(ROOT, 'tools'), problems = [];
  const { createGk, parseRelayLine } = await import(pathToFileURL(path.join(tools, 'gk-fetch.mjs')));
  const W = 'https://www.gamekee.com/a', A = 'https://api-cdn.gamekee.com/b';
  // 假网络：site(url) 是网站、relay(请求) 是终端中转，抛错 = 连不上；seen 记下每次走的哪条路
  const net = (site, relay, opts = {}) => {
    const seen = [], lines = []; let time = 0;
    const timeout = () => Object.assign(new TypeError('fetch failed'), { cause: Object.assign(new Error('Connect Timeout Error'), { code: 'UND_ERR_CONNECT_TIMEOUT' }) });
    const fake = async (url, init) => {
      if (!url.startsWith('http://127.0.0.1:4999/api/gk')) { seen.push('直连'); const r = site(url); if (r) return new Response(r.text ?? '{}', { status: r.status ?? 200 }); time += 10000; throw timeout(); }
      const asked = JSON.parse(init.body); seen.push('中转'); const r = relay(asked);
      if (r.error) time += 20000;
      return new Response(JSON.stringify(r.error ? { ok: false, error: `GameKee 请求失败：${r.error}` } : { ok: true, status: r.status ?? 200, text: r.text ?? '{}' }));
    };
    return { seen, lines, gk: createGk({ port: '4999', fetch: fake, log: l => lines.push(l), now: () => time, ...opts }) };
  };
  const check = (name, got, want) => { if (JSON.stringify(got) !== JSON.stringify(want)) problems.push(`${name}：得到 ${JSON.stringify(got)}，应为 ${JSON.stringify(want)}`); };
  const caught = async run => { try { await run(); return null; } catch (error) { return error; } };
  {
    const t = net(() => ({ status: 503 }), () => ({}));
    check('直连通时网站报错不改走中转', [(await t.gk(W)).status, t.seen, t.lines], [503, ['直连'], []]);
  }
  {
    let asked; const t = net(() => null, q => { asked = q; return { status: 404, text: '没有' }; });
    const first = await t.gk(W, { method: 'POST', body: '{"id":1}', headers: { Referer: 'https://www.gamekee.com/zsca2/' } }); await t.gk(W);
    check('直连不通改走中转、之后不再试直连', t.seen, ['直连', '中转', '中转']);
    check('中转的请求和结果', [asked.url, first.status, first.ok, first.text], [W, 404, false, '没有']);
    check('改走中转只记一行', t.lines.map(l => parseRelayLine(l)?.host), ['www.gamekee.com']);
    await t.gk(A); check('每个域名各自判断', t.seen.slice(3), ['直连', '中转']);
  }
  {
    const t = net(() => null, () => ({})); await Promise.all(Array.from({ length: 6 }, () => t.gk(W)));
    check('同时发 6 个请求只有一个去试直连', t.seen.filter(x => x === '直连').length, 1);
  }
  {
    let n = 0; const t = net(() => (++n === 2 ? null : {}), () => ({}));
    for (let i = 0; i < 3; i++) await t.gk(W);
    check('偶尔断一次只有那一个请求走中转', [t.seen, t.lines], [['直连', '直连', '中转', '直连'], []]);
  }
  {
    const t = net(() => null, () => ({ error: '操作超时' })), error = await caught(() => t.gk(W));
    check('两条路都不通的报错', [error?.message, error?.giveUp], ['连不上 www.gamekee.com。直连：连接超时，UND_ERR_CONNECT_TIMEOUT；终端中转：操作超时', true]);
  }
  {
    const t = net(() => null, () => ({}), { port: '' }), error = await caught(() => t.gk(W));
    check('手动跑脚本只直连', [t.seen, error?.giveUp, /不是由终端启动/.test(error?.message)], [['直连'], false, true]);
  }
  {
    const t = net(() => ({}), () => ({}), { relayed: { 'www.gamekee.com': '连接超时' } }); await t.gk(W);
    check('前一步已确认直连不通就直接中转', t.seen, ['中转']);
  }
  for (const f of ['guide-crawl.mjs', 'guide-axes.mjs', 'panel-crawl.mjs', 'recipe-crawl.mjs']) {
    const code = fs.readFileSync(path.join(tools, f), 'utf8');
    if (!/import \{ gkFetch \} from '\.\/gk-fetch\.mjs'/.test(code) || /(?<![\w.])fetch\(/.test(code)) problems.push(`${f} 没有统一用 gk-fetch.mjs 的 gkFetch`);
  }
  const server = fs.readFileSync(path.join(tools, 'app', 'LocalServer.cs'), 'utf8');
  if (!/static ProcessStartInfo NodeStartInfo[\s\S]{0,900}EnvironmentVariables\["GLUPY_PORT"\] = Port\.ToString\(\)/.test(server)) problems.push('NodeStartInfo 没把本地服务端口放进 GLUPY_PORT');
  if (!/ServicePoint\.ConnectionLimit = ProxyConnections/.test(server)) problems.push('中转没放宽同时连接数（.NET 默认 2 条，全量扫描会排队超时）');
  if (!/static bool GameKeeHost[\s\S]{0,200}EndsWith\("\.gamekee\.com"/.test(server) || !/!GameKeeHost\(uri\)\) \{ SendJson\(stream, 403/.test(server)) problems.push('中转没有限制只访问 gamekee.com');
  problems.length ? fail(`GameKee 连接：${sample(problems)}`) : ok('攻略库脚本直连不通会改走终端中转，两条路都不通时说清原因');
} catch (error) { fail(`GameKee 连接：检查没跑完：${error.message}`); }

// ---------- 后台脚本崩溃时报出真正的原因，不是「Node.js v26.15.0」；弹窗有退出码、输出末尾和日志路径（12-17，社区评论 #34：立绘刷新 fetch 超时没接住） ----------
head('脚本报错');
try {
  const tools = path.join(ROOT, 'tools'), problems = [];
  const { crashLine, outputTail, PATTERNS } = await import(pathToFileURL(path.join(tools, 'script-output.mjs')));
  // 真的让 node 以各种方式崩溃，拿它的原始输出来认
  const crash = code => { const r = spawnSync(process.execPath, ['--input-type=module', '-e', code], { encoding: 'utf8', timeout: 20000, windowsHide: true }); return { text: `${r.stdout}\n${r.stderr}`, code: r.status ?? 1 }; };
  const cases = [
    ['抛出字符串', `throw '炸了'`, '炸了'],
    ['等待超时 DOMException', `await new Promise((_, no) => setTimeout(() => no(new DOMException('The operation was aborted due to timeout', 'TimeoutError')), 1))`, 'TimeoutError'],
    ['拒绝的不是 Error', `Promise.reject({ a: 1 })`, 'UnhandledPromiseRejection'],
    ['空信息的 Error', `throw new Error('')`, 'Error'],
    ['信息以换行开头', `throw new Error('\\n第二行原因')`, '第二行原因'],
    ['联网失败带 cause', `throw new TypeError('fetch failed', { cause: Object.assign(new Error('connect ECONNREFUSED 127.0.0.1:9'), { code: 'ECONNREFUSED' }) })`, 'connect ECONNREFUSED 127.0.0.1:9'],
    ['普通 Error', `throw new Error('找不到公开索引')`, '找不到公开索引'],
  ];
  for (const [name, code, want] of cases) {
    const r = crash(code), got = crashLine(r.text, r.code);
    if (r.code === 0) problems.push(`${name}：node 没有崩溃`);
    else if (/^Node\.js v/.test(got) || !got.includes(want)) problems.push(`${name}：得到「${got}」，应含「${want}」`);
  }
  if (crashLine('同步完成，更新 0 篇\n', 0) !== '同步完成，更新 0 篇') problems.push('正常结束没取最后一行');
  const tail = outputTail(Array.from({ length: 50 }, (_, i) => `第 ${i + 1} 行`).join('\n'), 40).split('\n');
  if (tail.length !== 41 || !/省略 10 行/.test(tail[0]) || tail.at(-1) !== '第 50 行') problems.push(`outputTail 截末尾不对：${tail[0]} … ${tail.at(-1)}`);
  // LocalServer.cs 是同一套规则：三条正则逐字相同，Exited 里先 WaitForExit 再取输出，失败时写 exitCode / output / log
  const server = fs.readFileSync(path.join(tools, 'app', 'LocalServer.cs'), 'utf8');
  for (const [name, cs] of [['VERSION', 'NodeVersionLine'], ['ERROR', 'ScriptErrorLine'], ['STACK', 'ScriptStackLine']])
    if (!server.includes(`Regex ${cs} = new Regex(@"${PATTERNS[name].source.replace(/"/g, '""')}")`)) problems.push(`LocalServer.cs 的 ${cs} 和 script-output.mjs 的 ${name} 不一样`);
  const exited = [...server.matchAll(/process\.Exited \+= \(sender, e\) =>\s*\{\s*try\s*\{\s*([^\n]*)/g)].map(m => m[1]);
  if (exited.length < 2 || exited.some(line => !line.startsWith('process.WaitForExit();'))) problems.push('脚本的 Exited 回调没有先 WaitForExit() 再取输出（会漏掉末尾的报错）');
  if (!/WriteSyncFailure\(last, code, text\)/.test(server) || !/SetArtResult\(status, ok, summary, code, text\)/.test(server)) problems.push('攻略库同步 / 立绘刷新失败时没把退出码和输出写进状态文件');
  if (!/"exitCode", status\.ContainsKey\("exitCode"\)[^\n]*"output", Str\(status, "output"\), "log", Str\(status, "log"\)/.test(server)) problems.push('/api/art-status 没给 exitCode / output / log');
  if (!/status\["artError"\]/.test(server)) problems.push('状态里没有立绘刷新失败（artError），页面弹不了窗');
  // guide-sync 用同一套规则，失败步骤带 exitCode / output；页面有弹窗和可展开详情
  const sync = fs.readFileSync(path.join(tools, 'guide-sync.mjs'), 'utf8');
  if (!/from '\.\/script-output\.mjs'/.test(sync) || !/exitCode: code, output: outputTail\(out, 40\)/.test(sync)) problems.push('guide-sync.mjs 没用 script-output.mjs / 失败步骤没带退出码和输出');
  const appJs = fs.readFileSync(path.join(ROOT, 'ui', 'app.js'), 'utf8');
  if (!/App\.showScriptError = /.test(appJs) || !/popScriptError\('攻略库同步失败'/.test(appJs) || !/popScriptError\('立绘刷新失败'/.test(appJs)) problems.push('app.js 没有自动弹出脚本报错');
  for (const f of ['view-axes.js', 'view-settings.js']) if (!/App\.scriptErrorDetail\(/.test(fs.readFileSync(path.join(ROOT, 'ui', f), 'utf8'))) problems.push(`${f} 没显示完整报错（App.scriptErrorDetail）`);
  // 立绘刷新也走 gk-fetch（直连不通改走终端中转），中转放行 BD2DB 三个域名、图片按 base64 原样传
  const art = fs.readFileSync(path.join(tools, 'cache-gear-art.mjs'), 'utf8');
  if (!/import \{ gkFetch, reasonOf \} from '\.\/gk-fetch\.mjs'/.test(art) || /(?<![\w.])fetch\(/.test(art)) problems.push('cache-gear-art.mjs 没有统一用 gk-fetch.mjs');
  for (const host of ['browndust2-db.souseha.com', 'image-bd2db.souseha.com', 'img-bd2db.souseha.com']) if (!server.includes(`"${host}"`)) problems.push(`中转没放行 ${host}`);
  if (!/"base64", Convert\.ToBase64String\(data\)/.test(server)) problems.push('中转不能原样传图片（binary → base64）');
  // 立绘刷新连不上时：退出码 1，最后报出「连不上 …」而不是版本号（假 fetch，不联网；在临时目录跑，不碰 assets/gear）
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'bd2 立绘-'));
  try {
    const fake = `data:text/javascript,${encodeURIComponent("globalThis.fetch = async () => { throw Object.assign(new TypeError('fetch failed'), { cause: Object.assign(new Error('connect ECONNREFUSED 1.2.3.4:443'), { code: 'ECONNREFUSED' }) }); };")}`;
    const r = spawnSync(process.execPath, ['--import', fake, path.join(tools, 'cache-gear-art.mjs')], { cwd: dir, encoding: 'utf8', timeout: 30000, windowsHide: true, env: { ...process.env, GLUPY_PORT: '', GLUPY_GK_RELAY: '' } });
    const got = crashLine(`${r.stdout}\n${r.stderr}`, r.status ?? 1);
    if (r.status !== 1 || !/连不上 browndust2-db\.souseha\.com/.test(got)) problems.push(`立绘刷新连不上时报错不对：退出码 ${r.status}，「${got}」`);
  } finally { fs.rmSync(dir, { recursive: true, force: true }); }
  problems.length ? fail(`脚本报错：${sample(problems)}`) : ok(`脚本报错：${cases.length} 种 node 崩溃都报出真正原因（不是 Node.js 版本号），终端同一规则，页面弹窗带退出码和输出，立绘刷新走中转`);
} catch (error) { fail(`脚本报错：检查没跑完：${error.message}`); }

// ---------- 页面不会空转卡死：第一次读文件还没读完又重画时，读取要等同一个，不能立刻回「没读」（魂之盘页和抽卡页曾经因此整页卡死） ----------
head('页面空转');
{
  // 用假页面真的跑每个 ui/view-*.js：画一次，10 毫秒后（读取 60 毫秒才回来）再画一次，数它一共重画几次
  const CAP = 300, ui = path.join(ROOT, 'ui');
  const any = () => new Proxy(function () { }, { get: (t, k) => k === Symbol.toPrimitive ? () => '' : k === Symbol.iterator ? function* () { } : k === 'then' ? undefined : k === 'length' ? 0 : any(), apply: () => any(), set: () => true });
  const libs = fs.readdirSync(ROOT).filter(f => /^bd2-\w+\.js$/.test(f)).map(f => fs.readFileSync(path.join(ROOT, f), 'utf8'));
  const draws = async source => {
    let n = 0, view = null, thrown = '';
    const el = any(), sleep = ms => new Promise(r => setTimeout(r, ms));
    const base = { view: '', dirty: new Set(), status: null, snapshot: null, analysis: null, store: {}, esc: x => String(x ?? ''), when: () => '', register(name, v) { view = v; this.view = name; }, render() { if (++n <= CAP) try { view.render(el); } catch (error) { thrown = error.message; } } };
    const App = new Proxy(base, { get: (t, k) => k in t ? t[k] : any() });
    const ctx = { App, console, setInterval() { }, clearInterval() { }, setTimeout, clearTimeout, document: any(), location: { hash: '' }, localStorage: any(), navigator: any(), addEventListener() { }, fetch: () => sleep(60).then(() => ({ ok: false, status: 404, json: async () => ({}), text: async () => '' })) };
    ctx.window = ctx;
    vm.createContext(ctx);
    for (const lib of libs) try { vm.runInContext(lib, ctx); } catch { /* 有的要先有账号数据，页面用不到就不管 */ }
    vm.runInContext(source, ctx);
    App.render(); await sleep(10); App.render(); await sleep(300);
    return { n, thrown };
  };
  const problems = [], files = fs.readdirSync(ui).filter(f => /^view-.*\.js$/.test(f));
  // 先用坏写法试一次：抓不到就是这项检查自己失灵了
  const bad = await draws("let at = 0, busy = false; const load = async () => { if (busy) return; busy = true; await fetch(''); busy = false; at = 1; }; App.register('x', { render() { if (!at) load().then(() => App.render()); } });");
  if (bad.n <= CAP) problems.push(`故意写坏的页面只重画 ${bad.n} 次，没抓到`);
  for (const f of files) {
    const source = fs.readFileSync(path.join(ui, f), 'utf8');
    try {
      const r = await draws(source);
      if (r.n > 20) problems.push(`ui/${f} 第一次读取时重画了 ${r.n > CAP ? `${CAP} 次以上` : `${r.n} 次`}，整页会卡死`);
      else if (r.thrown && /fetch\(/.test(source)) problems.push(`ui/${f} 在假页面里画不出来，没测到：${r.thrown}`);
    } catch (error) { problems.push(`ui/${f} 在假页面里载入失败：${error.message}`); }
  }
  problems.length ? fail(`页面空转：${sample(problems)}`) : ok(`${files.length} 个页面第一次读取时再重画都不会空转`);
}

// ---------- 跑商入口（0.3.0 起发布版也开放，标「测试中」；TRADE_ENABLED 改成 false 仍要能整个藏起来，下面用假页面实测） ----------
head('跑商入口');
try {
  const read = (...p) => fs.readFileSync(path.join(ROOT, ...p), 'utf8');
  const appJs = read('ui', 'app.js');
  const html = read('ui', 'index.html');
  const css = read('ui', 'app.css');
  const homeJs = read('ui', 'view-home.js');
  const dailyJs = read('ui', 'view-daily.js');
  const tradeJs = read('ui', 'view-trade.js');
  const problems = [];
  const ON = 'const TRADE_ENABLED = true;';
  if (appJs.split(ON).length !== 2 || !/TRADE_ENABLED/.test(appJs.match(/const App = \{([\s\S]*?)\};/)?.[1] ?? ''))
    problems.push('ui/app.js 里应恰好有一行「const TRADE_ENABLED = true;」并挂到 App');
  const pkg = read('tools', 'package-release.ps1');
  if (/TRADE_ENABLED/.test(pkg)) problems.push('tools/package-release.ps1 还在发布包里关跑商入口');
  if (!/snapshot\.ps1'\) -Action Build -Release/.test(pkg) || !/captures\\build\\release\\AccountSnapshot\.dll/.test(pkg)) problems.push('tools/package-release.ps1 没有用 -Release 编译插件或没取 release 目录的 DLL');
  if (!/internal const bool TradeEnabled = true;/.test(read('tools', 'AssistantUI.cs'))) problems.push('tools/AssistantUI.cs 的 TradeEnabled 应为 true');
  if (!/<h1>跑商 <span class="tag warn"[^>]*>测试中<\/span>/.test(tradeJs) || !/Heading\("跑商（测试中）"\)/.test(read('tools', 'TradeRunner.cs'))) problems.push('终端跑商页或 F10 跑商页没标「测试中」');
  if (!/DailyDefaultOffIds = \{[^}]*"trade"/.test(read('tools', 'DailyTasks.cs'))) problems.push('一键日常里的跑商应默认关');
  const fresh = createRequire(import.meta.url)('../bd2-trade.js').plan({});
  const autoOn = ['cook', 'absorb', 'steal', 'buy', 'loop', 'map'].filter(k => fresh[k].on);
  if (autoOn.length || fresh.sellRaw) problems.push(`没设置过的新玩家不该默认打开：${[...autoOn, fresh.sellRaw ? 'sellRaw' : ''].filter(Boolean).join('、')}`);
  // 页面直接引用的图片要在、而且没被 .gitignore 挡住（挡住就进不了发布包，玩家看到裂图）
  for (const [, src] of html.matchAll(/<img[^>]*\ssrc="\/([^"]+)"/g)) {
    if (!fs.existsSync(path.join(ROOT, src))) problems.push(`ui/index.html 引用的 ${src} 不存在`);
    else if (fs.existsSync(path.join(ROOT, '.git')) && spawnSync('git', ['check-ignore', '-q', src], { cwd: ROOT, windowsHide: true }).status === 0) problems.push(`ui/index.html 引用的 ${src} 被 .gitignore 挡住，进不了发布包`);
  }
  if (!/\/define:RELEASE/.test(read('tools', 'snapshot.ps1'))) problems.push('tools/snapshot.ps1 缺少 -Release 的 /define:RELEASE');
  const releaseAppJs = appJs.replace(ON, 'const TRADE_ENABLED = false;');
  const navLink = html.match(/<a[^>]*data-view="trade"[^>]*>/)?.[0] ?? '';
  if (!navLink) problems.push('ui/index.html 找不到 data-view="trade" 侧栏链接（应保留结构仅隐藏）');
  else if (!/\bhidden\b/.test(navLink)) problems.push('ui/index.html 侧栏跑商链接没有默认 hidden');
  if (!/#nav a\[hidden\]\s*\{\s*display:\s*none;\s*\}/.test(css)) problems.push('ui/app.css 缺少 #nav a[hidden] { display: none; }');
  if (/#trade|data-view="trade"|跑商|跑图/.test(homeJs)) problems.push('总览（ui/view-home.js）源码里还有跑商 / 跑图入口');
  // 假页面实测：#trade 回到总览，侧栏链接 hidden=true，总览与日常输出没有可见跑商入口
  const makeEl = () => ({ innerHTML: '', dataset: {}, classList: { toggle() { }, add() { }, remove() { }, contains() { return false; } }, style: {}, hidden: false, scrollTop: 0, querySelector: () => makeEl(), querySelectorAll: () => [] });
  const navTrade = { ...makeEl(), hidden: true };
  const views = new Map([['home', makeEl()], ['daily', makeEl()], ['trade', makeEl()]]);
  const fakeDoc = {
    scripts: [],
    documentElement: { dataset: {} },
    body: makeEl(),
    head: { append(s) { s.onerror?.(); } },
    createElement: () => ({ ...makeEl(), remove() { } }),
    querySelector: s => {
      if (s === '#nav a[data-view="trade"]') return navTrade;
      const m = s.match(/^#view-(\w+)$/);
      return m ? (views.get(m[1]) ?? makeEl()) : makeEl();
    },
    querySelectorAll: s => (s === '#nav a[data-view]' ? [{ dataset: { view: 'home' }, ...makeEl() }, { dataset: { view: 'trade' }, ...navTrade }] : s === '#main > .view' ? [...views.values()] : []),
    addEventListener() { },
    dispatchEvent() { },
  };
  const sandbox = {
    console, setInterval() { return 0; }, clearInterval() { }, setTimeout() { return 0; }, clearTimeout() { },
    MutationObserver: class { observe() { } },
    CustomEvent: class { },
    performance: { now: () => 0 },
    BD2GearAI: { OPT: [] },
    BD2Outfit: { setCOverrides() { } },
    document: fakeDoc,
    window: null,
    location: { hash: '#trade', replace() { } },
    localStorage: { getItem() { return null; }, setItem() { } },
    addEventListener() { },
    fetch: async () => ({ ok: false, json: async () => ({}), text: async () => '' }),
  };
  sandbox.window = sandbox;
  sandbox.globalThis = sandbox;
  vm.createContext(sandbox);
  vm.runInContext(releaseAppJs, sandbox);
  vm.runInContext(homeJs, sandbox);
  vm.runInContext(dailyJs, sandbox);
  vm.runInContext(tradeJs, sandbox);
  await sandbox.App.start();
  if (sandbox.App.TRADE_ENABLED !== false) problems.push(`App.TRADE_ENABLED 应为 false，实际 ${sandbox.App.TRADE_ENABLED}`);
  if (navTrade.hidden !== true) problems.push('侧栏跑商链接 hidden 应为 true');
  if (sandbox.App.views.trade) problems.push('TRADE_ENABLED=false 时不应注册 App.views.trade');
  if (sandbox.App.view !== 'home') problems.push(`#trade 应回到 home，实际进了 ${sandbox.App.view}`);
  sandbox.App.snapshot = { capturedAt: '2026-12-20T00:00:00Z', characters: [], costumes: [], gear: [], characterCount: 0, costumeCount: 0, gearCount: 0, resources: { balances: {} } };
  sandbox.App.analysis = { counts: { gear: 0, mismatch: 0, mismatchDefault: 0, locked: 0, lockSuggest: 0 }, carry: [], lockSuggest: [], wash: [], washBudget: { spend: 0, crystals: 0 }, tier: { why: '—' }, doom: null };
  sandbox.App.error = '';   // 假环境没有快照，start() 会留下「还没有账号快照」；不清掉两页都只画这一句，下面等于没查
  sandbox.App.dirty.add('home');
  sandbox.App.render();
  if (!/资源与抽取/.test(views.get('home').innerHTML)) problems.push('总览没画出内容，这项检查等于没查');
  if (/跑商|跑图|#trade|data-view="trade"/.test(views.get('home').innerHTML)) problems.push('总览渲染结果里出现了跑商入口');
  sandbox.App.status = { plugin: { state: 'on', name: 'test' }, daily: { running: false, tasks: [{ id: 'customer', name: '常客', ready: true, enabled: true }, { id: 'trade', name: '跑商', ready: true, enabled: false }] } };
  sandbox.App.view = 'daily';
  sandbox.App.dirty.add('daily');
  sandbox.App.render();
  if (!/data-row="customer"/.test(views.get('daily').innerHTML)) problems.push('日常页没画出清单，这项检查等于没查');
  if (/data-row="trade"|>跑商</.test(views.get('daily').innerHTML)) problems.push('日常页渲染结果里还列出了跑商项');
  // 黄金竞技场：关着在清单最后、不占选项；开着跟在镜中之战后面（与助手 ApplyDailyOrder 同一规则）
  const arenaRows = on => {
    sandbox.App.status = { plugin: { state: 'on', name: 'test' }, daily: { running: false, tasks: [['colosseumauto', on], ['pvpauto', true], ['customer', true], ['remain', true]].map(([id, enabled]) => ({ id, name: id, ready: true, enabled })) } };
    sandbox.App.dirty.add('daily');
    sandbox.App.render();
    const html = views.get('daily').innerHTML;
    return { rows: [...html.matchAll(/data-row="([^"]+)"/g)].map(m => m[1]).join(','), option: /colosseumMode/.test(html) };
  };
  const arenaOff = arenaRows(false), arenaOn = arenaRows(true);
  if (arenaOff.rows !== 'pvpauto,customer,remain,colosseumauto' || arenaOff.option) problems.push(`黄金竞技场关着时应在最后且不占选项，实际 ${arenaOff.rows}，选项 ${arenaOff.option}`);
  if (arenaOn.rows !== 'pvpauto,colosseumauto,customer,remain' || !arenaOn.option) problems.push(`黄金竞技场开着时应跟在镜中之战后面，实际 ${arenaOn.rows}，选项 ${arenaOn.option}`);
  problems.length ? fail(`跑商入口：${sample(problems)}`) : ok('跑商入口：发布版也开放、标「测试中」，新玩家默认不买不偷不跑图；开关改成 false 时侧栏、总览、日常都不显示入口');
} catch (error) { fail(`跑商入口：检查没跑完：${error.message}`); }

// ---------- 分解档位、跑商确认窗 ----------
try {
  const problems = [];
  const AI = require('../bd2-gearai.js');
  const tierOf = (gold, talent, rice, extra = {}) => AI.resourceTier({ resources: { balances: { 金币: gold, 天赋神药: talent, 免费米饭: rice } } }, { ...AI.DEFAULTS, ...extra }).tier;
  const cases = [
    ['金币够、没米饭', tierOf(3e8, 2e6, 0), 'rich'], ['金币够、米饭满', tierOf(3e8, 2e6, 30000), 'rich'], ['金币够、缺神药', tierOf(3e8, 0, 0), 'rich'],
    ['缺金币、米饭满', tierOf(1e6, 2e6, 30000), 'gold'], ['两样都缺', tierOf(1e6, 1e3, 30000), 'poor'], ['自己把线调高', tierOf(3e8, 2e6, 0, { goldLow: 5e8 }), 'gold'],
  ];
  for (const [name, got, want] of cases) if (got !== want) problems.push(`${name}：应为 ${want}，实际 ${got}`);
  if ('riceFull' in AI.DEFAULTS) problems.push('米饭线还在默认设置里');
  problems.length ? fail(`分解档位：${sample(problems)}`) : ok(`分解档位：${cases.length} 种余额都对，米饭不影响，两条线能自己改`);
} catch (error) { fail(`分解档位：检查没跑完：${error.message}`); }
try {
  const problems = [];
  const read = f => fs.readFileSync(path.join(ROOT, f), 'utf8');
  const game = read('tools/TradeGame.cs'), runner = read('tools/TradeRunner.cs');
  const tick = game.slice(game.indexOf('void TradePopupTick()'), game.indexOf('IEnumerator TradePopupWait()'));
  if (!/TradePopupTick\(\);/.test(runner)) problems.push('TickTrade 没调 TradePopupTick');
  if (!/TradePopupReset\(\);/.test(runner)) problems.push('开始一轮时没清确认窗记录');
  const cancel = tick.indexOf('OnClickUI(cancel.gameObject)'), okAt = tick.indexOf('OnClickUI(ok.gameObject)');
  if (cancel < 0 || okAt < 0 || cancel > okAt) problems.push('有「取消」的窗必须先按「取消」');
  if (!/if \(priced \|\| !TradeShown\(ok\)\) CraftCloseUi\(popup\); else popup\.OnClickUI\(ok\.gameObject\)/.test(tick)) problems.push('标了价格的窗可能会按到「确定」');
  const byName = ['DailyCraft', 'TradeGame', 'TradeRunner', 'MapRun', 'SoulAuto'].filter(f => /(?:CraftUi|Open)<MessagePopupUI>/.test(read(`tools/${f}.cs`).replace(/^\s*\/\/.*$/gm, '')));
  if (byName.length) problems.push(`${byName.join('、')} 还在按类名找确认窗，永远找不到（要用 ConfirmPopup）`);
  if (/CraftErrorPopupSeen\(/.test(game + runner + read('tools/MapRun.cs'))) problems.push('跑商还在把确认窗当错误窗整轮停');
  problems.length ? fail(`跑商确认窗：${sample(problems)}`) : ok('跑商确认窗：每帧处理，能取消的按「取消」，标了价格的绝不按「确定」');
} catch (error) { fail(`跑商确认窗：检查没跑完：${error.message}`); }

// ---------- 断线就全部停下，窗留给玩家按（主人 12-23） ----------
try {
  const problems = [];
  const src = Object.fromEntries(fs.readdirSync(path.join(ROOT, 'tools')).filter(f => f.endsWith('.cs')).map(f => [f, fs.readFileSync(path.join(ROOT, 'tools', f), 'utf8').replace(/\/\/[^"\r\n]*$/gm, '')]));
  const need = [
    ['GearAssistant.cs', /TickNetLost\(data\);\s*bool ready = data && !NetLost\(\);/, '断线窗开着时 gameReady 没变成 false'],
    ['GearAssistant.cs', /InitNetLost\(\);/, '没装断线窗的旁观'],
    ['GearAssistant.cs', /if \(!ready\)\s*\{\s*string why = NetWhy\(\);\s*TradeAbort\(why\);\s*if \(opsMode != 0\) OpsFinish\([^;]+;\s*if \(sendQueue != null\) Finish\([^;]+;\s*if \(doomQueue != null\) DoomFinish\(/, '断线时跑商 / 一键升级 / 穿戴 / 末日之书没一起停'],
    ['DailyRunner.cs', /if \(NetLost\(\)\) return NetWhy\(\);\s*if \(!gameReady\) return/, '一键日常断线时不停'],
    ['DailyBattle.cs', /if \(!gameReady\) \{ lost = /, '后台战斗断线时不停'],
    ['SoulAuto.cs', /if \(!self\.gameReady\) return NetWhy\(\)/, '魂之盘断线时不停'],
    ['DailyCraft.cs', /yield return top\.Current;\s*if \(!gameReady\)\s*\{[^}]*CraftEnd\(/, '制作断线时不停'],
    ['TradeGame.cs', /if \(!gameReady\) throw new TradeFail\(what/, '跑商 / 跑图断线时不停'],
    ['TradeGame.cs', /if \(!gameReady \|\| NetLost\(\)\) throw new TradeFail\("进卡带前"[^\r\n]*\s*TradeSay\("进卡带 "/, '断线窗开着还会切换卡带'],
    ['FishingAssistant.cs', /if \(active && GearAssistant\.NetLost\(\)\) Stop\(/, '自动钓鱼断线时不停'],
  ];
  for (const [f, re, why] of need) if (!re.test(src[f] ?? '')) problems.push(`${why}（${f}）`);
  for (const [f, text] of Object.entries(src)) if (f !== 'TradeTest.cs' && f !== 'NetLost.cs' && /LostPopup\(\)/.test(text)) problems.push(`${f} 会碰断线窗，窗要留给玩家按`);
  if (/OnClickUI/.test(src['NetLost.cs'] ?? 'OnClickUI')) problems.push('NetLost.cs 会按断线窗的按钮');
  problems.length ? fail(`断线就停：${sample(problems)}`) : ok('断线就停：日常、后台战斗、魂之盘、制作、升级、穿戴、钓鱼、跑商跑图都停，断线窗留给玩家按');
} catch (error) { fail(`断线就停：检查没跑完：${error.message}`); }

// ---------- Issue #11 / #12 / #10 回归检查 ----------
head('Issue #11 / #12 / #10');
guard('Issue #11 / #12 / #10', () => {
  const problems = [];
  const read = f => fs.readFileSync(path.join(ROOT, f), 'utf8');
  // #11：随从奖励点随从前检查恶魔城 / 末日之书场上随从存在性
  const tasksCs = read('tools/DailyTasks.cs');
  const followersBody = tasksCs.slice(tasksCs.indexOf('IEnumerator DailyFollowers('), tasksCs.indexOf('IEnumerator DailyGuild('));
  if (!/CastleOnField\(\)/.test(followersBody) || !/DoomOnField\(\)/.test(followersBody)) problems.push('#11：DailyFollowers 点随从前没检查 CastleOnField / DoomOnField');
  if (!/FindFieldEvilCastleRewardObject\(\)\s*!=\s*null/.test(tasksCs) || !/FindFieldTotalWarRewardObject\(/.test(tasksCs)) problems.push('#11：缺少 FindFieldEvilCastleRewardObject / FindFieldTotalWarRewardObject 空检查');
  if (!/跳过点随从合并领取，改为逐个补领/.test(followersBody)) problems.push('#11：缺少场上随从缺失时的跳过日志');
  // #12：shopLabel 在 npc 为空时回退 map；view-trade.js 不再只按 s.npc 过滤商店
  const TR = require(path.join(ROOT, 'bd2-trade.js'));
  const shopData = { packs: [{ id: 1, tag: '主线 1' }], shops: [{ id: 10, packId: 1, pack: '血骑士', npc: '', map: '卢戈镇', reach: true }, { id: 11, packId: 1, pack: '主线 1', npc: '', map: '主线 1', reach: true }, { id: 12, packId: 1, pack: '血骑士', npc: '老商人', map: '卢戈镇', reach: false }] };
  if (TR.shopLabel(shopData, 10) !== '主线 1 · 卢戈镇') problems.push(`#12：shopLabel npc 为空未回退 map：${TR.shopLabel(shopData, 10)}`);
  if (TR.shopLabel(shopData, 11) !== '主线 1') problems.push(`#12：shopLabel map 与 where 相同时重复拼接：${TR.shopLabel(shopData, 11)}`);
  if (TR.shopLabel(shopData, 12) !== '主线 1 · 老商人') problems.push(`#12：shopLabel 有 npc 时应优先显示 npc：${TR.shopLabel(shopData, 12)}`);
  const viewTrade = read('ui/view-trade.js');
  if (/\.filter\(s => s\.npc\)/.test(viewTrade)) problems.push('#12：view-trade.js 仍在只按 s.npc 过滤商店');
  if (!/hasReach \? s\.reach === true/.test(viewTrade) || !/暂不可达/.test(viewTrade)) problems.push('#12：view-trade.js 缺少按 reach 筛选或保留不可达已选项');
  // #10：DailyCraft.cs 原生自动炼金与普通清单缺料跳过；view-gear.js 材料卡片口径
  const craftCs = read('tools/DailyCraft.cs');
  if (!/CraftTryAutoAlchemy\(/.test(craftCs) || !/commonUICraftResources/.test(craftCs) || !/_objAlchemyButton/.test(craftCs) || !/_objAlchemyEnable/.test(craftCs) || !/_textCatalystCount/.test(craftCs)) problems.push('#10：DailyCraft.cs 缺少自动炼金核心反射或协程');
  const driverBody = craftCs.slice(craftCs.indexOf('IEnumerator CraftPlanDriver('), craftCs.indexOf('void CraftSkip('));
  if (!/CraftTryAutoAlchemy\(/.test(driverBody) || !/CraftSkip\(item, name,/.test(driverBody)) problems.push('#10：CraftPlanDriver 未接入自动炼金与跳过逻辑');
  if (!/else CraftEnd\(\(skipped > 0 \? "能做的都做了，" \+ skipped \+ " 个配方跳过/.test(driverBody)) problems.push('#10：普通清单模式未更新跳过汇总文案');
  const viewGear = read('ui/view-gear.js');
  if (!/需炼金补足/.test(viewGear) || !/directCoverage/.test(viewGear) || !/needAlchemy/.test(viewGear)) problems.push('#10：view-gear.js 顶部材料卡片未显示直接库存与炼金补足口径');
  // 装备制作：自动跳过过场动画 + 分解前按标准档位先强化再分解
  if (!/static bool CraftSkipEffect\(\)/.test(craftCs) || !/effect\.StopAllCoroutines\(\)/.test(craftCs) || !/effect\.EndProcess\(\)/.test(craftCs)) problems.push('DailyCraft.cs 缺少 CraftSkipEffect（StopAllCoroutines + EndProcess）');
  if (!/IEnumerator CraftUpgradeForBreak\(/.test(craftCs) || !/craftDismantleLevels/.test(craftCs) || !/UpgradeTries\(item, table, out lack, out stop\)/.test(craftCs) || !/OpsSend\("upgrade", inst\)/.test(craftCs)) problems.push('DailyCraft.cs 缺少 CraftUpgradeForBreak 或 dismantleLevels 解析');
  if (!/CraftUpgradeForBreak\(/.test(craftCs.slice(craftCs.indexOf('IEnumerator CraftFilterAndBreak('), craftCs.indexOf('IEnumerator CraftPlanDriver(')))) problems.push('CraftFilterAndBreak 未接入 CraftUpgradeForBreak');
  const craftJs = read('bd2-craft.js');
  const AI = require(path.join(ROOT, 'bd2-gearai.js'));
  const Craft = require(path.join(ROOT, 'bd2-craft.js'));
  globalThis.BD2GearAI = AI;
  const richMeta = Craft.dismantleLevelsFor({ tier: 'rich', why: '金币充足' });
  const poorMeta = Craft.dismantleLevelsFor({ tier: 'poor', why: '缺金币且缺天赋神药' });
  const goldMeta = Craft.dismantleLevelsFor({ tier: 'gold', why: '缺金币、不缺天赋神药' });
  if (JSON.stringify(richMeta?.levels) !== JSON.stringify({ 1: 7, 2: 7, 3: 8, 4: 7 })) problems.push(`dismantleLevelsFor(rich) 不对：${JSON.stringify(richMeta)}`);
  if (JSON.stringify(poorMeta?.levels) !== JSON.stringify({ 1: 4, 2: 4, 3: 4, 4: 4 })) problems.push(`dismantleLevelsFor(poor) 不对：${JSON.stringify(poorMeta)}`);
  if (JSON.stringify(goldMeta?.levels) !== JSON.stringify({ 1: 5, 2: 0, 3: 0, 4: 5 })) problems.push(`dismantleLevelsFor(gold) 不对：${JSON.stringify(goldMeta)}`);
  const sampleJson = Craft.customPlanJson({ rows: [] }, { keepQuality: 3, batchSize: 5, tier: { tier: 'rich', why: '金币充足' } }, '2026-12-29T00:00:00Z');
  if (JSON.stringify(sampleJson.dismantleLevels) !== JSON.stringify({ 1: 7, 2: 7, 3: 8, 4: 7 }) || sampleJson.dismantleTier !== '金币充足') problems.push(`customPlanJson 未带 dismantleLevels：${JSON.stringify(sampleJson)}`);
  if (!/dismantleLevelsFor/.test(craftJs) || !/dismantleLevels/.test(viewGear) || !/dismantleTier/.test(viewGear)) problems.push('bd2-craft.js 或 ui/view-gear.js 未同步 dismantleLevels / dismantleTier');
  problems.length ? fail(`Issue #11/#12/#10：${sample(problems)}`) : ok('Issue #11 随从存在性检查、#12 跑商商店回退与筛选、#10 自动炼金、跳过制作动画与分解前强化均已通过');
});

// ---------- 汇总 ----------
const count = level => results.filter(r => r.level === level).length;
console.log(`\n体检完成：${count('FAIL')} 项失败，${count('WARN')} 项提醒，${count('OK')} 项通过`);
process.exit(count('FAIL') ? 1 : 0);
