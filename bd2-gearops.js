// 一键升级 / 精炼 / 分解：把装备智能分析（bd2-gearai.js analyze()）的结论变成 F10 助手照着执行的计划（captures/account/gear-ops.json）。
// 有用 = rows[].keep 有任何保留理由（主C适配、魔兽双抗、末日支援、专武留一件、游戏锁 / 本地锁 / 穿戴中）：
//   强化到满级（装备表 MaxLevel，一般 +9），再精炼到目标分：优先毕业面板 wanted().refineTarget，没有就 B/B/S 18 分；
//   都按设置「精炼目标上限」refineCap 封顶（默认 18，用户定的），面板要 19 / 20 也只精到 18。
//   例外「保留不投入」（hold）：普通 / 高级品质、非专武、保留理由只有末日之书支援穿戴或魔兽抗性套的，只进保护名单，不强化不精炼。
//   依据攻略《装备指南 进阶篇》：普通和高级「属性差，强化消耗还多」，普通 / 高级 UR 等末日之书用不上后再分；它们只是占位，锻造出顶级就会被换掉。
//   末日垫位（analyze 的 doomSpare：末日里没穿上、留给以后新角色的）不分品质，理由只有垫位的也是「保留不投入」。
// 没用 = analysis.dismantle：先强化到分解档位 dismantleTo（dismantleLevel() 按资源档位给），再分解。游戏锁、本地锁、穿戴中的绝不分解。
// 消耗按快照 economy（growth / grades / ranks）用 bd2-budget.js 的期望算法估算；F10 助手按顺序发请求，资源不够就停。
(function (root) {
  'use strict';
  const isNode = typeof module !== 'undefined' && module.exports;
  const AI = root.BD2GearAI ?? (isNode ? require('./bd2-gearai.js') : null);
  const Budget = root.BD2Budget ?? (isNode ? require('./bd2-budget.js') : null);

  const DEFAULT_REFINE = 18; // B/B/S
  // 保留理由的先后：资源不够时先做排在前面的（主 C › 你自己认定的 › 魔兽 › 专武 › 末日支援）
  const PRIORITY = { carry: 0, gameLock: 1, localLock: 1, worn: 1, monster: 2, exclusiveKeep: 3, doom: 4, doomSpare: 5 };
  const KEEP_LABEL = { carry: '主C适配', gameLock: '游戏锁', localLock: '本地锁', worn: '穿戴中', monster: '魔兽双抗', exclusiveKeep: '专武留一件', doom: '末日支援', doomSpare: '末日垫位' };
  // 指向具体角色的保留理由：精炼目标看这个角色的毕业面板
  const PANEL_KINDS = new Set(['carry', 'monster', 'localLock', 'worn']);
  // 绝不分解：游戏锁、本地锁、穿戴中
  const NEVER = new Set(['gameLock', 'localLock', 'worn']);
  const ORDER = ['4:0', '8:10', '8:17', '8:16'];
  // 缺这两样，F10 助手整段停下；缺别的专用材料（魔兽材料、变异灵狐珠等）只跳过那一件
  // 专用材料（不是金币 / 精炼粉末）库存不够这一件用的：活动不复刻就拿不到了（用户 2026-12-03 定的），
  //   这件归「材料绝版、停着」（parked）：仍在保护名单里，但不进强化 / 精炼清单、不计入资源消耗、不再提示缺口
  const STOPPERS = new Set(['4:0', '8:10']);
  const keyOrder = key => { const i = ORDER.indexOf(key); return i < 0 ? 99 : i; };
  const prio = kind => PRIORITY[kind] ?? 5;
  // 保留不投入：QualityType 0 普通 / 1 高级；末日主C（text 以「末日主C」开头）不算占位
  //   末日垫位（doomSpare，没穿上、留给以后新角色的）不分品质：理由只有垫位的一律不投入
  const HOLD_QUALITY_MAX = 1;
  const placeholderKeep = k => k.kind === 'monster' || k.kind === 'doomSpare' || (k.kind === 'doom' && !/^末日主C/.test(k.text ?? ''));
  const holdOnly = r => !(r.item.PrivateUniqueCharId > 0) && r.keep.length > 0 && r.keep.every(placeholderKeep)
    && ((r.item.QualityType ?? 0) <= HOLD_QUALITY_MAX || r.keep.every(k => k.kind === 'doomSpare'));

  function addCost(map, costs, mult = 1) {
    for (const c of costs ?? []) {
      if (!c || !(c.Count > 0) || !(mult > 0)) continue;
      const key = c.key ?? `${c.Type}:${c.Id}`;
      const prev = map.get(key);
      if (prev) prev.Count += c.Count * mult;
      else map.set(key, { key, Type: c.Type, Id: c.Id, name: c.name || `道具 ${key}`, Count: c.Count * mult });
    }
  }
  const costList = map => [...map.values()].sort((a, b) => keyOrder(a.key) - keyOrder(b.key) || b.Count - a.Count);

  // 满级：装备表 MaxLevel（快照 catalog 只带了可锻造的 UR 传说），否则取成长表里这一组的最高等级
  function maxLevelOf(item, ctx) {
    const tpl = ctx.catalog.get(item.Id);
    if (Number.isFinite(tpl?.MaxLevel) && tpl.MaxLevel > 0) return tpl.MaxLevel;
    const group = ctx.eco.growthByGroup?.get(item.GrowthGroupId);
    if (group?.size) return Math.max(...group.keys());
    return 9;
  }

  function context(snapshot) {
    const eco = Budget.buildEconomy(snapshot);
    const catalog = new Map((snapshot.catalog ?? []).map(t => [t.Id, t]));
    const memo = new Map();
    // 同一成长组同一段等级的期望只算一次（upgradeBudget 每次都抽 400 次样）
    const upgrade = (item, from, to) => {
      const key = `${item.GrowthGroupId}|${from}|${to}`;
      if (!memo.has(key)) {
        const b = Budget.upgradeBudget(eco, { GrowthGroupId: item.GrowthGroupId }, from, to);
        memo.set(key, b.needed ? { clicks: b.expectedClicks, costs: [...b.expectedCosts.values()] } : { clicks: 0, costs: [] });
      }
      return memo.get(key);
    };
    const refine = (item, from, to) => {
      const key = `r${item.Grade}|${item.RankGroupId}|${from >= to ? 'done' : to}`;
      if (!memo.has(key)) {
        const b = Budget.refineBudget(eco, { Grade: item.Grade, RankGroupId: item.RankGroupId }, from, to);
        memo.set(key, { needed: b.needed, prob: b.prob, clicks: b.expectedClicks, costs: [...(b.expectedCosts?.values() ?? [])] });
      }
      return memo.get(key);
    };
    // 分解返还：成长表里这一级的 dismantle（采集器给的就是该等级分解所得）
    const returns = (item, level) => ctx.eco.growthByGroup?.get(item.GrowthGroupId)?.get(level)?.dismantle ?? [];
    const ctx = { eco, catalog, upgrade, refine, returns };
    return ctx;
  }

  // 精炼目标：指向角色的保留理由 → 这个角色这个部位的毕业面板精炼档（ABS 19 / BBS 18）；否则 B/B/S 18。
  // 再按设置 refineCap（默认 18，用户 2026-12-01 定的）封顶：面板要 19 / 20 也只精到 18。
  // 精炼每点一次三个位全部重随，游戏在「≥ 目标分」那一下停，所以结果常常高过目标（目标 19 停在 21、22 都正常）
  function refineGoal(r, people, settings) {
    const goal = panelGoal(r, people, settings);
    const cap = Number(settings?.refineCap ?? AI?.DEFAULTS?.refineCap ?? DEFAULT_REFINE);
    if (cap > 0 && goal.score > cap) return { ...goal, panel: goal.score, score: cap, from: 'cap' };
    return goal;
  }

  function panelGoal(r, people, settings) {
    const char = r.keep.filter(k => PANEL_KINDS.has(k.kind) && k.uid).sort((a, b) => prio(a.kind) - prio(b.kind))[0];
    let want = null, who = null;
    if (r.fit?.want && (!char || r.fit.uid === char.uid)) { want = r.fit.want; who = r.fit.name ?? null; }
    else if (char && people.get(char.uid)) {
      const profile = people.get(char.uid);
      try { want = AI.wanted(r.item, profile, null, settings); } catch { want = null; }
      who = profile.name;
    }
    const target = Number(want?.refineTarget);
    if (Number.isFinite(target) && target > 0) return { score: target, from: 'grad', who };
    return { score: DEFAULT_REFINE, from: 'default', who: null };
  }

  function plan(analysis, snapshot, opts = {}) {
    const locks = opts.locks ?? {};
    const ctx = context(snapshot);
    const people = new Map((analysis.people ?? []).map(p => [p.uid, p]));
    const settings = analysis.settings ?? AI?.DEFAULTS ?? {};
    const score = item => Budget.refineScoreOf(item.rank);
    const useful = [], done = [], skipped = [], hold = [], parked = [];
    const stock = key => { const [t, i] = key.split(':').map(Number); return ctx.eco.getStock(t, i); };
    const protect = new Set();

    for (const r of analysis.rows) {
      if (!r.keep.length) continue;
      const item = r.item;
      protect.add(item.instance);
      const reasons = r.keep.slice().sort((a, b) => prio(a.kind) - prio(b.kind));
      if (holdOnly(r)) {
        hold.push({ item, row: r, reasons, why: reasons.map(k => k.text || KEEP_LABEL[k.kind] || k.kind), level: item.Level ?? 0, score: score(item) });
        continue;
      }
      const maxLevel = maxLevelOf(item, ctx);
      const upgradeTo = Math.max(item.Level ?? 0, maxLevel);
      const goal = refineGoal(r, people, settings);
      const now = score(item);
      const up = ctx.upgrade(item, item.Level ?? 0, upgradeTo);
      // 怪物猎人装备的精炼档是固定的；概率表里到不了目标分的也不精炼
      let refineTo = 0, rf = null, refineNote = '';
      if (item.IsMonsterHunt) refineNote = '怪物猎人装备，精炼档固定';
      else if (now < goal.score) {
        rf = ctx.refine(item, upgradeTo > (item.Level ?? 0) ? 0 : now, goal.score);
        if (rf.needed && rf.prob > 0) refineTo = goal.score;
        else { refineNote = `精炼表里到不了 ${goal.score} 分`; rf = null; }
      }
      const costs = new Map();
      addCost(costs, up.costs);
      if (rf) addCost(costs, rf.costs);
      const entry = {
        item, row: r, reasons, priority: prio(reasons[0].kind), why: reasons.map(k => k.text || KEEP_LABEL[k.kind] || k.kind),
        level: item.Level ?? 0, maxLevel, upgradeTo, score: now, refineTo, goal, refineNote,
        upgradeClicks: up.clicks, refineClicks: rf ? rf.clicks : 0, costs: costList(costs),
      };
      if (upgradeTo > entry.level || refineTo > 0) {
        const gone = entry.costs.filter(c => !STOPPERS.has(c.key) && c.Count > stock(c.key));
        if (gone.length) { entry.gone = gone.map(c => c.name); parked.push(entry); }
        else useful.push(entry);
      } else done.push(entry);
      if (refineNote && now < goal.score && !item.IsMonsterHunt) skipped.push(entry);
    }
    useful.sort((a, b) => a.priority - b.priority || (b.item.Grade ?? 0) - (a.item.Grade ?? 0) || (b.item.QualityType ?? 0) - (a.item.QualityType ?? 0)
      || (a.item.SlotType ?? 0) - (b.item.SlotType ?? 0) || String(a.item.instance).localeCompare(String(b.item.instance)));

    const dismantle = [], refused = [];
    for (const d of analysis.dismantle ?? []) {
      const item = d.item;
      const why = [];
      if (protect.has(item.instance) || d.row?.keep?.length) why.push('有保留理由');
      if (item.LockFlag) why.push('游戏锁');
      if (locks[item.instance]) why.push('本地锁');
      if (item.owner && item.owner !== '0') why.push('穿戴中');
      if (why.length) { refused.push({ item, why }); continue; }
      const maxLevel = maxLevelOf(item, ctx);
      const to = Math.max(0, Math.min(d.level ?? 0, maxLevel));
      const from = item.Level ?? 0;
      const up = ctx.upgrade(item, from, Math.max(from, to));
      dismantle.push({ item, level: from, to, maxLevel, melt: to > from, upgradeClicks: up.clicks, costs: costList(addTo(new Map(), up.costs)), returns: costList(addTo(new Map(), ctx.returns(item, Math.max(from, to)))) });
    }
    dismantle.sort((a, b) => (a.item.Grade ?? 0) - (b.item.Grade ?? 0) || (a.item.QualityType ?? 0) - (b.item.QualityType ?? 0) || (a.item.SlotType ?? 0) - (b.item.SlotType ?? 0) || String(a.item.instance).localeCompare(String(b.item.instance)));

    // 合计 + 按 F10 的执行顺序（有用的逐件强化→精炼，然后分解）按期望扣库存：
    // 专用材料单件就不够的已归 parked；几件合起来才不够的，这里跳过后面那件、接着做别的；缺金币或精炼粉末，助手就整段停下（stopAt / meltStop）
    const sum = { upgrade: new Map(), refine: new Map(), melt: new Map(), returns: new Map() };
    for (const u of useful) {
      addCost(sum.upgrade, ctx.upgrade(u.item, u.level, u.upgradeTo).costs);
      if (u.refineTo) addCost(sum.refine, ctx.refine(u.item, u.upgradeTo > u.level ? 0 : u.score, u.refineTo).costs);
    }
    for (const d of dismantle) { addCost(sum.melt, d.costs); addCost(sum.returns, d.returns); }
    const left = new Map();
    const remain = key => left.has(key) ? left.get(key) : stock(key);
    let stopAt = -1, meltStop = -1;
    const spend = (entry, i, phase) => {
      if (phase === 'melt' ? meltStop >= 0 : stopAt >= 0) { entry.fits = false; entry.lack = []; return; }
      const lack = entry.costs.filter(c => c.Count > remain(c.key));
      entry.lack = lack.map(c => c.name);
      entry.fits = !lack.length;
      if (entry.fits) { for (const c of entry.costs) left.set(c.key, remain(c.key) - c.Count); return; }
      if (lack.some(c => STOPPERS.has(c.key))) { if (phase === 'melt') meltStop = i; else stopAt = i; }
    };
    useful.forEach((u, i) => spend(u, i, 'useful'));
    dismantle.forEach((d, i) => spend(d, i, 'melt'));
    const keys = new Set([...sum.upgrade.keys(), ...sum.refine.keys(), ...sum.melt.keys(), ...sum.returns.keys()]);
    const resources = [...keys].map(key => {
      const pick = m => m.get(key)?.Count ?? 0;
      const any = sum.upgrade.get(key) ?? sum.refine.get(key) ?? sum.melt.get(key) ?? sum.returns.get(key);
      const need = pick(sum.upgrade) + pick(sum.refine) + pick(sum.melt);
      return { key, name: any.name, upgrade: pick(sum.upgrade), refine: pick(sum.refine), melt: pick(sum.melt), need, stock: stock(key), returns: pick(sum.returns), short: Math.max(0, need - stock(key)) };
    }).sort((a, b) => keyOrder(a.key) - keyOrder(b.key) || b.need - a.need);

    return {
      useful, done, skipped, hold, parked, dismantle, refused, protect: [...protect], resources,
      tier: analysis.tier ? { tier: analysis.tier.tier, why: analysis.tier.why } : null,
      stopAt, meltStop,
      counts: {
        keep: protect.size, useful: useful.length, done: done.length, hold: hold.length, parked: parked.length,
        upgrade: useful.filter(u => u.upgradeTo > u.level).length, refine: useful.filter(u => u.refineTo > 0).length,
        dismantle: dismantle.length, melt: dismantle.filter(d => d.melt).length, refused: refused.length,
      },
      hasEconomy: ctx.eco.hasEconomy,
    };
  }
  function addTo(map, costs) { addCost(map, costs); return map; }

  const whyText = u => u.why.slice(0, 3).join('；');
  // 给 F10 助手的计划：只放执行需要的字段；protect = 全部有用装备（助手分解前再核对一遍）
  function toJson(p) {
    const label = item => `${AI.tierName(item)} · ${AI.SLOT[item.SlotType] ?? '?'}`;
    return {
      version: 1, kind: 'gear-ops', title: '一键升级 / 精炼 / 分解',
      tier: p.tier,
      useful: p.useful.map(u => ({
        inst: u.item.instance, name: u.item.name, label: label(u.item), why: whyText(u), priority: u.priority,
        level: u.level, upgradeTo: u.upgradeTo, score: u.score, refineTo: u.refineTo, refineFrom: u.refineTo ? u.goal.from : null,
        refineClicks: u.refineTo && Number.isFinite(u.refineClicks) ? Math.round(u.refineClicks) : 0,
      })),
      dismantle: p.dismantle.map(d => ({ inst: d.item.instance, name: d.item.name, label: label(d.item), level: d.level, to: d.to })),
      // 保留不投入：F10 不强化不精炼，也不分解（都在 protect 里）；列出来只为对账
      hold: (p.hold ?? []).map(h => ({ inst: h.item.instance, name: h.item.name, label: label(h.item), why: whyText(h) })),
      protect: p.protect,
      summary: {
        keep: p.counts.keep, useful: p.counts.useful, hold: p.counts.hold ?? 0, upgrade: p.counts.upgrade, refine: p.counts.refine,
        dismantle: p.counts.dismantle, melt: p.counts.melt, stopAt: p.stopAt,
        resources: p.resources.map(r => ({ name: r.name, need: Math.round(r.need), stock: r.stock, returns: Math.round(r.returns) })),
      },
    };
  }

  // 体检 / 写计划前的自查：有用的不进分解；游戏锁、本地锁、穿戴中的不进分解；等级目标在 0..MaxLevel
  function check(json, snapshot, locks = {}) {
    const problems = [];
    const ctx = context(snapshot);
    const gear = new Map(snapshot.gear.map(g => [g.instance, g]));
    const protect = new Set(json.protect ?? []);
    const usefulSet = new Set((json.useful ?? []).map(u => u.inst));
    const dismantleSet = new Set();
    for (const h of json.hold ?? []) {
      if (!protect.has(h.inst)) problems.push(`保留不投入的「${h.name}」#${h.inst} 不在保护名单里`);
      if (usefulSet.has(h.inst)) problems.push(`保留不投入的「${h.name}」#${h.inst} 又在强化 / 精炼清单里`);
    }
    const inRange = (v, max) => Number.isInteger(v) && v >= 0 && v <= max;
    for (const u of json.useful ?? []) {
      const item = gear.get(u.inst);
      if (!protect.has(u.inst)) problems.push(`有用的「${u.name}」#${u.inst} 不在保护名单里`);
      if (!item) { problems.push(`有用的「${u.name}」#${u.inst} 不在快照里`); continue; }
      const max = maxLevelOf(item, ctx);
      if (!inRange(u.upgradeTo, max)) problems.push(`「${u.name}」强化目标 +${u.upgradeTo} 不在 0～${max}`);
      if (u.upgradeTo < (item.Level ?? 0)) problems.push(`「${u.name}」强化目标 +${u.upgradeTo} 低于现在的 +${item.Level}`);
      if (u.refineTo && !(u.refineTo >= 6 && u.refineTo <= 24)) problems.push(`「${u.name}」精炼目标 ${u.refineTo} 分不在 6～24`);
    }
    for (const d of json.dismantle ?? []) {
      if (dismantleSet.has(d.inst)) problems.push(`「${d.name}」#${d.inst} 在分解清单里重复`);
      dismantleSet.add(d.inst);
      if (protect.has(d.inst) || usefulSet.has(d.inst)) problems.push(`有用的「${d.name}」#${d.inst} 被标成分解`);
      const item = gear.get(d.inst);
      if (!item) { problems.push(`分解的「${d.name}」#${d.inst} 不在快照里`); continue; }
      if (item.LockFlag) problems.push(`游戏锁的「${d.name}」#${d.inst} 在分解清单里`);
      if (locks[d.inst]) problems.push(`本地锁的「${d.name}」#${d.inst} 在分解清单里`);
      if (item.owner && item.owner !== '0') problems.push(`穿戴中的「${d.name}」#${d.inst} 在分解清单里`);
      const max = maxLevelOf(item, ctx);
      if (!inRange(d.to, max)) problems.push(`「${d.name}」分解档位 +${d.to} 不在 0～${max}`);
    }
    return problems;
  }

  const api = { plan, toJson, check, maxLevelOf: (item, snapshot) => maxLevelOf(item, context(snapshot)), DEFAULT_REFINE, PRIORITY, KEEP_LABEL, NEVER, HOLD_QUALITY_MAX, placeholderKeep };
  if (isNode) module.exports = api;
  else root.BD2GearOps = api;
})(globalThis);
