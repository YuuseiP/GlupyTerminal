// 装备智能分析（v5）：把快照里的每一件装备判定为「锁给某角色 / 该洗 / 保留（为什么） / 强化到 +N 后分解」。
// 输入：账号快照（采集器 schema 3）、wiki 毕业面板 BD2Panels（tools/panel-crawl.mjs）、攻略装备偏好 BD2GearPrefs（tools/gear-prefs.mjs 从攻略库统计）、wiki 行 BD、本地锁定表、设置。
// 期望副词条以 wiki 毕业面板为准（配比 + 毕业 / 顶配面板里放的词条）；没有毕业面板的角色才退回攻略统计 / 定位默认。
// 规则出处（captures/guides/digest/H1-装备与养成.md、H3 §3.2）：
//   洗词条只洗传说装备与专武，顺序 毒蛇(饰品) > 手部 > 武器 > 防具；精炼 18 分及格（不作门槛）；
//   末日之书：所有角色（含未上场）都按装备评分计支援 bonus（每套支援服装计一次，评分 = 游戏战力里的装备分，见 doomPoint），末日穿戴独立于外面；
//   分解档位：缺金币 / 缺金币且缺天赋神药 / 米饭买满 三档；3、4 星角色 UR 专武留一件，5 星角色 UR 专武每种第二主词条留一件。
(function (root) {
  'use strict';
  const isNode = typeof module !== 'undefined' && module.exports;
  const Gear = root.BD2Gear ?? (isNode ? require('./bd2-gear.js') : null);
  const Budget = root.BD2Budget ?? (isNode ? require('./bd2-budget.js') : null);
  const Outfit = root.BD2Outfit ?? (isNode ? require('./bd2-outfit.js') : null);
  const Calc = root.BD2WikiCalc ?? (isNode ? require('./bd2-wikicalc.js') : null);
  const loadPanels = () => { if (root.BD2Panels) return root.BD2Panels; if (!isNode) return null; try { return require('./data/panels.js'); } catch { return null; } };

  const OPT = ['生命', '生命%', '攻击', '攻击%', '魔法力', '魔法力%', '物抗', '魔抗', '暴击率', '爆伤'];
  const SLOT = ['武器', '盔甲', '头盔', '饰品', '手部'];
  const QUALITY = ['普通', '高级', '顶级', '传说'];
  const GRADE = { 1: 'N', 2: 'R', 3: 'SR', 4: 'UR' };
  const WASH_ORDER = [3, 4, 0, 2, 1]; // 饰品(毒蛇) > 手部 > 武器 > 头盔 > 盔甲
  const optName = id => OPT[id - 1] ?? `#${id}`;
  const STARS = ['☆', '★', '★★', '★★★'];
  const tierName = item => item.PrivateUniqueCharId > 0
    ? `${GRADE[item.Grade] ?? '?'} 专武`
    : `${GRADE[item.Grade] ?? '?'}${item.Grade === 4 ? item.QualityType + 1 : ''} ${STARS[item.QualityType] ?? ''}${QUALITY[item.QualityType] ?? ''}`.trim();
  const isExclusive = item => item.PrivateUniqueCharId > 0;
  const subIds = item => (item.sub ?? []).map(option => option?.Id).filter(Boolean);
  const mainIds = item => (item.main ?? []).map(option => option?.Id).filter(Boolean);

  const DEFAULTS = {
    monsterCount: 15,        // 魔兽常规上场人数
    doomCount: 20,           // 末日之书上场人数（支援 bonus 另算全员）
    doomCarryCount: 4,       // 末日之书第三排 C 位人数（9 辅 7 连 4C），这几人按伤害精配
    doomCritBuff: 25,        // 末日估算伤害时假定的暴击率 buff（海伦娜 50% 在末日减半）
    doomSpare: 15,           // 末日之书垫位：没穿上的 SR 以上通用装备每部位最多留几件（按装备分取高的），新角色来了直接穿；只留不投入
    refineCap: 18,           // 一键精炼最多精到几分（用户定：18 = B/B/S）；毕业面板要求更低按面板，0 = 完全跟毕业面板
    goldLow: 50e6,           // 金币低于此值视为「缺金币」
    talentLow: 500e3,        // 天赋神药低于此值视为「缺天赋神药」
    riceFull: 20000,         // 米饭（免费 + 额外）高于此值视为「米饭买满」
    washBudgetShare: .6,     // 洗词条最多计划花掉现有精炼水晶的比例
    minSamples: 2,           // 攻略样本少于此数时退回角色 / 定位默认词条
  };

  // ---------- 角色画像：定位、伤害类型、星级、拥有的输出服装 ----------
  function profiles(snapshot, wikiRows, panels) {
    const panelByName = new Map((panels?.roles ?? []).map(role => [role.name, role]));
    const rows = wikiRows ?? root.BD ?? [];
    const wikiChars = new Set(rows.map(row => row[0]));
    let match = { outfits: {} };
    try { if (Outfit?.matchSnapshot) match = Outfit.matchSnapshot(snapshot); } catch { }
    const rowByKey = new Map(rows.map(row => [`${row[15]}-${row[16]}`, row]));
    const byUid = new Map();
    for (const character of snapshot.characters) {
      if (byUid.has(character.UniqueCharId)) continue;
      byUid.set(character.UniqueCharId, {
        uid: character.UniqueCharId, name: character.name, instance: character.instance, element: character.element,
        star5: wikiChars.has(character.name), outputs: [], roles: new Set(), dmg: null, bestLevel: -1,
      });
      const panel = panelByName.get(character.name);
      if (panel && Calc) { const p = byUid.get(character.UniqueCharId); p.panel = panel; p.panelWant = Calc.wantFromPanel(panel); }
    }
    for (const [key, outfit] of Object.entries(match.outfits ?? {})) {
      const row = rowByKey.get(key);
      const profile = byUid.get(outfit.UseUniqueCharId);
      if (!row || !profile) continue;
      // 逐套判定是不是 C 服装（「服装预设」页改过的以它为准，没改过跟 wiki 定位）；不是 C 的按辅助算
      const isC = Outfit?.isC ? Outfit.isC(row) : (row[3] === '输出' || row[3] === '生命c');
      const kind = isC ? (Outfit?.cKind ? Outfit.cKind(row) : row[3]) : '辅助';
      profile.roles.add(kind);
      if (!profile.dmg) profile.dmg = row[2];
      if (isC) {
        profile.outputs.push({ costume: outfit.name, level: outfit.Level, tier: row[5], boss: row[7], doom: row[8], kind });
        profile.bestLevel = Math.max(profile.bestLevel, outfit.Level);
      }
    }
    for (const profile of byUid.values()) {
      profile.role = profile.outputs.length ? (profile.roles.has('生命c') && !profile.roles.has('输出') ? 'hp' : 'output') : (profile.roles.has('辅助') ? 'support' : 'unknown');
      profile.roles = [...profile.roles];
    }
    return byUid;
  }

  // ---------- 期望副词条：攻略里这件装备 → 攻略里这个角色这个部位 → 按定位默认 ----------
  function roleDefault(profile, slot) {
    if (profile?.role === 'support' || profile?.role === 'unknown') return { ids: [2, 7, 8, 1], source: '定位默认（辅助：血量%/双抗）' };
    if (profile?.role === 'hp') return { ids: [2, 1, 10], source: '定位默认（生命c：血量）' };
    const magic = profile?.dmg === '魔';
    return { ids: magic ? [6, 10, 9, 5] : [4, 10, 9, 3], source: `定位默认（${magic ? '魔法' : '物理'}输出：百分比${magic ? '魔法力' : '攻击'} / 爆伤 / 暴击）` };
  }

  function topShare(counts, minTotal) {
    const entries = Object.entries(counts ?? {}).map(([id, n]) => [Number(id), n]).sort((a, b) => b[1] - a[1]);
    const total = entries.reduce((sum, [, n]) => sum + n, 0);
    if (total < minTotal) return null;
    const ids = [];
    let cum = 0;
    // 只认「至少 2 次」或「占比 ≥ 20%」的词条；样本少时凑不够 2 条就交给 wanted() 用定位默认补，避免把只出现一次的词条当成推荐
    for (const [id, n] of entries) {
      if (ids.length >= 2 && (cum / total >= .75 || ids.length >= 4)) break;
      if (n < 2 && n / total < .2) break;
      if (n / total < .08 && ids.length >= 2) break;
      ids.push(id);
      cum += n;
    }
    if (!ids.length) return null;
    return { ids, total, shares: entries.slice(0, 6).map(([id, n]) => ({ id, name: optName(id), share: n / total })) };
  }

  function wanted(item, profile, prefs, settings) {
    const physicalOnly = item.SlotType !== 3 && item.AttackType === 0;
    const magicOnly = item.SlotType !== 3 && item.AttackType === 1;
    const allowed = id => !(physicalOnly && (id === 5 || id === 6)) && !(magicOnly && (id === 3 || id === 4));
    const pw = profile?.panelWant;
    if (pw) {
      const slotPanel = profile.panel.grad?.slots?.[item.SlotType] ?? null;
      const common = {
        ref: 'grad', shares: null, samples: 0, authors: 0, weak: false, ratioText: pw.ratioText, tips: pw.tips,
        panelItem: slotPanel ? { name: slotPanel.name, type: slotPanel.type, subs: slotPanel.subs, main: slotPanel.main, main2: slotPanel.main2, main2Id: slotPanel.main2Id } : null,
        abcs: slotPanel?.abcs ?? '', refineTarget: slotPanel?.refine ?? null,
      };
      if (pw.any) return { ...common, any: true, ids: [], primary: [], goalSubs: [], names: [], source: `${profile.name} 不挑副词条：${pw.tips || "有啥带啥"}` };
      const ids = pw.ids.filter(allowed);
      const primary = pw.primary.filter(allowed);
      // goalSubs：洗出的目标多重集。毕业面板这一格写的 3 条（可重复，如 攻击% / 攻击% / 攻击%）优先；没有才退回配比词条
      const panelSubs = (slotPanel?.subs ?? []).filter(allowed);
      const goalSubs = panelSubs.length ? panelSubs : primary.length ? primary : ids;
      return { ...common, any: false, ids, primary, goalSubs, names: ids.map(optName), source: `${profile.name} 毕业配比：${pw.ratioText}` };
    }
    const byGear = prefs?.gear?.[item.Id];
    let pick = null;
    if (byGear && byGear.n >= settings.minSamples) {
      const top = topShare(byGear.sub, 6);
      if (top) pick = { ...top, source: `攻略面板同款 ${byGear.n} 件（${byGear.authors} 位作者）`, samples: byGear.n, authors: byGear.authors };
    }
    if (!pick && profile) {
      const bySlot = prefs?.chars?.[profile.uid]?.slots?.[item.SlotType];
      const top = bySlot && topShare(bySlot.sub, 9);
      if (top) pick = { ...top, source: `攻略里${profile.name}的${SLOT[item.SlotType]} ${Math.round(top.total / 3)} 件`, samples: Math.round(top.total / 3), authors: prefs.chars[profile.uid].authors };
    }
    if (pick) pick.ref = byGear && pick.source.startsWith('攻略面板') ? 'guide' : 'char';
    if (!pick) pick = { ...roleDefault(profile, item.SlotType), shares: null, samples: 0, authors: 0, ref: 'default' };
    pick.weak = pick.ref !== 'default' && pick.authors < 2;
    pick.ids = pick.ids.filter(allowed);
    if (pick.ids.length < 2) pick.ids = [...new Set([...pick.ids, ...roleDefault(profile, item.SlotType).ids.filter(allowed)])].slice(0, 3);
    pick.names = pick.ids.map(optName);
    pick.goalSubs = pick.ids;
    return pick;
  }

  // any = 毕业面板写「有啥带啥」的角色：任何副词条都算对，但不建议锁、也不建议洗
  // core = 落在毕业配比（primary）里的条数，完美适配只看 ids（毕业 / 顶配面板里出现过的词条都算）
  function fit(item, want) {
    const subs = subIds(item);
    if (want.any) return { good: subs.length, bad: 0, perfect: false, any: true, core: subs.length };
    const good = subs.filter(id => want.ids.includes(id)).length;
    const bad = subs.length - good + Math.max(0, 3 - subs.length);
    const core = want.primary ? subs.filter(id => want.primary.includes(id)).length : good;
    return { good, bad, perfect: subs.length === 3 && bad === 0, core };
  }

  // 末日之书装备评分 = 游戏战力里的装备分（2026-12-01 反编译 Assembly-CSharp 得出）：
  //   EquipmentGrowthTable(GrowthGroupId, 强化等级).GrowthPoint + 每个精炼位 EquipmentRankTable(RankGroupId, 第 i 位).GrowthPoint[档位 − 1]（档位 0 就停）。
  //   快照 economy.growth / economy.ranks 就是这两张表。支援 bonus（%）= Σ 每套支援服装 × 该角色战力 × 0.001 × 0.01，
  //   所以同一件装备穿在服装多的人身上按服装数倍计 → 其余角色按服装数排序、每部位按真实分从高到低发（排序不等式下最优）。
  //   例：UR 高级 +0 = 321，SR 顶级 +9 = 343、精炼 18 分 = 626，UR 高级 +9 精炼 18 分 = 805；强化和精炼占比很大，不能只看品阶。
  // 旧快照没有这两张表时退回代理排序：品阶 > 品质 > 专武 > 强化 > 精炼分
  const doomProxy = item => (item.Grade ?? 0) * 1000 + (item.QualityType ?? 0) * 200 + (isExclusive(item) ? 100 : 0) + (item.Level ?? 0) * 8 + (Gear?.refineScore?.(item.rank) ?? 0);
  function doomTable(snapshot) {
    const eco = snapshot?.economy;
    if (!eco?.growth?.length || !eco?.ranks?.length) return null;
    return { growth: new Map(eco.growth.map(g => [`${g.GroupId}:${g.Id}`, g.point])), ranks: new Map(eco.ranks.map(r => [`${r.GroupId}:${r.Id}`, r.points])) };
  }
  function doomPoint(item, table) {
    const base = table?.growth.get(`${item.GrowthGroupId}:${item.Level ?? 0}`);
    if (base == null) return null;
    let sum = base;
    for (let i = 0; i < (item.rank?.length ?? 0); i++) {
      const tier = item.rank[i];
      if (!(tier > 0)) break;
      const points = table.ranks.get(`${item.RankGroupId}:${i + 1}`)?.[tier - 1];
      if (points == null) return null;
      sum += points;
    }
    return sum;
  }
  // 一个快照只用一种口径：全部装备都查得到表才用真实分，否则全部退回代理分（两种分不能混排）
  function doomScorer(snapshot) {
    const table = doomTable(snapshot);
    if (table && (snapshot.gear ?? []).every(item => doomPoint(item, table) != null)) {
      const cache = new WeakMap();
      const score = item => {
        if (!item?.GrowthGroupId) return 0;
        if (!cache.has(item)) cache.set(item, doomPoint(item, table) ?? 0);
        return cache.get(item);
      };
      score.real = true;
      return score;
    }
    const score = item => doomProxy(item ?? {});
    score.real = false;
    return score;
  }

  // 「适配某角色」的综合分：词条对得越多、品阶越高越好；自己的专武最优先
  const fitScore = (item, f, uid) => (isExclusive(item) && item.PrivateUniqueCharId === uid ? 50 : 0) + f.good * 12 + (f.core ?? 0) * 2 + (item.Grade ?? 0) * 4 + (item.QualityType ?? 0) * 3 + (item.Level ?? 0) * .3;

  function resourceTier(snapshot, settings) {
    const b = snapshot.resources?.balances ?? {};
    const gold = b['金币'] ?? 0, talent = b['天赋药'] ?? 0, rice = (b['免费米饭'] ?? 0) + (b['额外米饭'] ?? 0);
    const lowGold = gold < settings.goldLow, lowTalent = talent < settings.talentLow;
    let tier, why;
    if (lowGold && lowTalent) { tier = 'poor'; why = '缺金币且缺天赋神药'; }
    else if (lowGold) { tier = 'gold'; why = '缺金币、不缺天赋神药'; }
    else if (rice >= settings.riceFull) { tier = 'rice'; why = '金币充足、米饭买满'; }
    else { tier = 'gold'; why = '默认按缺金币档（最省金币）'; }
    return { tier, why, gold, talent, rice };
  }

  // 分解前强化到的目标等级（〔634481〕〔631756〕分解档位）
  function dismantleLevel(item, tier) {
    const excl = isExclusive(item);
    const g = item.Grade;
    if (tier === 'rice') {
      if (excl) return g === 2 ? 6 : g === 3 ? 4 : 7;
      return g === 3 ? 8 : 7;
    }
    if (tier === 'poor') return excl ? (g === 4 ? 5 : 2) : 4;
    if (excl) return g === 4 ? 5 : 2;
    return g === 4 || g === 1 ? 5 : 0;
  }

  function crystalsOf(snapshot) {
    return (snapshot.resources?.stacks ?? []).filter(stack => stack.Type === 8 && stack.Id === 17).reduce((sum, stack) => sum + stack.Count, 0);
  }

  // ---------- 末日之书（〔609881〕）：得分 = 实际伤害 × (1 + 支援 bonus) ----------
  // 支援 bonus：所有角色（含未上场）都按装备评分计入 → 每人每部位都要穿一件，评分高优先；末日穿戴独立于外面，随便穿不影响外面。
  // 穿戴顺序：先满足上场 C 位（按伤害精配），再给服装多的角色，再给其余角色；缺口用锻造 SR 强化到 +9 垫上。
  // 伤害口径：boss 无抗性、不吃属性伤害（不算属伤克制）；按满暴击估算（末日辅助海伦娜给暴击，能力值强化减半），暴击溢出按游戏规则转爆伤。
  const TIER_W = t => ({ T0: 6, 'T0.5': 5, T1: 4, 'T1.5': 3, T2: 2, T3: 1 })[String(t ?? '').trim()] || 0;

  // 4 个 C：wiki 末日梯度最高的输出类 C 服装（与选轴页 doomPlan 同口径，生命 c 不进第三排），每名角色只取一套；settings.doomCarries 可指定角色
  function doomCarries(people, settings) {
    const scored = [...people.values()].map(profile => {
      const best = profile.outputs.filter(o => o.kind === '输出')
        .map(o => ({ o, w: TIER_W(o.doom) * 10 + TIER_W(o.tier) + o.level * .1 })).sort((a, b) => b.w - a.w)[0];
      return best ? { profile, costume: best.o.costume, level: best.o.level, doomTier: best.o.doom ?? '', w: best.w } : null;
    }).filter(Boolean).sort((a, b) => b.w - a.w || a.profile.name.localeCompare(b.profile.name, 'zh'));
    const pick = Array.isArray(settings.doomCarries) && settings.doomCarries.length ? settings.doomCarries.map(Number) : null;
    if (!pick) return scored.slice(0, settings.doomCarryCount);
    return pick.map(uid => scored.find(s => s.profile.uid === uid) ?? (people.has(uid) ? { profile: people.get(uid), costume: '', level: 0, doomTier: '', w: 0 } : null))
      .filter(Boolean).slice(0, settings.doomCarryCount);
  }

  function doomMember(snapshot, profile) {
    const character = snapshot.characters.find(c => c.instance === profile.instance);
    if (!character?.scenarios?.length || !Gear?.panel) return null;
    const scenario = character.scenarios.find(s => s.target === character.binding) ?? character.scenarios[0];
    return { character, scenario, role: profile.role === 'hp' ? 'hp' : profile.dmg === '魔' ? 'magic' : 'physical' };
  }

  // 期望伤害指数（攻击 / 魔法力 × 爆伤），只用于比较同一角色的不同配装
  function doomDamage(member, gear, settings, limits) {
    const stats = Gear.panel(member, gear, limits, { crit: settings.doomCritBuff }, true);
    return Gear.outputMetric(member, stats, { critMode: 'wiki', advantage: false, limits });
  }

  function doomLoadout(snapshot, people, settings) {
    const doomScore = doomScorer(snapshot);
    const limits = snapshot.limits ?? undefined;
    const usable = new Set(snapshot.characters.filter(c => c.Normal !== false && !c.IsSupporter && !c.Temporary).map(c => c.instance));
    const roster = new Map([...people].filter(([, p]) => usable.has(p.instance)));
    const taken = new Set();
    const bySlot = SLOT.map((_, slot) => snapshot.gear.filter(item => item.SlotType === slot));
    const free = (item, uid) => !taken.has(item.instance) && (!isExclusive(item) || item.PrivateUniqueCharId === uid);
    const wornOf = instance => { const g = Array(5).fill(null); for (const item of snapshot.gear) if (item.owner === instance && item.SlotType >= 0 && item.SlotType < 5) g[item.SlotType] = item; return g; };

    // ① 主 C：按伤害逐部位择优（3 轮坐标上升）；伤害一样时（如只加防御的盔甲）取装备评分高的，支援 bonus 也算主 C
    const carries = [];
    for (const c of doomCarries(roster, settings)) {
      const p = c.profile;
      const member = doomMember(snapshot, p);
      const gear = Array(5).fill(null);
      const value = g => member ? doomDamage(member, g, settings, limits) : 0;
      for (let pass = 0; pass < 3; pass++) {
        for (const slot of [3, 4, 0, 1, 2]) {
          let best = gear[slot], bestKey = value(gear) * (1 + doomScore(best ?? {}) * 1e-9) + (best ? 0 : -1);
          for (const item of bySlot[slot]) {
            if (item === gear[slot] || !free(item, p.uid)) continue;
            const trial = gear.slice(); trial[slot] = item;
            const key = value(trial) * (1 + doomScore(item) * 1e-9);
            if (key > bestKey) { best = item; bestKey = key; }
          }
          gear[slot] = best;
        }
      }
      for (const item of gear) if (item) taken.add(item.instance);
      const dmg = value(gear), wornDmg = value(wornOf(p.instance));
      carries.push({ uid: p.uid, name: p.name, instance: p.instance, costume: c.costume, level: c.level, doomTier: c.doomTier, role: member?.role ?? null,
        gear, dmg, wornDmg, gain: wornDmg > 0 ? dmg / wornDmg - 1 : null, exact: !!member });
    }

    // ② 其余角色：服装多的先挑（〔609881〕穿戴顺序），每部位先给本人最好的专武，再按装备评分发通用装备
    const costumeCount = new Map();
    for (const c of snapshot.costumes ?? []) costumeCount.set(c.UseUniqueCharId, (costumeCount.get(c.UseUniqueCharId) ?? 0) + 1);
    const carryUids = new Set(carries.map(c => c.uid));
    const rest = [...roster.values()].filter(p => !carryUids.has(p.uid))
      .sort((a, b) => (costumeCount.get(b.uid) ?? 0) - (costumeCount.get(a.uid) ?? 0) || Number(b.star5) - Number(a.star5) || a.name.localeCompare(b.name, 'zh'));
    const layout = new Map(rest.map(p => [p.uid, Array(5).fill(null)]));
    const perSlot = [];
    for (let slot = 0; slot < 5; slot++) {
      const pool = bySlot[slot].filter(item => !taken.has(item.instance)).sort((a, b) => doomScore(b) - doomScore(a));
      let exclusive = 0, generic = 0;
      for (const item of pool) {
        if (!isExclusive(item)) continue;
        const lay = layout.get(item.PrivateUniqueCharId);
        if (!lay || lay[slot]) continue;
        lay[slot] = item; taken.add(item.instance); exclusive++;
      }
      const generics = pool.filter(item => !isExclusive(item));
      let next = 0;
      for (const p of rest) {
        const lay = layout.get(p.uid);
        if (lay[slot]) continue;
        if (next >= generics.length) break;
        lay[slot] = generics[next++]; taken.add(lay[slot].instance); generic++;
      }
      // 通用装备还有剩、且评分比某人身上的专武高：换给他（专武本来只有本人能穿，换下来不占别人的份）
      const spare = generics.slice(next);
      const wearers = rest.filter(p => isExclusive(layout.get(p.uid)[slot] ?? {})).sort((a, b) => doomScore(layout.get(a.uid)[slot]) - doomScore(layout.get(b.uid)[slot]));
      for (const p of wearers) {
        const lay = layout.get(p.uid);
        if (!spare.length || doomScore(spare[0]) <= doomScore(lay[slot])) break;
        const top = spare.shift();
        taken.delete(lay[slot].instance); taken.add(top.instance);
        lay[slot] = top; exclusive--; generic++;
      }
      const worn = [...carries.map(c => c.gear[slot]), ...rest.map(p => layout.get(p.uid)[slot])];
      perSlot.push({
        slot: SLOT[slot], characters: roster.size, carry: carries.filter(c => c.gear[slot]).length, exclusive, generic,
        short: worn.filter(item => !item).length, lowGrade: worn.filter(item => item && item.Grade <= 2).length,
        pool: bySlot[slot].length, spare: bySlot[slot].filter(item => !taken.has(item.instance)).length,
      });
    }
    const members = [
      ...carries.map(c => ({ uid: c.uid, name: c.name, instance: c.instance, carry: true, costumes: costumeCount.get(c.uid) ?? 0, slots: c.gear })),
      ...rest.map(p => ({ uid: p.uid, name: p.name, instance: p.instance, carry: false, costumes: costumeCount.get(p.uid) ?? 0, slots: layout.get(p.uid) })),
    ];
    for (const m of members) { m.score = m.slots.reduce((sum, item) => sum + (item ? doomScore(item) : 0), 0); m.empty = m.slots.filter(item => !item).length; }
    const short = perSlot.reduce((sum, s) => sum + s.short, 0);
    const lowGrade = perSlot.reduce((sum, s) => sum + s.lowGrade, 0);
    // 装备部分的支援 bonus（%）：Σ 服装数 × 装备分 × 0.001 × 0.01（只在真实分下有意义；角色等级、技能、印记等其余战力项不在快照里）
    const support = doomScore.real ? members.reduce((sum, m) => sum + m.score * m.costumes, 0) * 1e-5 : null;
    return { carries, members, perSlot, short, lowGrade, craft: short, characters: roster.size, critBuff: settings.doomCritBuff, realScore: doomScore.real, support };
  }

  // 给 F10 助手的末日穿戴计划（captures/account/doom-plan.json）：每人 5 个部位的装备实例，null = 这一格没有装备可穿
  function doomPlanJson(doom) {
    return {
      version: 1, kind: 'doom', title: '末日之书',
      members: doom.members.map(m => ({ char: m.instance, name: m.name, carry: m.carry, slots: m.slots.map(item => item ? item.instance : null) })),
      summary: { characters: doom.characters, carries: doom.carries.map(c => c.name), short: doom.short, lowGrade: doom.lowGrade },
    };
  }

  // ---------- 主入口 ----------
  function analyze({ snapshot, prefs = root.BD2GearPrefs, panels = loadPanels(), wikiRows, locks = {}, settings: input = {} }) {
    const settings = { ...DEFAULTS, ...input };
    const people = profiles(snapshot, wikiRows, panels);
    const charByInstance = new Map(snapshot.characters.map(character => [character.instance, character]));
    const uidOfOwner = item => charByInstance.get(item.owner)?.UniqueCharId ?? null;
    const eco = Budget?.buildEconomy ? Budget.buildEconomy(snapshot) : null;
    const rows = new Map();
    const row = item => {
      if (!rows.has(item.instance)) rows.set(item.instance, { item, tier: tierName(item), slot: SLOT[item.SlotType], keep: [], verdict: null });
      return rows.get(item.instance);
    };
    const keep = (item, kind, text, uid) => { const r = row(item); if (!r.keep.some(k => k.kind === kind && k.uid === uid)) r.keep.push({ kind, text, uid }); };
    for (const item of snapshot.gear) row(item);

    // 1) 锁：游戏内锁 + 本地锁
    for (const item of snapshot.gear) {
      if (item.LockFlag) keep(item, 'gameLock', '游戏内已上锁');
      const lock = locks[item.instance];
      if (lock) keep(item, 'localLock', `本地锁给 ${lock.name}`, lock.uid);
      if (item.owner !== '0') {
        const owner = charByInstance.get(item.owner);
        keep(item, 'worn', `${owner?.name ?? '某角色'}正在穿`, owner?.UniqueCharId);
      }
    }

    // 2) 专武比对：每件专武 vs 毕业面板（没有才看攻略同款）
    const exclusives = [];
    for (const item of snapshot.gear.filter(isExclusive)) {
      const profile = people.get(item.PrivateUniqueCharId);
      const want = wanted(item, profile, prefs, settings);
      const f = fit(item, want);
      const byGear = prefs?.gear?.[item.Id];
      const main2 = item.main?.[1]?.Id;
      // 第二主词条：毕业面板里这件专武选的那条为准（只比 UR），没有才看攻略统计
      const gradMain2 = want.ref === 'grad' && !want.any && item.Grade === 4 && want.panelItem?.type === '专用' ? want.panelItem.main2Id : null;
      const main2Top = gradMain2 ? { ids: [gradMain2] } : want.any ? null : byGear ? topShare(byGear.main2, 2) : null;
      exclusives.push({
        item, uid: item.PrivateUniqueCharId, name: profile?.name ?? `#${item.PrivateUniqueCharId}`, star5: profile?.star5 ?? false,
        subs: subIds(item).map(optName), want, ...f,
        main2: main2 ? optName(main2) : null, main2Want: main2Top?.ids?.map(optName) ?? null,
        main2Ok: !main2Top || !main2 || main2Top.ids.includes(main2),
        empty: subIds(item).length === 0,
        status: f.any ? 'any' : f.perfect ? 'perfect' : 'mismatch', ref: want.ref, weak: want.weak,
      });
      row(item).fit = { uid: item.PrivateUniqueCharId, name: profile?.name, ...f, want };
    }

    // 3) 主 C：已拥有的输出服装，每人每部位找最适配的一件（服装练度高的先挑）
    const outputs = [...people.values()].filter(p => p.role === 'output' || p.role === 'hp').sort((a, b) => b.bestLevel - a.bestLevel || b.outputs.length - a.outputs.length);
    const taken = new Map(); // instance -> uid（主 C 精配）
    const carry = [];
    for (const profile of outputs) {
      const loadout = [];
      for (let slot = 0; slot < 5; slot++) {
        let best = null;
        for (const item of snapshot.gear) {
          if (item.SlotType !== slot || taken.has(item.instance)) continue;
          if (isExclusive(item) && item.PrivateUniqueCharId !== profile.uid) continue;
          const lock = locks[item.instance];
          if (lock && lock.uid !== profile.uid) continue;
          if (item.Grade < 3) continue;
          const want = wanted(item, profile, prefs, settings);
          const f = fit(item, want);
          const score = fitScore(item, f, profile.uid) + (lock ? 100 : 0) + (uidOfOwner(item) === profile.uid ? 2 : 0);
          if (!best || score > best.score) best = { item, want, f, score };
        }
        if (best) {
          taken.set(best.item.instance, profile.uid);
          keep(best.item, 'carry', `主C适配：${profile.name}（${best.f.good}/3 词条）`, profile.uid);
          const r = row(best.item);
          if (!r.fit || r.fit.uid !== profile.uid) r.fit = { uid: profile.uid, name: profile.name, ...best.f, want: best.want };
        }
        loadout.push(best ? { item: best.item, good: best.f.good, perfect: best.f.perfect, want: best.want } : null);
      }
      carry.push({ profile, loadout, perfect: loadout.filter(x => x?.perfect).length });
    }

    // 4) 魔兽常规 15 人：近期魔兽攻略高频角色，盔甲 / 头盔物抗、魔抗各备一套
    const monsterTop = Object.entries(prefs?.monster ?? {})
      .map(([uid, v]) => ({ uid: Number(uid), ...v }))
      .filter(v => people.has(v.uid))
      .sort((a, b) => b.articles - a.articles || b.lineups - a.lineups)
      .slice(0, settings.monsterCount);
    const resistUsed = new Set();
    const monster = monsterTop.map(entry => {
      const profile = people.get(entry.uid);
      const sets = {};
      for (const [kind, id] of [['物抗', 7], ['魔抗', 8]]) {
        sets[kind] = [1, 2].map(slot => {
          const candidates = snapshot.gear.filter(item => item.SlotType === slot && mainIds(item).includes(id) && !resistUsed.has(`${kind}:${item.instance}`)
            && (!isExclusive(item) || item.PrivateUniqueCharId === entry.uid) && (!locks[item.instance] || locks[item.instance].uid === entry.uid));
          candidates.sort((a, b) => fitScore(b, fit(b, wanted(b, profile, prefs, settings)), entry.uid) + (taken.get(b.instance) === entry.uid ? 20 : 0)
            - fitScore(a, fit(a, wanted(a, profile, prefs, settings)), entry.uid) - (taken.get(a.instance) === entry.uid ? 20 : 0));
          const pick = candidates.find(item => !taken.has(item.instance) || taken.get(item.instance) === entry.uid);
          if (pick) { resistUsed.add(`${kind}:${pick.instance}`); keep(pick, 'monster', `魔兽${kind}套：${profile.name}`, entry.uid); }
          return pick ?? null;
        });
      }
      return { ...entry, name: profile.name, sets };
    });

    // 5) 末日之书：主 C 按伤害配装，其余全员按装备评分穿满（支援 bonus），算出还要造几件；末日穿戴独立于外面
    const doom = doomLoadout(snapshot, people, settings);
    for (const m of doom.members) for (const item of m.slots) if (item) keep(item, 'doom', m.carry ? `末日主C：${m.name}` : '末日之书支援穿戴', m.uid);
    // 5b) 末日垫位：每部位没穿上的 SR 以上通用装备按装备分留前 doomSpare 件（N / R 不留，攻略建议缺口锻造 SR 垫）；一键升级里只留不投入
    const doomWorn = new Set(doom.members.flatMap(m => m.slots.filter(Boolean).map(item => item.instance)));
    const doomScore = doomScorer(snapshot);
    doom.perSlot.forEach((s, slot) => {
      const spare = snapshot.gear.filter(item => item.SlotType === slot && !isExclusive(item) && (item.Grade ?? 0) >= 3 && !doomWorn.has(item.instance))
        .sort((a, b) => doomScore(b) - doomScore(a)).slice(0, Math.max(0, settings.doomSpare | 0));
      spare.forEach((item, i) => keep(item, 'doomSpare', `末日垫位：${SLOT[slot]}第 ${i + 1} 件（新角色来了直接穿）`));
      s.reserve = spare.length;
    });
    doom.reserve = doom.perSlot.reduce((sum, s) => sum + s.reserve, 0);

    // 6) 专武保留数量：3、4 星角色留一件；5 星角色每种第二主词条留一件（其余若未被别的理由保留 → 可分解）
    const exGroups = new Map();
    for (const item of snapshot.gear.filter(isExclusive)) {
      const profile = people.get(item.PrivateUniqueCharId);
      const key = `${item.PrivateUniqueCharId}|${item.SlotType}|${profile?.star5 && item.Grade === 4 ? item.main?.[1]?.Id ?? '' : ''}`;
      if (!exGroups.has(key)) exGroups.set(key, []);
      exGroups.get(key).push(item);
    }
    for (const group of exGroups.values()) {
      // 末日分只当同词条时的次序（代理分 / 100 在同组里只差零点几，不盖过词条）
      group.sort((a, b) => fitScore(b, row(b).fit ?? { good: 0 }, b.PrivateUniqueCharId) + doomProxy(b) / 100 - fitScore(a, row(a).fit ?? { good: 0 }, a.PrivateUniqueCharId) - doomProxy(a) / 100);
      keep(group[0], 'exclusiveKeep', '专武保留一件');
    }

    // 7) 洗词条：保留下来的传说装备 / 专武里词条不全对的，按水晶性价比排序
    const crystals = crystalsOf(snapshot);
    const washList = [];
    for (const r of rows.values()) {
      const { item } = r;
      if (!r.keep.some(k => ['carry', 'monster', 'localLock', 'worn'].includes(k.kind))) continue;
      if (!(item.QualityType === 3 || isExclusive(item))) continue;
      if (item.Grade < 3) continue;
      const target = r.fit ?? (() => {
        const uid = r.keep.find(k => k.uid)?.uid;
        const profile = people.get(uid);
        const want = wanted(item, profile, prefs, settings);
        return { uid, name: profile?.name, ...fit(item, want), want };
      })();
      if (!target || target.perfect || target.bad === 0 || !target.want.ids.length) continue; // ids 为空 = 这件装备的词条池里没有该角色要的词条，洗不出来
      if (locks[item.instance]) continue; // 已锁定 = 用户认可，不再洗
      const subs = subIds(item);
      const keepIds = subs.filter(id => target.want.ids.includes(id)).slice(0, 2);
      const missing = 3 - keepIds.length;
      const needIds = [];
      // 要洗出的：目标多重集（毕业面板 3 条，可重复）减去保留的那几条，不够时循环补
      const goal = target.want.goalSubs?.length ? target.want.goalSubs : target.want.ids;
      const rest = [...goal];
      for (const id of keepIds) { const k = rest.indexOf(id); if (k >= 0) rest.splice(k, 1); }
      for (let i = 0; i < missing; i++) needIds.push(rest.length ? rest.shift() : goal[i % goal.length]);
      let expected = null;
      try { expected = eco?.hasEconomy ? Budget.expectedRerollCrystals(eco, item, needIds, keepIds.length) : null; } catch { expected = null; }
      if (!Number.isFinite(expected)) expected = missing >= 2 ? 300 : 1600;
      const core = r.keep.some(k => k.kind === 'carry');
      const value = (core ? 3 : 1) * (keepIds.length === 0 ? 1.2 : 1) * (6 - WASH_ORDER.indexOf(item.SlotType)) * missing;
      washList.push({
        item, row: r, target, keepIds, needIds, missing, expected, core,
        plan: keepIds.length >= 2 ? '锁2洗1' : keepIds.length === 1 ? '锁1洗2' : '0锁重洗',
        value, ratio: value / expected,
      });
    }
    washList.sort((a, b) => b.ratio - a.ratio);
    let spend = 0;
    const budget = crystals * settings.washBudgetShare;
    for (const wash of washList) {
      wash.go = spend + wash.expected <= budget;
      if (wash.go) spend += wash.expected;
      wash.gold = Math.round(wash.expected / 60) * 120000;
    }

    // 8) 完美适配 → 建议锁给角色
    const lockSuggest = [];
    for (const r of rows.values()) {
      if (!r.fit?.perfect || locks[r.item.instance]) continue;
      if (r.item.Grade < 3 || (!isExclusive(r.item) && r.item.QualityType < 2)) continue;
      lockSuggest.push({ item: r.item, uid: r.fit.uid, name: r.fit.name, want: r.fit.want });
    }
    const REF = { grad: 0, guide: 1, char: 2, default: 3 };
    lockSuggest.sort((a, b) => REF[a.want.ref] - REF[b.want.ref] || b.item.Grade - a.item.Grade || a.name.localeCompare(b.name, 'zh'));

    // 9) 分解：没有任何保留理由的装备 → 按资源档位给出「强化到 +N 再分解」
    const tier = resourceTier(snapshot, settings);
    const dismantle = [];
    for (const r of rows.values()) {
      if (r.keep.length) { r.verdict = 'keep'; continue; }
      const level = dismantleLevel(r.item, tier.tier);
      r.verdict = 'dismantle';
      r.dismantleTo = level;
      dismantle.push({ item: r.item, row: r, level, action: r.item.Level >= level ? '直接分解' : `强化到 +${level} 再分解` });
    }
    for (const wash of washList) if (wash.go) wash.row.verdict = 'wash';
    for (const s of lockSuggest) row(s.item).verdict = row(s.item).verdict === 'dismantle' ? 'lock' : (row(s.item).verdict === 'wash' ? 'wash' : 'lock');

    return {
      settings, people: [...people.values()], rows: [...rows.values()],
      exclusives: exclusives.sort((a, b) => (a.status !== 'mismatch') - (b.status !== 'mismatch') || REF[a.ref] - REF[b.ref] || a.good - b.good),
      carry, monster, doom, wash: washList, washBudget: { crystals, budget, spend }, lockSuggest, dismantle, tier,
      counts: {
        gear: snapshot.gear.length,
        mismatch: exclusives.filter(e => e.status === 'mismatch' && e.ref !== 'default').length,
        mismatchGrad: exclusives.filter(e => e.status === 'mismatch' && e.ref === 'grad').length,
        anyExclusive: exclusives.filter(e => e.status === 'any').length,
        mismatchDefault: exclusives.filter(e => e.status === 'mismatch' && e.ref === 'default').length,
        perfectExclusive: exclusives.filter(e => e.status === 'perfect').length,
        lockSuggest: lockSuggest.length,
        wash: washList.filter(w => w.go).length,
        washAll: washList.length,
        dismantle: dismantle.length,
        locked: Object.keys(locks).length,
      },
    };
  }

  const api = { analyze, profiles, wanted, fit, loadPanels, doomProxy, doomTable, doomPoint, doomScorer, doomLoadout, doomPlanJson,resourceTier, dismantleLevel, optName, tierName, SLOT, OPT, DEFAULTS };
  if (isNode) module.exports = api;
  else root.BD2GearAI = api;
})(globalThis);
