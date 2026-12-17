// 按攻略轴组队、配装，生成给 F10 助手的配装计划（captures/account/gear-plan.json）。
// 2026-12-02 从旧版配队页 legacy/bd2-gear-page.js 搬出（旧页已删除）：fillGuideTeam / applyGuideAxis / applyPvpAxes / calculate / buildGamePlan / buildGuidePlan / buildPvpPlan。
// 只搬了「配队」页「按此轴配装」「PVP 按这两套配装」用到的链路，口径与旧版一致；手动配队、资源预算、服装练度等旧页面功能已随旧页删除。
// 浏览器里是 globalThis.BD2Team；node 里 require 返回同一个对象（tools/selftest.mjs 用它检查计划）。
(function (root) {
  'use strict';
  const req = name => (typeof module !== 'undefined' && module.exports ? require(name) : null);
  const G = root.BD2Gear ?? req('./bd2-gear.js');
  const Guide = root.BD2Guide ?? req('./bd2-guide.js');
  const outfitLib = () => root.BD2Outfit ?? req('./bd2-outfit.js');

  const TIER_VALUE = { T0: 6, 'T0.5': 5.5, T1: 5, 'T1.5': 4.5, T2: 4, 'T2.5': 3.5, T3: 3 };
  const LAYOUTS = { '1x5': { teams: 1, slots: 5 }, '1x7': { teams: 1, slots: 7 }, '2x5': { teams: 2, slots: 5 }, '3x5': { teams: 3, slots: 5 } };
  const SETTINGS = { keepWorn: false, defense: 'physical', defenseTarget: 90, critMode: 'guaranteed', subTarget: 2, refineTarget: 18, advantage: false, buffs: { crit: 0, critDamage: 0, attack: 0 } };
  const KNOWN_LOW_STAR_SUPPORTS = new Set(['阿里内斯', '莎美', '厄尔比斯', '卢克雷齐亚']);

  // ---------- 账号上下文 ----------
  function prepare(snapshot, bdRows) {
    const wikiRows = new Map();
    for (const row of bdRows ?? []) {
      if (!wikiRows.has(row[0])) wikiRows.set(row[0], []);
      wikiRows.get(row[0]).push(row);
    }
    const characters = new Map(snapshot.characters.filter(c => c.Normal && !c.IsSupporter && c.scenarios?.length).map(c => [c.instance, c]));
    const charByName = new Map([...characters.values()].map(c => [c.name, c]));
    const costumesByChar = new Map();
    for (const outfit of snapshot.costumes ?? []) {
      if (!costumesByChar.has(outfit.UseUniqueCharId)) costumesByChar.set(outfit.UseUniqueCharId, []);
      costumesByChar.get(outfit.UseUniqueCharId).push(outfit);
    }
    let outfitMap = null;
    return {
      snapshot, wikiRows, characters, charByName, costumesByChar,
      outfitsByCode() {
        if (!outfitMap) { try { outfitMap = outfitLib()?.matchSnapshot(snapshot).outfits ?? {}; } catch { outfitMap = {}; } }
        return outfitMap;
      },
    };
  }
  const ownedOutfits = (ctx, character) => ctx.costumesByChar.get(character.UniqueCharId) ?? [];
  function wikiFor(ctx, character, outfit) {
    const rows = ctx.wikiRows.get(character.name) ?? [];
    return rows.find(row => row[4] === outfit?.name) ?? rows.find(row => outfit?.name && (row[4].includes(outfit.name) || outfit.name.includes(row[4])));
  }
  function tierOf(row, mode) {
    if (!row) return null;
    const value = row[Number(mode)];
    return value && value !== '-' ? value : row[5] || null;
  }
  function bestOutfit(ctx, character, mode = '5') {
    let best = null;
    for (const outfit of ownedOutfits(ctx, character)) {
      const row = wikiFor(ctx, character, outfit);
      const tier = tierOf(row, mode);
      const value = (TIER_VALUE[tier] ?? (row ? 2 : 0)) + outfit.Level * .25;
      if (!best || value > best.value) best = { outfit, row, tier, value };
    }
    return best;
  }
  // 单套 wiki 服装是否辅助定位（排除「自拐」，识别黎维塔 / 黛安娜 / 奥尔施塔因等辅助皮）
  // 「服装预设」页逐套改过的以它为准（bd2-outfit.js isC）；没改过的照旧按 wiki 定位 + 定位简述判断
  function isSupportRow(row) {
    if (!row) return false;
    const lib = outfitLib();
    if (lib?.hasCOverride?.(row)) return !lib.isC(row);
    if (row[3] === '辅助') return true;
    const desc = String(row[12] || '');
    if (!desc) return false;
    return /(?:^|[^自])(?:辅助|盾辅|坦克|回血|奶|(?:物理|魔法|攻击|增伤|暴击)拐)/.test(desc) && !/主c|副c|爆发c/.test(desc);
  }
  function defaultRole(ctx, character, usedSkinNames = []) {
    if (KNOWN_LOW_STAR_SUPPORTS.has(character.name)) return 'support';
    const rows = ctx.wikiRows.get(character.name) ?? [];
    if (rows.length) {
      // 指定了本轴实际用的服装时，优先按这几套判定定位（如拉德尔只用霍尔蒙克斯、鲁只用小红帽）
      if (usedSkinNames?.length) {
        const matched = rows.filter(r => usedSkinNames.some(s => s && (r[4] === s || r[4].includes(s) || s.includes(r[4]))));
        if (matched.length && matched.every(isSupportRow)) return matched.some(r => /盾辅/.test(r[12] || '')) && character.name === '黛安娜' ? 'shield' : 'support';
      }
      if (rows.every(isSupportRow)) return 'support';
      if (rows.filter(r => /固伤/.test(r[12] || '')).length >= 2) return rows[0]?.[2] === '魔' ? 'fixedMagic' : 'fixed';
      const kind = rows[0]?.[3];
      // wiki 写「辅助」的角色走到这里，说明「服装预设」页把它的某套改成了 C：按伤害类型配
      if (kind === '辅助' && !rows.some(r => outfitLib()?.hasCOverride?.(r))) return 'support';
      if (kind === '生命c') return 'hp';
      if (rows[0]?.[2] === '魔') return 'magic';
      if (rows[0]?.[2] === '物') return 'physical';
    }
    return character.stats.CST_MAGICDAMAGE > character.stats.CST_PHYSICALDAMAGE ? 'magic' : 'physical';
  }
  const priorityOf = role => !['support', 'shield'].includes(role) ? 3 : role === 'shield' ? 2 : 1;
  function newMember(ctx, character, mode, usedSkinNames = []) {
    const best = bestOutfit(ctx, character, mode);
    const current = ownedOutfits(ctx, character).find(outfit => outfit.instance === String(character.UseCostume));
    const role = defaultRole(ctx, character, usedSkinNames);
    return {
      instance: character.instance, role, binding: -1, skillOutfit: (current ?? best?.outfit)?.Id, priority: priorityOf(role),
      physDefense: null, magicDefense: null, minHp: 0, goal: 0, fitPower: 0, fitCdmg: 0, refC: 0, preferHp: false, preferSub: 0, guideNote: '',
    };
  }

  // ---------- 按攻略填队 ----------
  function emptyTeam() { return { mode: '7', defense: 'physical', defenseTarget: 90, skipGear: false, naked: false, members: Array(7).fill(null) }; }
  function fillTeam(ctx, src, rules, modeCode, slots, missing, skip = false) {
    const team = { ...emptyTeam(), mode: modeCode, defense: rules.defaultDefenseType, defenseTarget: rules.defaultDefenseTarget, skipGear: skip };
    if (!src) return team;
    src.members.slice(0, slots).forEach((m, si) => {
      const ch = ctx.charByName.get(m.name);
      if (!ch) { missing.push(m.name); return; }
      const usedSkins = (m.skins || []).map(s => s.name).filter(Boolean);
      const member = newMember(ctx, ch, modeCode, usedSkins);
      const owned = ownedOutfits(ctx, ch);
      // 优先用攻略排轴里指定的技能服装
      if (m.skins?.length) {
        const hit = owned.find(o => m.skins.some(s => s.name && (o.name === s.name || o.name.includes(s.name))));
        if (hit) member.skillOutfit = hit.Id;
      }
      // 1. 全局规则（血量偏好 / 全员抗性）
      if (rules.globalRule.preferHp) member.preferHp = true;
      if (rules.globalRule.physDefense != null && rules.globalRule.magicDefense != null) {
        member.physDefense = rules.globalRule.physDefense;
        member.magicDefense = rules.globalRule.magicDefense;
      }
      // 2. 辅助默认规则（如「辅助全员 90 防御」「其余辅助堆血量」）
      if (member.role === 'support' && rules.supportRule) {
        if (rules.supportRule.preferHp) member.preferHp = true;
        if (rules.supportRule.physDefense != null) member.physDefense = rules.supportRule.physDefense;
        if (rules.supportRule.magicDefense != null) member.magicDefense = rules.supportRule.magicDefense;
      }
      // 3. 单人覆盖（最高优先级）
      const ovr = rules.memberOverrides?.[m.name];
      if (ovr) {
        if (ovr.role) member.role = ovr.role;
        if (ovr.physDefense != null || ovr.magicDefense != null) {
          member.physDefense = ovr.physDefense ?? (rules.globalRule.physDefense ?? 0);
          member.magicDefense = ovr.magicDefense ?? (rules.globalRule.magicDefense ?? 0);
        }
        for (const key of ['minHp', 'goal', 'fitPower', 'fitCdmg', 'refC', 'preferSub']) if (ovr[key] > 0) member[key] = ovr[key];
        if (ovr.preferHp) member.preferHp = true;
        if (ovr.bindingHints?.length) {
          const bid = Guide.resolveBindingId(ovr.bindingHints, ch, owned);
          if (bid !== -1) member.binding = bid;
        }
        if (ovr.reasons?.length) member.guideNote = ovr.reasons.join(' · ');
      }
      // 主 C 配装优先，核心护盾其次，常规辅助垫后
      member.priority = priorityOf(member.role);
      team.members[si] = member;
    });
    return team;
  }
  const axisOf = (guide, index) => guide?.axes?.find(a => a.index === index) ?? guide?.axes?.[index];
  const roundsOf = team => ({ members: team.members.map(m => ({ cid: m.cid, name: m.name, skins: (m.skins || []).map(s => ({ code: s.code, name: s.name })) })), rounds: team.rounds || [], ...(team.union ? { union: team.union } : {}) });

  // 普通轴：会战 7 人 / 1 队 5 人 / 2 队 10 人 / 3 队 15 人
  function fromAxis(ctx, guide, axisIndex, extra = {}) {
    const axis = axisOf(guide, axisIndex);
    if (!axis?.battle?.teams?.length) throw new Error('这条轴没有排轴数据');
    const teams = axis.battle.teams, rules = axis.rules;
    const maxLen = teams.reduce((m, t) => Math.max(m, t.members.length), 0);
    const layout = teams.length === 1 && maxLen > 5 ? '1x7' : teams.length >= 3 ? '3x5' : teams.length === 2 ? '2x5' : '1x5';
    const { teams: count, slots } = LAYOUTS[layout];
    const modeCode = /pvp|竞技场/i.test(`${guide.title} ${axis.section} ${axis.title}`) ? '9' : '7'; // 9 = PVP，7 = BOSS
    const missing = [];
    const filled = Array.from({ length: count }, (_, ti) => fillTeam(ctx, teams[ti], rules, modeCode, slots, missing, rules.skipTeams.includes(ti)));
    const summary = [];
    if (rules.globalRule.reasons.length) summary.push(rules.globalRule.reasons.join('、'));
    if (rules.skipTeams.length) summary.push(`第${rules.skipTeams.map(i => i + 1).join('、')}队不穿装`);
    if (missing.length) summary.push(`⚠ 账号缺少：${missing.join('、')}`);
    return {
      layout, teams: filled, settings: { ...SETTINGS, advantage: Boolean(rules.advantage) },
      meta: {
        guideId: guide.id, guideTitle: guide.title, url: guide.url, axisIndex: axis.index, axisTitle: axis.title, teamCode: axis.teamCode || '',
        summary: summary.join(' · '), hints: extra.hints || [], axisStatus: extra.status || '',
        guideTeams: teams.map(roundsOf),
      },
    };
  }
  // PVP：进攻、防守各一套 → 第 1 队进攻、第 2 队防守，两队各自独立配装（游戏保存阵形时各拍一份装备快照，可以穿同一批装备）
  // picks = { attack: { index, flip }, defense: { index, flip } }；flip = 攻略图左边是前排，摆阵时左右翻转
  function fromPvp(ctx, guide, picks) {
    const sides = [['attack', '进攻'], ['defense', '防守']].map(([side, label]) => {
      const pick = picks?.[side];
      const axis = pick && axisOf(guide, pick.index);
      if (!axis?.battle?.teams?.length) throw new Error(`没有选${label}阵容`);
      return { side, label, axis, flip: Boolean(pick.flip) };
    });
    const missing = [];
    const teams = sides.map(({ axis }) => fillTeam(ctx, axis.battle.teams[0], axis.rules, '9', 5, missing));
    const nameOf = axis => (axis.battle.title && (axis.title.length > 30 || !/进攻|防守/.test(axis.title)) ? axis.battle.title : axis.title);
    const reasons = sides.flatMap(({ label, axis }) => axis.rules.globalRule.reasons.length ? [`${label}：${axis.rules.globalRule.reasons.join('、')}`] : []);
    if (missing.length) reasons.push(`⚠ 账号缺少：${[...new Set(missing)].join('、')}`);
    return {
      layout: '2x5', teams, settings: { ...SETTINGS },
      meta: {
        guideId: guide.id, guideTitle: guide.title, url: guide.url, axisIndex: sides[0].axis.index,
        axisTitle: sides.map(x => `${x.label}「${nameOf(x.axis)}」`).join(' + '), teamCode: '', summary: reasons.join(' · '),
        pvp: sides.map(({ side, label, axis, flip }) => ({ side, label, axisIndex: axis.index, title: nameOf(axis), flip, ...roundsOf(axis.battle.teams[0]) })),
      },
    };
  }

  // ---------- 配装（bd2-gear.js 的 G.plan） ----------
  function buildMember(ctx, member, team, teamIndex) {
    const character = ctx.characters.get(member.instance);
    const scenario = character.scenarios.find(entry => entry.target === (member.binding === -1 ? character.binding : member.binding)) ?? character.scenarios[0];
    return {
      ...member, character, scenario, autoBinding: member.binding === -1,
      defenseType: team.defense, defense: team.defenseTarget, physDefense: member.physDefense, magicDefense: member.magicDefense,
      minHp: Number(member.minHp) || 0, goal: Number(member.goal) || 0, fitPower: Number(member.fitPower) || 0, fitCdmg: Number(member.fitCdmg) || 0,
      refC: Number(member.refC) || 0, preferHp: Boolean(member.preferHp), preferSub: Number(member.preferSub) || 0,
      skipGear: Boolean(team.skipGear && team.naked), filler: Boolean(team.skipGear && !team.naked), team: teamIndex,
    };
  }
  function compute(ctx, setup) {
    const { slots } = LAYOUTS[setup.layout];
    const members = [];
    setup.teams.forEach((team, ti) => team.members.slice(0, slots).forEach(m => { if (m && ctx.characters.has(m.instance)) members.push(buildMember(ctx, m, team, ti)); }));
    if (!members.length) return [];
    // PVP 两队各自独立配装（可以穿同一批装备）
    return setup.meta.pvp
      ? [...new Set(members.map(m => m.team))].flatMap(ti => G.plan(ctx.snapshot, members.filter(m => m.team === ti), setup.settings))
      : G.plan(ctx.snapshot, members, setup.settings);
  }

  // ---------- 给 F10 助手的计划 ----------
  // teams：每队每人 5 个部位应穿的装备实例（null = 不动）；tasks：需要强化 / 精炼 / 洗练的装备与停手条件
  function gamePlan(ctx, setup, results) {
    const { teams: count, slots: slotCount } = LAYOUTS[setup.layout];
    const pvpMeta = setup.meta.pvp;
    const teams = Array.from({ length: count }, (_, i) => ({ label: pvpMeta?.[i] ? `${pvpMeta[i].label}队` : `队伍 ${i + 1}`, members: [] }));
    const tasks = [], holds = [];
    for (const result of results) {
      const member = result.member;
      if (member.skipGear || !teams[member.team]) continue;
      const slots = Array(5).fill(null);
      const entry = { char: member.character.instance, name: member.character.name, slots, warn: [] };
      for (const row of result.recommendations) {
        if (row.slot < 0 || row.slot > 4) continue;
        if (row.upgradeBase && row.type !== 'craft') slots[row.slot] = row.upgradeBase.instance;
        else holds.push({ group: pvpMeta ? member.team : 0, entry, slot: row.slot, owned: row.owned, craft: row.type === 'craft', name: row.item?.name });
        if (row.type !== 'invest' || !row.upgradeBase) continue;
        const targetSubs = (row.item.sub ?? []).filter(Boolean).map(option => option.Id);
        // 现有副词条里已命中目标的位置就是该锁的条（与 washPlan 的可互换口径一致）
        const pool = [...targetSubs];
        const lockSlots = (row.upgradeBase.sub ?? []).map((option, index) => option && pool.includes(option.Id) ? (pool.splice(pool.indexOf(option.Id), 1), index) : -1)
          .filter(index => index >= 0).slice(0, Math.min(2, row.lockInfo?.locks ?? 0));
        tasks.push({
          equip: row.upgradeBase.instance, name: row.item.name, who: member.character.name, char: member.character.instance, slot: row.slot,
          level: row.steps.upgrade || 0, refine: row.steps.refine ? G.refineScore(row.steps.refine) ?? 0 : 0,
          targetSubs: row.steps.sub.some(change => change.type === 'wash' || change.type === 'open') ? targetSubs : [],
          targetNames: targetSubs.map(id => G.options[id - 1] ?? String(id)), lockSlots, lockLabel: row.lockInfo?.label ?? '',
        });
      }
      teams[member.team].members.push(entry);
    }
    // 建议「制作」或没有可用装备的部位：先钉住当前穿的那件（同一组里没人用时）；否则留空并写明原因，F10 会提示
    const usedBy = new Map();
    const usedOf = group => usedBy.get(group) ?? usedBy.set(group, new Set()).get(group);
    teams.forEach((team, ti) => { for (const m of team.members) for (const inst of m.slots) if (inst) usedOf(pvpMeta ? ti : 0).add(inst); });
    for (const hold of holds) {
      const used = usedOf(hold.group);
      const why = hold.craft ? `计划建议制作「${hold.name ?? '新装备'}」` : '没有可用装备';
      const own = hold.owned?.instance;
      const slot = G.slots[hold.slot] ?? '其他';
      if (own && !used.has(own)) {
        hold.entry.slots[hold.slot] = own;
        used.add(own);
        hold.entry.warn.push(`${slot}：${why}，做好前先穿现有的「${hold.owned.name}」`);
      } else hold.entry.warn.push(`${slot}：${why}，${own ? `现有的「${hold.owned.name}」已分给同队别人，` : ''}这一格会空着`);
    }
    // 完整阵容（含垫队）供游戏内「按计划上阵」，按队伍顺序与栏位顺序
    const lineups = setup.teams.slice(0, count).map((team, i) => ({
      team: i + 1,
      chars: team.members.slice(0, slotCount).map(m => m && ctx.characters.get(m.instance)).filter(Boolean).map(c => ({ char: c.instance, name: c.name })),
    }));
    teams.forEach((team, i) => { team.team = i + 1; });
    return {
      version: 2, snapshot: ctx.snapshot.capturedAt ?? null, optionNames: G.options, lineups, teams: teams.filter(t => t.members.length), tasks,
      guide: pvpMeta ? null : guidePlan(ctx, setup.meta), pvp: pvpPlan(ctx, setup.meta),
    };
  }
  // 先按 GameKee 服装名在该角色已拥有服装里找，再按 wiki 代码、序号；角色只有一套服装时直接用它
  function matchOutfit(ctx, ch, m, code) {
    const owned = ch ? ownedOutfits(ctx, ch) : [];
    const skinName = m?.skins?.find(s => s.code === code)?.name;
    let outfit = skinName ? owned.find(o => o.name === skinName) ?? owned.find(o => o.name.includes(skinName) || skinName.includes(o.name)) : null;
    const byCode = ctx.outfitsByCode();
    if (!outfit && byCode[code]?.UseUniqueCharId === ch?.UniqueCharId) outfit = byCode[code];
    // 攻略不带服装名（v3 攻略、wiki 表没收录的角色、wiki 还没录入的新服装）：按序号对（快照服装 Id = 角色号 × 100 + 序号），与 bd2-axis.js adopt 一致：
    //   - 已经对上别的 wiki 代码的服装不再认一次；
    //   - 快照序号和 GameKee 序号不是全部一致（马莫尼勒「奇迹海洋」快照 3、wiki 2，不避开的话 698749-3「奇迹圣诞」会错认成它）：
    //     这名角色已对上的服装里有不一致的就不按序号认，改用排除法（攻略只剩这一套没认出来、我也只剩一套没对上）
    const idx = Number(String(code ?? '').split('-')[1]);
    if (!outfit && !skinName && idx > 0 && !byCode[code]) {
      const codeOf = new Map(Object.entries(byCode).map(([c, o]) => [o.instance, c]));
      const free = owned.filter(o => !codeOf.has(o.instance));
      const idxOk = owned.every(o => { const c = codeOf.get(o.instance); return !c || Number(c.split('-')[1]) === Number(o.Id) % 100; });
      const left = new Set([code, ...(m?.skins ?? []).filter(s => s.code && !s.name && !byCode[s.code]).map(s => s.code)]).size;
      outfit = (idxOk ? free.find(o => Number(o.Id) % 100 === idx) : null) ?? (left === 1 && free.length === 1 ? free[0] : null);
    }
    if (!outfit && owned.length === 1) outfit = owned[0];
    return outfit && ch && outfit.UseUniqueCharId === ch.UniqueCharId ? outfit : null;
  }
  // 攻略逐回合：每人目标站位、技能服装（costume = 服装实例，"0" = 普攻）、破限、行动顺序
  function guidePlan(ctx, meta) {
    const title = `${meta.guideTitle || ''} · ${meta.axisTitle || ''}`;
    const guideTeams = meta.guideTeams;
    if (!guideTeams?.some(t => t.rounds?.length)) return { title, missing: '这条轴没有逐回合数据（攻略作者没给排轴图）' };
    const teams = guideTeams.map((t, ti) => {
      const byCid = new Map(t.members.map(m => [String(m.cid), m]));
      const rounds = (t.rounds || []).map(round => round.map(a => {
        if (a.pet) return { char: '', name: a.name || '召唤物', costume: '0', costumeName: '召唤物', burst: 0, order: a.order ?? -1, pos: a.pos, act: 'pet', note: '', pet: true };
        const m = byCid.get(String(a.cid));
        const ch = m && ctx.charByName.get(m.name);
        let costume = '0', costumeName = a.act === 'repel' ? '击退' : a.act === 'dead' ? '阵亡' : '普攻', note = '';
        if (a.act === 'skill') {
          const outfit = matchOutfit(ctx, ch, m, a.code);
          if (outfit) { costume = String(outfit.instance); costumeName = outfit.name; }
          else { costumeName = '缺服装'; note = `未拥有 ${a.code}`; }
        }
        return { char: ch ? ch.instance : '', name: m?.name || `#${a.cid}`, costume, costumeName, burst: a.burst || 0, order: a.order, pos: a.pos, act: a.act, note };
      }));
      // 选轴页给的逐回合 SP / CD 提示（hints[队][回合]），助手在第 r 回合预告第 r + 1 回合
      // lancelot[r]：公会战第 r 回合兰斯洛特要用的技能（攻略「兰斯洛特行动」，skill '' = 没写），idle = 攻略写了「待命」，
      // level 是攻略写的等级（新版排轴没有，为 0）。攻略整队都没写兰斯洛特时不带这一项。
      const lancelot = rounds.map((_, r) => ({ skill: t.union?.[r]?.skill || '', level: t.union?.[r]?.level || 0, idle: Boolean(t.union?.[r]?.idle) }));
      return { team: ti + 1, rounds, hints: meta.hints?.[ti] ?? [], ...(lancelot.some(x => x.skill || x.idle) ? { lancelot } : {}) };
    }).filter(t => t.rounds.length);
    // lancelot: 1 = 计划按支持兰斯洛特行动的版本生成（助手据此区分「旧计划没这项数据」和「攻略本身没写」）
    return { title, teams, lancelot: 1 };
  }
  // PVP 摆阵：每边每人目标格子（GameKee 3×4 下标，已按翻转换成「最右列前排」）、出手顺序、技能服装顺序
  function pvpPlan(ctx, meta) {
    if (!meta.pvp) return null;
    return {
      sides: meta.pvp.map((p, ti) => {
        const first = p.rounds[0] ?? [];
        const chars = p.members.map(m => {
          const ch = ctx.charByName.get(m.name);
          const acts = p.rounds.map(r => r.find(a => a.cid === m.cid)).filter(Boolean);
          const at = first.find(a => a.cid === m.cid) ?? acts[0];
          let pos = Number.isInteger(at?.pos) ? at.pos : -1;
          if (pos >= 0 && p.flip) pos = Math.floor(pos / 4) * 4 + (3 - pos % 4);
          const seq = [], notes = [];
          for (const a of acts) {
            if (a.act !== 'skill' || seq.length >= 10) continue;
            const outfit = matchOutfit(ctx, ch, m, a.code);
            if (outfit) seq.push({ costume: String(outfit.instance), name: outfit.name, burst: a.burst || 0 });
            else notes.push(`缺服装「${m.skins?.find(x => x.code === a.code)?.name ?? a.code}」`);
          }
          const fallback = seq[0] ? null : matchOutfit(ctx, ch, m, m.skins?.[0]?.code);
          const main = seq[0] ?? (fallback ? { costume: String(fallback.instance), name: fallback.name } : null);
          return {
            char: ch ? ch.instance : '', name: m.name, pos, order: Number.isInteger(at?.order) ? at.order : 99, costume: main ? main.costume : '', costumeName: main ? main.name : '',
            seq, note: [!ch ? '账号没有这个角色' : '', ...new Set(notes)].filter(Boolean).join('；'),
          };
        }).sort((a, b) => a.order - b.order);
        return { side: p.side, label: p.label, team: ti + 1, title: p.title, flip: p.flip, chars };
      }),
    };
  }

  // ---------- 一步到位 ----------
  // build(ctx, guide, { axis, hints, status }) 或 build(ctx, guide, { pvp: { attack, defense } })
  // 返回 { plan, summary, setup, results }；plan 直接 POST /api/gear-plan
  function build(ctx, guide, opts) {
    const setup = opts.pvp ? fromPvp(ctx, guide, opts.pvp) : fromAxis(ctx, guide, opts.axis, opts);
    const results = compute(ctx, setup);
    const plan = gamePlan(ctx, setup, results);
    const people = results.length, skipped = results.filter(r => r.member.skipGear).length;
    return { plan, setup, results, summary: setup.meta.summary, people: people - skipped };
  }
  // 计划自查：部位对不上、专武给错人、同一组里一件给了两个人、站位越界、服装不属于本人（selftest 与同步前都用）
  function check(plan, snapshot) {
    const P = [];
    const gear = new Map(snapshot.gear.map(g => [g.instance, g]));
    const chars = new Map(snapshot.characters.map(c => [c.instance, c]));
    const costumes = new Map(snapshot.costumes.map(c => [String(c.instance), c]));
    const wearing = new Set(snapshot.gear.filter(g => g.owner !== '0').map(g => `${g.owner}:${g.SlotType}`));
    const pvp = Boolean(plan.pvp), used = new Map();
    plan.teams.forEach((t, ti) => t.members.forEach(m => {
      const ch = chars.get(m.char);
      if (!ch) return P.push(`${m.name} 不在账号`);
      m.slots.forEach((inst, slot) => {
        if (!inst) { if (!(m.warn ?? []).length && !wearing.has(`${m.char}:${slot}`)) P.push(`${m.name} 部位 ${slot} 空着且没写原因`); return; }
        const g = gear.get(inst);
        if (!g) return P.push(`${m.name} 的装备 ${inst} 不存在`);
        if (g.SlotType !== slot) P.push(`${m.name} 部位 ${slot} 放了 ${g.name}`);
        if (g.PrivateUniqueCharId > 0 && g.PrivateUniqueCharId !== ch.UniqueCharId) P.push(`${m.name} 穿了别人的专武`);
        const key = `${pvp ? ti : 0}:${inst}`;
        if (used.has(key)) P.push(`${g.name} 同时给了 ${used.get(key)} 和 ${m.name}`);
        used.set(key, m.name);
      });
    }));
    for (const s of plan.pvp?.sides ?? []) {
      const pos = s.chars.filter(c => c.pos >= 0).map(c => c.pos);
      if (new Set(pos).size !== pos.length || pos.some(p => p > 11)) P.push(`PVP ${s.label} 站位重复或越界`);
      for (const c of s.chars) for (const q of c.seq) if (!costumes.has(q.costume)) P.push(`PVP 服装 ${q.costume} 不存在`);
    }
    for (const t of plan.guide?.teams ?? []) for (const [ri, round] of (t.rounds ?? []).entries()) {
      // 召唤物也占出手顺序：助手按 order 把它插进出手列表，缺顺序 / 两人同一个顺序都会排错
      const orders = round.filter(a => Number.isInteger(a.order) && a.order >= 0).map(a => a.order);
      if (new Set(orders).size !== orders.length) P.push(`第 ${t.team} 队第 ${ri + 1} 回合出手顺序重复`);
      for (const a of round.filter(x => x.pet)) {
        if (!Number.isInteger(a.order) || a.order < 0) P.push(`召唤物「${a.name || '召唤物'}」第 ${t.team} 队第 ${ri + 1} 回合没有出手顺序`);
        if (!Number.isInteger(a.pos)) P.push(`召唤物「${a.name || '召唤物'}」第 ${t.team} 队第 ${ri + 1} 回合没有站位`);
      }
    }
    for (const t of plan.guide?.teams ?? []) for (const round of t.rounds ?? []) for (const a of round) {
      if (a.pet) continue;
      if (!Number.isInteger(a.pos)) P.push(`${a.name} 出手没有站位`);
      else if (a.costume !== '0' && costumes.get(a.costume)?.UseUniqueCharId !== chars.get(a.char)?.UniqueCharId) P.push(`${a.name} 换上了不属于他的服装`);
    }
    return [...new Set(P)];
  }

  const api = { LAYOUTS, SETTINGS, prepare, fromAxis, fromPvp, compute, gamePlan, build, check, defaultRole, bestOutfit };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Team = api;
})(globalThis);
