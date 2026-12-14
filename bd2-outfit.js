// 服装数据：wiki 服装表 data/part*.js（梯度、抽取标签、投入建议、各等级 SP / CD）+ 游戏快照 costumes[]（等级、潜能）→ 逐套匹配、练度进度、C 服装判定
(function (root) {
  'use strict';
  const TAGW = t => /必抽|限定必抽|必抽限定/.test(t) && !/必抽\+0/.test(t) ? 5 : /建议抽/.test(t) ? 4 : /可抽|开图鉴|必抽\+0|限定/.test(t) ? 3 : /看需求/.test(t) ? 2 : /慎抽|PVP|糕手|联动/.test(t) ? 1 : 0;
  const TIERW = t => ({ T0: 6, 'T0.5': 5, T1: 4, 'T1.5': 3, T2: 2, T3: 1 })[t] || 0;
  const isFree = (tag, inv) => /免费|白送\+5|送\+5/.test(tag + inv);
  const norm = text => String(text ?? '').replace(/[\s·・\-—「」『』《》()（）!！?？,，.。:：~～]/g, '').toLowerCase();
  // 「叛夜」⊂「背叛之夜」这类 wiki 与客户端译名差异：短名按顺序出现在长名里即视为同一套
  const subseq = (short, long) => { let i = 0; for (const ch of long) if (ch === short[i]) i++; return short.length >= 2 && i === short.length; };

  const items = (root.BD ?? []).map(row => {
    const [role, attr, dmg, pos, skin, tier, pve, boss, brawl, pvp, tag, inv, brief, spS, cdS, cid, idx] = row;
    const sp = String(spS).split('/').map(Number), cd = String(cdS).split('/').map(Number);
    const nums = [...String(inv).matchAll(/\+(\d)/g)].map(m => +m[1]);
    let min = nums.length ? Math.min(...nums) : 0, goal = nums.length ? Math.max(...nums) : 0;
    if (/拉满|抽满/.test(inv)) goal = 5;
    const free = isFree(tag, inv); if (free) { min = 5; goal = 5; }
    // wiki 投入建议里写了等级（+N / 拉满 / 免费送满）；没写的（「pvp服装」「不抽」）保底 / 毕业线只是占位的 +0
    const lined = nums.length > 0 || free || /拉满|抽满/.test(inv);
    const cuts = [], cdcuts = [];
    for (let i = 1; i <= 5; i++) { if (sp[i] < sp[i - 1]) cuts.push(i); if (cd[i] < cd[i - 1]) cdcuts.push(i); }
    const tw = TAGW(tag);
    const score = tw * 10 + Math.max(TIERW(tier), TIERW(boss)) + (pos === '辅助' ? .5 : 0);
    return { key: `${cid}-${idx}`, role, attr, dmg, pos, skin, tier, pve, boss, brawl, pvp, tag, inv, brief, sp, cd, cid, idx, min, goal, lined, free, cuts, cdcuts, tw, score };
  });

  // 把快照服装逐套对到 wiki 行；返回 { levels: {key: 0..5}, outfits: {key: costume}, extra: [未收录的已拥有服装] }
  function matchSnapshot(snapshot) {
    const charName = new Map((snapshot?.characters ?? []).map(character => [character.UniqueCharId, character.name]));
    const rowsByRole = new Map();
    for (const item of items) { if (!rowsByRole.has(item.role)) rowsByRole.set(item.role, []); rowsByRole.get(item.role).push(item); }
    const levels = {}, outfits = {}, extra = [];
    for (const outfit of snapshot?.costumes ?? []) {
      const who = charName.get(outfit.UseUniqueCharId);
      const rows = rowsByRole.get(who) ?? [];
      const name = norm(outfit.name);
      const hit = rows.find(item => norm(item.skin) === name)
        ?? rows.find(item => { const skin = norm(item.skin); return skin.includes(name) || name.includes(skin); })
        ?? rows.find(item => { const skin = norm(item.skin); return name.length < skin.length ? subseq(name, skin) : subseq(skin, name); });
      if (!hit) { extra.push({ who: who ?? `#${outfit.UseUniqueCharId}`, name: outfit.name, level: outfit.Level }); continue; }
      const level = Math.max(0, Math.min(5, Number(outfit.Level) || 0));
      if (!(hit.key in levels) || level > levels[hit.key]) { levels[hit.key] = level; outfits[hit.key] = outfit; }
    }
    return { levels, outfits, extra };
  }

  // ---------- 练度进度（终端「服装」页 · 练度与减费 / 抽取规划，ui/view-outfits.js） ----------
  // 快照服装的潜能树（采集器 costumes[].nodes）：点了几个节点，潜能里的减费（CpntSpDecreaseNode）/ 减 CD（CpntCoolDownDecreaseNode）节点点没点。
  // 潜能树和服装 +N 无关（+0 也能点满）。这里只读「点没点」；减多少 SP / CD 以 wiki 的「潜」列为准（数据只从 wiki 来）。
  function potential(costume) {
    const nodes = Array.isArray(costume?.nodes) ? costume.nodes : [];
    if (!nodes.length) return null;
    const pick = type => {
      const list = nodes.filter(node => node?.type === type);
      return list.length ? { total: list.length, done: list.filter(node => node.unlocked).length } : null;
    };
    return { total: nodes.length, done: nodes.filter(node => node?.unlocked).length, sp: pick('CpntSpDecreaseNode'), cd: pick('CpntCoolDownDecreaseNode') };
  }

  // 一套服装现在练到哪：level = 快照 costumes[].Level（-1 = 未拥有），costume = 快照里这套服装（读潜能，可空）。
  // 保底线 min / 毕业线 goal 来自 wiki「投入建议」（见上面 items）；件数按「未拥有 = -1」算，没有的服装到 +N 要 N+1 件。
  // sp / cd = 现在这一档 wiki 的 SP / CD，潜能里的减费 / 减 CD 节点全点了，再减去 wiki「潜」列比 +5 少的部分。
  function progress(item, level, costume) {
    const my = Number.isInteger(level) && level >= 0 ? Math.min(5, level) : -1;
    const pot = my >= 0 ? potential(costume) : null;
    const potSp = item.sp.length > 6 ? Math.max(0, item.sp[5] - item.sp[6]) : 0;
    const potCd = item.cd.length > 6 ? Math.max(0, item.cd[5] - item.cd[6]) : 0;
    const full = part => !!part && part.done >= part.total;
    const spOff = full(pot?.sp) ? potSp : 0, cdOff = full(pot?.cd) ? potCd : 0;
    // none 未拥有 · owned 已拥有（wiki 没写等级）· low 没到保底 · min 到保底没毕业 · done 已毕业
    const state = my < 0 ? 'none' : !item.lined ? 'owned' : my >= item.goal ? 'done' : my >= item.min ? 'min' : 'low';
    return {
      level: my, min: item.min, goal: item.goal, state,
      needMin: Math.max(0, item.min - my), needGoal: Math.max(0, item.goal - my),
      nextCut: item.cuts.find(lv => lv > my) ?? null, nextCd: item.cdcuts.find(lv => lv > my) ?? null,
      sp: my < 0 ? null : item.sp[my] - spOff, cd: my < 0 ? null : item.cd[my] - cdOff,
      pot, potSp, potCd, spOff, cdOff,
      // 游戏潜能树里有减费 / 减 CD 节点还没点满
      potLeft: !!pot && ((!!pot.sp && !full(pot.sp)) || (!!pot.cd && !full(pot.cd))),
    };
  }

  // ---------- C 服装判定（装备分析主C适配 / 末日之书 4C 与 9 辅 / 配队按轴配装 / 欲望之塔辅助抗性共用） ----------
  // wiki 的「定位」（row[3]）是按角色整体标的：同一角色每套服装都一样（黛安娜三套都写「输出」、黎维塔三套都写「生命c」）。
  // 终端「服装预设」页（ui/view-outfits.js）可以逐套改，改过的记在 app-state 的 costumeC（wiki 服装 code → true / false），
  // 页面启动时 setCOverrides 写进来；没改过的照旧跟 wiki：输出 / 生命c 算 C，辅助不算。
  let cOverrides = {};
  const codeOf = row => `${row[15]}-${row[16]}`;
  const cDefault = row => row?.[3] === '输出' || row?.[3] === '生命c';
  const hasCOverride = (row, overrides = cOverrides) => !!row && typeof overrides?.[codeOf(row)] === 'boolean';
  function isC(row, overrides = cOverrides) {
    if (!row) return false;
    return hasCOverride(row, overrides) ? overrides[codeOf(row)] : cDefault(row);
  }
  // C 服装的种类：wiki 写「生命c」的仍是生命 c，其余（含 wiki 写「辅助」、被改成 C 的）按输出算
  const cKind = row => row?.[3] === '生命c' ? '生命c' : '输出';
  // 这套服装按什么定位用：输出 / 生命c / 辅助
  const cLabel = (row, overrides = cOverrides) => isC(row, overrides) ? cKind(row) : '辅助';
  // 按 wiki「定位简述」猜：true = 像 C（写了 c / 输出），false = 像辅助（辅 / 坦克 / 回血 / 奶 / 拐，自拐不算），null = 看不出或两样都写了
  function cHint(row) {
    const brief = String(row?.[12] ?? '');
    const c = /c|输出/i.test(brief), support = /辅|坦克|回血|奶|(?:^|[^自])拐/.test(brief);
    return c && !support ? true : support && !c ? false : null;
  }
  function setCOverrides(map) {
    cOverrides = {};
    for (const [code, value] of Object.entries(map ?? {})) if (typeof value === 'boolean') cOverrides[code] = value;
  }
  const getCOverrides = () => ({ ...cOverrides });

  const api = { matchSnapshot, items, potential, progress, isC, cKind, cLabel, cDefault, cHint, hasCOverride, setCOverrides, getCOverrides };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Outfit = api;
})(globalThis);
