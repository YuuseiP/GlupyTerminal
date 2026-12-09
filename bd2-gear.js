(function (root) {
  'use strict';
  const Budget = root.BD2Budget ?? (typeof module !== 'undefined' && module.exports ? require('./bd2-budget.js') : null);
  const keys = ['CST_HEALTH', 'CST_PHYSICALDAMAGE', 'CST_MAGICDAMAGE', 'CST_PHYSICALDEFENSE', 'CST_MAGICDEFENSE', 'CST_CRITICALCHANCE', 'CST_CRITICALDAMAGERATE', 'CST_ELEMENT_DAMAGE', 'CST_ELEMENT_RESISTANCE'];
  const labels = ['生命', '攻击', '魔法力', '物理抗性', '魔法抗性', '暴击率', '暴击伤害', '属性伤害', '属性抵抗'];
  const slots = ['武器', '盔甲', '头盔', '饰品', '手部'];
  const options = ['生命', '生命%', '攻击', '攻击%', '魔法力', '魔法力%', '物抗', '魔抗', '暴击率', '爆伤', '水伤', '火伤', '风伤', '光伤', '暗伤', '水抗', '火抗', '风抗', '全属性伤害', '全属性抵抗'];
  const mapping = [0, 0, 1, 1, 2, 2, 3, 4, 5, 6, 7, 7, 7, 7, 7, 8, 8, 8, 7, 8];
  const elements = ['CetWater', 'CetFire', 'CetWind', 'CetLight', 'CetDark'];
  const nodeTypes = ['CpntConnectionPotentialStat', 'CpntPublicPotentialStat'];
  const legacyPrivate = item => Boolean(item.exclusive) || /^94[123]/.test(String(item.Id));
  const number = value => Number.isFinite(value) ? value : 0;
  const defaultLimits = { critCap: 100, critConversion: 6, attackCap: 100000 };
  const ranks = ['—', 'C', 'B', 'A', 'S'];
  const refineScore = rank => rank?.length === 3 && rank.every(value => value >= 1 && value <= 4) ? rank.reduce((sum, value, index) => sum + (index + 1) * value, 0) : null;
  const wikiRefineScore = rank => refineScore(rank) == null ? null : refineScore(rank) + 6;
  const rankText = rank => refineScore(rank) == null ? '未精炼' : `${rank.map(value => ranks[value] ?? '—').join('/')} · ${refineScore(rank)} 分`;

  function equippedOptions(item, character) {
    if (!item) return [];
    const exclusive = item.PrivateUniqueCharId === character.UniqueCharId || (item.PrivateUniqueCharId == null && item.owner === character.instance);
    return [...(item.main ?? []), ...(item.sub ?? []), exclusive ? item.exclusive : null].filter(Boolean);
  }

  function statInputs(member, equipment) {
    const { character } = member;
    const flat = Array(9).fill(0);
    const ratio = Array(9).fill(0);
    for (const option of equipment.flatMap(item => equippedOptions(item, character))) {
      const index = mapping[option.Id - 1];
      if (index == null) continue;
      const element = option.Id >= 11 && option.Id <= 15 ? option.Id - 11 : option.Id >= 16 && option.Id <= 18 ? option.Id - 16 : null;
      if (element != null && character.element !== elements[element]) continue;
      const proportional = option.percent && index <= 2;
      const value = option.raw ?? option.value / (option.percent ? 100 : 1);
      (proportional ? ratio : flat)[index] += value;
    }
    return { flat, ratio };
  }

  function panel(member, equipment, limits = defaultLimits, buffs = {}, wiki = false) {
    const { scenario } = member;
    const { flat, ratio } = statInputs(member, equipment);
    const base = keys.map((key, index) => {
      const component = scenario.components?.[key];
      if (component) {
        const initial = component.baseValue;
        const added = (initial + component.flat + flat[index]) * (1 + component.ratio + ratio[index]) - initial;
        const value = index <= 2 ? Math.trunc(Math.min(index ? limits.attackCap : Infinity, added) + 1e-9) : Math.trunc(added * 10000 + 1e-8) / 100;
        return initial + value;
      }
      const initial = scenario.stats[key];
      return index <= 2 ? Math.trunc((initial + flat[index]) * (1 + ratio[index]) + 1e-9) : initial + flat[index] * 100;
    });
    const cap = limits.critCap;
    if (!scenario.components) base[6] -= Math.max(0, scenario.stats[keys[5]] - cap) * limits.critConversion;
    base[5] += number(buffs.crit);
    const overflow = Math.max(0, base[5] - cap);
    base[6] += number(buffs.critDamage) + (wiki ? Math.floor(overflow + 1e-9) : overflow) * limits.critConversion;
    const attackIndex = ['magic', 'fixedMagic', 'shield'].includes(member.role) ? 2 : 1;
    base[attackIndex] *= 1 + number(buffs.attack) / 100;
    return base;
  }

  function goalIndex(role) {
    if (['magic', 'fixedMagic', 'shield'].includes(role)) return 2;
    return ['hp', 'support'].includes(role) ? 0 : 1;
  }

  function outputMetric(member, stats, settings) {
    const power = Math.max(0, stats[goalIndex(member.role)]);
    if (member.role === 'support' || member.role === 'shield') return power;
    const element = settings.advantage ? Math.max(0, 1 + stats[7] / 100) : 1;
    if (member.role === 'fixed' || member.role === 'fixedMagic') return power * element;
    const crit = ['guaranteed', 'wiki'].includes(settings.critMode) ? 1 : Math.max(0, Math.min(1, stats[5] / (settings.limits ?? defaultLimits).critCap));
    return power * Math.max(0, 1 + crit * Math.min(stats[6], 10000) / 100) * element;
  }

  function wikiRatio(member, equipment, settings) {
    if (member.role === 'support' || member.role === 'shield') return null;
    const limits = settings.limits ?? defaultLimits;
    const buffs = settings.buffs ?? {};
    const hp = member.role === 'hp';
    const fixed = ['fixed', 'fixedMagic'].includes(member.role);
    const statIndex = goalIndex(member.role);
    const statName = hp ? '生命' : statIndex === 2 ? '魔法力' : '攻击';
    const fixedStep = hp ? 98 : 12;
    const percentStep = hp ? .108 : .09;
    const baseGear = equipment.map(item => item && { ...item, sub: [] });
    const solveFor = totalSubs => {
      const rows = [];
      for (const scenario of member.character.scenarios) {
        const current = { ...member, scenario };
        const { flat, ratio } = statInputs(current, baseGear);
        const noBuff = panel(current, baseGear, limits, {}, true);
        const battle = panel(current, baseGear, limits, buffs, true);
        const component = scenario.components?.[keys[statIndex]];
        const baseFlat = component ? component.baseValue + component.flat + flat[statIndex] : scenario.stats[keys[statIndex]] + flat[statIndex];
        const baseRate = (component?.ratio ?? 0) + ratio[statIndex];
        let best = null;
        for (let flatCount = 0; flatCount <= totalSubs; flatCount++) {
          for (let percentCount = 0; flatCount + percentCount <= totalSubs; percentCount++) {
            const critCount = fixed ? 0 : totalSubs - flatCount - percentCount;
            if (fixed && flatCount + percentCount !== totalSubs) continue;
            const power = Math.floor((baseFlat + fixedStep * flatCount) * (1 + baseRate + percentStep * percentCount) + 1e-9);
            const naturalCrit = noBuff[6] + number(buffs.critDamage) + critCount * 18;
            const selection = fixed ? power : power * (1 + naturalCrit / 100);
            if (best && selection <= best.selection + 1e-7) continue;
            const critDamage = battle[6] + critCount * 18;
            const output = power * (hp ? 1 : 1 + number(buffs.attack) / 100) * (fixed ? 1 : 1 + critDamage / 100);
            best = { binding: scenario.target, totalSubs, statName, flatCount, percentCount, critCount, power, critDamage, selection,
              unadvantaged: output, advantaged: output * (1 + battle[7] / 100) };
          }
        }
        if (best) rows.push(best);
      }
      return rows;
    };
    const rows15 = solveFor(15);
    if (!rows15.length) return null;
    const rows10 = solveFor(10);
    return {
      neutral: rows15.reduce((best, row) => row.unadvantaged > best.unadvantaged ? row : best),
      advantage: rows15.reduce((best, row) => row.advantaged > best.advantaged ? row : best),
      practical: rows10.length ? rows10.reduce((best, row) => row.unadvantaged > best.unadvantaged ? row : best) : null
    };
  }

  // 辅助 / 护盾角色的实用（10词条）与极限（15词条）毕业参考面板
  function supportBenchmark(member, equipment, settings) {
    const limits = settings.limits ?? defaultLimits;
    const baseGear = equipment.map(item => item && { ...item, sub: [] });
    const { flat, ratio } = statInputs(member, baseGear);
    const statIndex = member.role === 'shield' ? 2 : 0;
    const pctStep = member.role === 'shield' ? .09 : .108;
    const component = member.scenario.components?.[keys[statIndex]];
    const baseFlat = component ? component.baseValue + component.flat + flat[statIndex] : member.scenario.stats[keys[statIndex]] + flat[statIndex];
    const baseRate = (component?.ratio ?? 0) + ratio[statIndex];
    const calc = n => Math.floor(baseFlat * (1 + baseRate + pctStep * n) + 1e-9);
    const dt = defenseTargetsOf(member, settings);
    return {
      statIndex,
      statName: labels[statIndex],
      practical: calc(10),
      max: calc(15),
      physTarget: dt.phys,
      magicTarget: dt.magic,
      minHp: number(member.minHp),
      goal: number(member.goal)
    };
  }

  const defenseIndexOf = (member, settings) => {
    if (member.physDefense != null || member.magicDefense != null) {
      return number(member.magicDefense) > 0 && number(member.physDefense) <= 0 ? 4 : 3;
    }
    return (member.defenseType ?? settings.defense) === 'magic' ? 4 : 3;
  };

  function defenseTargetsOf(member, settings) {
    if (member.physDefense != null || member.magicDefense != null) {
      const phys = Math.max(0, number(member.physDefense));
      const magic = Math.max(0, number(member.magicDefense));
      const primaryIndex = magic > 0 && phys <= 0 ? 4 : 3;
      return { phys, magic, primaryIndex, primaryTarget: primaryIndex === 4 ? magic : phys };
    }
    const primaryIndex = (member.defenseType ?? settings.defense) === 'magic' ? 4 : 3;
    const primaryTarget = Math.max(0, number(member.defense ?? settings.defenseTarget));
    return { phys: primaryIndex === 3 ? primaryTarget : 0, magic: primaryIndex === 4 ? primaryTarget : 0, primaryIndex, primaryTarget };
  }

  function score(member, stats, settings) {
    const dt = defenseTargetsOf(member, settings);
    const otherDefense = dt.primaryIndex === 3 ? 4 : 3;
    let survival;
    if (dt.phys <= 0 && dt.magic <= 0) {
      survival = Math.log1p(stats[0]);
    } else if (dt.phys > 0 && dt.magic > 0) {
      const pDef = Math.max(0, Math.min(90, stats[3]));
      const mDef = Math.max(0, Math.min(90, stats[4]));
      survival = Math.log1p(stats[0]) - .5 * Math.log(1 - pDef / 100) - .5 * Math.log(1 - mDef / 100);
    } else {
      const defense = Math.max(0, Math.min(90, stats[dt.primaryIndex]));
      survival = Math.log1p(stats[0]) - Math.log(1 - defense / 100);
    }
    const missingPhys = Math.max(0, dt.phys - stats[3]) / 100;
    const missingMagic = Math.max(0, dt.magic - stats[4]) / 100;
    const statIndex = goalIndex(member.role);
    const hardGoal = number(member.goal);
    const fitPower = number(member.fitPower);
    const goalPenalty = hardGoal > 0 ? 3 * Math.max(0, 1 - stats[statIndex] / hardGoal) : 0;
    const fitPowerPenalty = fitPower > 0 && fitPower > hardGoal ? 1.4 * Math.max(0, 1 - stats[statIndex] / fitPower) : 0;
    const fitCdmg = number(member.fitCdmg);
    const cdmgPenalty = fitCdmg > 0 && !['support', 'shield', 'fixed', 'fixedMagic'].includes(member.role)
      ? 1.2 * Math.max(0, 1 - stats[6] / fitCdmg) : 0;
    const minHp = number(member.minHp);
    const hpPenalty = minHp > 0 ? 4 * Math.max(0, 1 - stats[0] / minHp) : 0;
    const penalty = (missingPhys + missingMagic) * 6 + goalPenalty + fitPowerPenalty + cdmgPenalty + hpPenalty;
    if (member.role === 'support') return survival + (dt.phys <= 0 && dt.magic <= 0 ? 0 : Math.min(stats[otherDefense], 90) / 350) - penalty;
    if (member.role === 'shield') return 1.25 * Math.log1p(stats[2]) + (member.preferHp ? .75 : .55) * survival - penalty;
    const output = Math.log1p(outputMetric(member, stats, settings));
    // 抑制暴击率溢出：不刻意通过装备把暴击率堆过 100%（例如堆到 113.3%）
    const critCap = (settings.limits ?? defaultLimits).critCap;
    const critOverflowPenalty = settings.critMode === 'wiki' ? 0 : Math.max(0, stats[5] - critCap) * .016;
    const survivalWeight = settings.critMode === 'wiki' ? 0 : member.preferHp ? .42 : member.role === 'fixed' || member.role === 'fixedMagic' ? .18 : .14;
    return output + survivalWeight * survival - penalty - critOverflowPenalty;
  }

  function assignment(weights) {
    const rows = weights.length;
    if (!rows) return [];
    const cols = weights[0].length;
    const left = Array(rows + 1).fill(0), right = Array(cols + 1).fill(0);
    const matched = Array(cols + 1).fill(0), prev = Array(cols + 1).fill(0);
    for (let row = 1; row <= rows; row++) {
      matched[0] = row;
      let col = 0;
      const distances = Array(cols + 1).fill(Infinity), used = Array(cols + 1).fill(false);
      do {
        used[col] = true;
        const current = matched[col];
        let delta = Infinity, next = 0;
        for (let candidate = 1; candidate <= cols; candidate++) {
          if (used[candidate]) continue;
          const cost = -weights[current - 1][candidate - 1] - left[current] - right[candidate];
          if (cost < distances[candidate]) { distances[candidate] = cost; prev[candidate] = col; }
          if (distances[candidate] < delta) { delta = distances[candidate]; next = candidate; }
        }
        for (let candidate = 0; candidate <= cols; candidate++) {
          if (used[candidate]) { left[matched[candidate]] += delta; right[candidate] -= delta; }
          else distances[candidate] -= delta;
        }
        col = next;
      } while (matched[col]);
      do { const next = prev[col]; matched[col] = matched[next]; col = next; } while (col);
    }
    const result = Array(rows).fill(-1);
    for (let col = 1; col <= cols; col++) if (matched[col]) result[matched[col] - 1] = col - 1;
    return result;
  }

  function plan(snapshot, members, settings) {
    const limits = snapshot.limits ?? defaultLimits;
    const subTarget = settings.subTarget === 3 ? 3 : 2;
    const refinePreset = Budget?.refinePresetFor(settings.refineTarget) ?? { score: 18, rank: [2, 2, 4] };
    settings = { ...settings, limits, subTarget, refineTarget: refinePreset.score, refineRank: refinePreset.rank };
    const eco = Budget?.buildEconomy(snapshot) ?? null;
    const layouts = members.map(() => Array(5).fill(null));
    const lineupOwners = new Set(members.map(member => member.character.instance));
    const eligible = (item, member) => {
      if (member.skipGear) return false;
      if (settings.keepWorn && item.owner !== '0' && !lineupOwners.has(item.owner)) return false;
      if (item.PrivateUniqueCharId == null && legacyPrivate(item)) return item.owner === member.character.instance;
      return item.PrivateUniqueCharId > 0 ? item.PrivateUniqueCharId === member.character.UniqueCharId : true;
    };
    const statsOf = (member, gear) => panel(member, gear, limits, settings.buffs, settings.critMode === 'wiki');
    const evaluate = (member, gear) => score(member, statsOf(member, gear), settings);
    const replace = (gear, slot, item) => gear.map((entry, index) => index === slot ? item : entry);
    const bySlot = slots.map((_, slot) => snapshot.gear.filter(item => item.SlotType === slot));
    const reserved = new Set();
    const templates = new Map((snapshot.catalog ?? []).map(template => [template.Id, template]));
    const observed = optionPools(snapshot);
    const results = Array(members.length);

    // 垫队（skipGear）直接跳过，不参与装备池竞争
    members.forEach((original, index) => {
      if (!original.skipGear) return;
      const worn = Array(5).fill(null);
      for (const item of snapshot.gear) if (item.owner === original.character.instance && item.SlotType >= 0 && item.SlotType < 5) worn[item.SlotType] = item;
      const wornStats = statsOf(original, worn);
      const empty = Array(5).fill(null);
      const nakedStats = statsOf(original, empty);
      const dt = defenseTargetsOf(original, settings);
      results[index] = {
        member: original, gear: empty, target: empty, worn, wornStats, ownedStats: nakedStats, targetStats: nakedStats,
        recommendations: empty.map((_, slot) => ({ action: '攻略跳过', type: 'skip', owned: null, slot })),
        bindings: [], currentBinding: original.scenario.target, wiki: null, benchmark: null,
        graduation: { kind: 'skip', owned: 1, target: 1, defenseIndex: dt.primaryIndex, defenseTarget: 0, physTarget: 0, magicTarget: 0, minHp: 0 },
        potential: []
      };
    });

    // 分层分配：主 C（priority>=3）先独占全库存择优 -> 核心辅助/护盾（>=2）-> 常规辅助（<2）
    const activeIndices = members.map((m, i) => ({ m, i })).filter(({ m }) => !m.skipGear && !m.filler);
    const tiers = [
      activeIndices.filter(({ m }) => (m.priority ?? 1) >= 3).map(({ i }) => i),
      activeIndices.filter(({ m }) => (m.priority ?? 1) >= 2 && (m.priority ?? 1) < 3).map(({ i }) => i),
      activeIndices.filter(({ m }) => (m.priority ?? 1) < 2).map(({ i }) => i)
    ].filter(group => group.length > 0);

    for (const tierIndices of tiers) {
      const tierMembers = tierIndices.map(i => members[i]);
      // 1. 当前层内跑匈牙利分配，仅从未被更高层占用的库存中挑选
      for (let pass = 0; pass < 3; pass++) {
        for (const slot of [3, 4, 0, 1, 2]) {
          const slotAvailable = bySlot[slot].filter(item => !reserved.has(item.instance));
          const pool = [...slotAvailable, ...tierMembers.map(() => null)];
          const weights = tierMembers.map((member, localIdx) => {
            const globalIdx = tierIndices[localIdx];
            const without = replace(layouts[globalIdx], slot, null);
            const baseline = evaluate(member, without);
            return pool.map(item => {
              if (!item) return 0;
              if (!eligible(item, member)) return -1e6;
              return (evaluate(member, replace(without, slot, item)) - baseline) * (member.priority ?? 1) + 1e-8;
            });
          });
          assignment(weights).forEach((column, localIdx) => { layouts[tierIndices[localIdx]][slot] = pool[column]; });
        }
      }
      // 先把当前层的库存分配记入层内占用，避免层内成员在阶段 2 互相抢占
      const tierReserved = new Set(tierIndices.flatMap(i => layouts[i]).filter(Boolean).map(item => item.instance));
      for (const inst of tierReserved) reserved.add(inst);

      // 2. 当前层内逐人做培养/洗词条/制作优化
      for (const index of tierIndices) {
        const original = members[index];
        const worn = Array(5).fill(null);
        for (const item of snapshot.gear) if (item.owner === original.character.instance && item.SlotType >= 0 && item.SlotType < 5) worn[item.SlotType] = item;
        const wornStats = statsOf(original, worn);
        const bindingChoices = original.autoBinding ? original.character.scenarios : [original.scenario];
        const bestBinding = (gear, baseline) => bindingChoices.reduce((best, scenario) => {
          const candidate = { ...original, scenario };
          return evaluate(candidate, gear) > evaluate(best, gear) + 1e-8 ? candidate : best;
        }, baseline);
        const gear = layouts[index];
        const current = bestBinding(gear, original);
        const ownedStats = statsOf(current, gear);
        let member = current;
        const target = [...gear];
        const subCtx = { member, settings, eco };
        const candidates = bySlot.map((items, slot) => {
          const pool = items.filter(item => (item === gear[slot] || !reserved.has(item.instance)) && eligible(item, member));
          const byTemplate = new Map();
          for (const item of pool) {
            const existing = byTemplate.get(item.Id);
            const value = evaluate(member, replace(gear, slot, item));
            if (!existing || value > existing.value) byTemplate.set(item.Id, { item, value });
          }
          const available = [...byTemplate.values()];
          const ownedCandidates = new Set([gear[slot], ...available.filter(row => row.item.PrivateUniqueCharId > 0 || templates.has(row.item.Id)).map(row => row.item),
            ...available.sort((left, right) => right.value - left.value).slice(0, 8).map(row => row.item)]);
          const variants = [...ownedCandidates].filter(Boolean).flatMap(item => upgradeVariants(item, templates.get(item.Id), observed, refinePreset));
          for (const template of templates.values()) {
            if (template.SlotType !== slot || !template.recipeId || byTemplate.has(template.Id) || template.main.some(group => group.length !== 1)) continue;
            variants.push({ ...template, main: scaleTemplateMain(template, refinePreset.score), sub: [], blueprint: true, rank: [...refinePreset.rank], Level: template.MaxLevel, craft: true });
          }
          return variants;
        });
        for (let pass = 0; pass < 2; pass++) {
          subCtx.member = member;
          for (const slot of [3, 4, 0, 1, 2]) {
            // 与 optimizeSubs 同口径：2 词条模式下非核心副词条不计收益，保证「原样保留」与「锁 1 洗 2」可比
            const coreOnly = item => subTarget === 2 && item?.sub?.length ? { ...item, sub: item.sub.map(option => option && isUsefulSub(member, settings, option) ? option : null) } : item;
            let best = target[slot], bestScore = evaluate(member, replace(target, slot, coreOnly(best))) - investmentCost(best, subCtx);
            for (const option of candidates[slot]) {
              const item = { ...option };
              if (item.subSlots) optimizeSubs(item, target, slot, candidate => evaluate(member, candidate), replace, universalBonus(member), subCtx);
              const value = evaluate(member, replace(target, slot, coreOnly(item))) - investmentCost(item, subCtx);
              if (value > bestScore + 1e-8) { best = item; bestScore = value; }
            }
            target[slot] = best;
          }
          member = bestBinding(target, member);
        }
        // 若最终换掉了原本的 gear[slot]，释放旧件给后续低层使用，同时锁定新选中的实物底子
        const usedFinal = new Set(target.map(item => item && !item.craft ? (item.base ?? item).instance : null).filter(Boolean));
        for (const item of gear) if (item && !usedFinal.has(item.instance)) reserved.delete(item.instance);
        for (const inst of usedFinal) reserved.add(inst);

        const dt = defenseTargetsOf(member, settings);
        const recommendations = target.map((item, slot) => {
          const owned = gear[slot];
          if (!item) return { action: '缺少可用装备', type: 'missing', owned, slot };
          const base = item.craft ? null : item.base ?? item;
          if (base) reserved.add(base.instance);
          const currentLayout = replace(target, slot, owned ?? base);
          const targetStats = statsOf(member, target);
          const baseStats = statsOf(member, currentLayout);
          const gain = evaluate(member, target) - evaluate(member, replace(target, slot, owned));
          const steps = equipmentSteps(member, item, base, subCtx);
          const defenseIndex = dt.primaryIndex;
          const currentStats = statsOf(member, gear);
          const singleStats = statsOf(member, replace(gear, slot, item));
          const singleDefense = singleStats[defenseIndex];
          const lowersPhys = dt.phys > 0 && singleStats[3] + 1e-6 < dt.phys && singleStats[3] + 1e-6 < currentStats[3];
          const lowersMagic = dt.magic > 0 && singleStats[4] + 1e-6 < dt.magic && singleStats[4] + 1e-6 < currentStats[4];
          const lowersBelowTarget = lowersPhys || lowersMagic;
          const actualGain = outputMetric(member, targetStats, settings) / Math.max(1, outputMetric(member, baseStats, settings)) - 1;
          const hasSubChange = steps.sub.some(change => change.type === 'wash' || change.type === 'open');
          const type = item.craft ? 'craft' : steps.upgrade || steps.refine || steps.main.length || hasSubChange ? 'invest' : steps.equip ? 'equip' : 'keep';
          const cost = { craft: item.craft ? 1 : 0, upgrade: steps.upgrade ? steps.upgrade - (base?.Level ?? 0) : 0, refine: steps.refine ? 1 : 0,
            wash: steps.sub.filter(change => change.type === 'wash').length, open: steps.sub.filter(change => change.type === 'open').length, main: steps.main.length };
          const lockInfo = washPlan(item, true, subCtx);
          const effort = investmentCost(item, subCtx) + (steps.equip ? .001 : 0);
          const rec = { action: { craft: '制作', invest: '培养', equip: '换装', keep: '直接沿用' }[type], type, slot, item, owned, upgradeBase: base, gain, actualGain, steps, cost, lockInfo, effort,
            efficiency: gain / Math.max(.004, effort),
            universal: (item.sub ?? []).filter(option => universalOption(member.role, option)).length,
            defenseGain: targetStats[defenseIndex] - baseStats[defenseIndex], healthGain: targetStats[0] - baseStats[0], singleDefense, lowersBelowTarget };
          rec.budget = Budget?.itemBudget(eco, rec, settings) ?? null;
          return rec;
        });
        const bindings = (member.character.scenarios ?? []).map(scenario => ({ target: scenario.target, gain: evaluate({ ...member, scenario }, gear) - evaluate(member, gear) })).sort((left, right) => right.gain - left.gain);
        const targetStats = statsOf(member, target);
        const wiki = wikiRatio(member, target, settings);
        const benchmark = wiki ? null : supportBenchmark(member, target, settings);
        results[index] = { member, gear, target, worn, wornStats, ownedStats, targetStats, recommendations, bindings, currentBinding: current.scenario.target,
          wiki, benchmark, fit: fitStatus(member, wornStats, targetStats, settings), graduation: graduation(member, wornStats, targetStats, wiki, settings),
          potential: potentials(snapshot, member, statsOf(member, gear), settings) };
      }
    }

    // 垫队（filler）：主力各层分完后，只从剩余的现成装备里挑（不培养、不制作），先满足该队抗性目标，再最大化输出
    const fillerIndices = members.map((m, i) => ({ m, i })).filter(({ m }) => m.filler && !m.skipGear).map(({ i }) => i);
    if (fillerIndices.length) {
      const fillerScore = (member, gear) => {
        const stats = statsOf(member, gear);
        const dt = defenseTargetsOf(member, settings);
        const missing = Math.max(0, dt.phys - stats[3]) + Math.max(0, dt.magic - stats[4]);
        const critCap = (settings.limits ?? defaultLimits).critCap;
        const overflow = settings.critMode === 'wiki' ? 0 : Math.max(0, stats[5] - critCap) * .016;
        // 抗性缺口压倒一切（每缺 1% 扣 0.5），达标后比输出；生命只作极小的平局项
        return -missing * .5 + Math.log1p(outputMetric(member, stats, settings)) - overflow + .01 * Math.log1p(stats[0]);
      };
      const fillers = fillerIndices.map(i => members[i]);
      for (let pass = 0; pass < 3; pass++) {
        for (const slot of [3, 4, 0, 1, 2]) {
          const pool = [...bySlot[slot].filter(item => !reserved.has(item.instance) && !fillerIndices.some(i => layouts[i][slot] === item)), ...fillerIndices.map(i => layouts[i][slot]).filter(Boolean)];
          const uniquePool = [...new Set(pool), ...fillers.map(() => null)];
          const weights = fillers.map((member, localIdx) => {
            const without = replace(layouts[fillerIndices[localIdx]], slot, null);
            const baseline = fillerScore(member, without);
            return uniquePool.map(item => !item ? 0 : !eligible(item, member) ? -1e6 : fillerScore(member, replace(without, slot, item)) - baseline + 1e-8);
          });
          assignment(weights).forEach((column, localIdx) => { layouts[fillerIndices[localIdx]][slot] = uniquePool[column]; });
        }
      }
      for (const index of fillerIndices) {
        const member = members[index];
        const gear = layouts[index];
        for (const item of gear) if (item) reserved.add(item.instance);
        const worn = Array(5).fill(null);
        for (const item of snapshot.gear) if (item.owner === member.character.instance && item.SlotType >= 0 && item.SlotType < 5) worn[item.SlotType] = item;
        const wornStats = statsOf(member, worn);
        const targetStats = statsOf(member, gear);
        const dt = defenseTargetsOf(member, settings);
        const recommendations = gear.map((item, slot) => {
          if (!item) return { action: '缺少可用装备', type: 'missing', owned: worn[slot], slot };
          const moved = item.owner !== member.character.instance;
          const without = replace(gear, slot, worn[slot]);
          const gain = fillerScore(member, gear) - fillerScore(member, without);
          return { action: moved ? '垫队换装' : '直接沿用', type: moved ? 'equip' : 'keep', filler: true, slot, item, owned: worn[slot], upgradeBase: item, gain,
            actualGain: outputMetric(member, targetStats, settings) / Math.max(1, outputMetric(member, statsOf(member, without), settings)) - 1,
            steps: { equip: moved, upgrade: 0, refine: null, main: [], sub: [] }, cost: { craft: 0, upgrade: 0, refine: 0, wash: 0, open: 0, main: 0 },
            lockInfo: null, effort: .001, efficiency: gain / .004, universal: 0,
            defenseGain: targetStats[dt.primaryIndex] - statsOf(member, without)[dt.primaryIndex], healthGain: targetStats[0] - statsOf(member, without)[0],
            singleDefense: targetStats[dt.primaryIndex], lowersBelowTarget: false, budget: null };
        });
        results[index] = { member, gear, target: [...gear], worn, wornStats, ownedStats: targetStats, targetStats, recommendations, bindings: [], currentBinding: member.scenario.target,
          wiki: null, benchmark: null, fit: { active: false }, filler: true,
          graduation: graduation(member, targetStats, targetStats, null, settings), potential: [] };
      }
    }
    return results;
  }

  // 攻略参考面板拟合度：对比方案面板与攻略给定的攻/魔、爆伤、血量、抗性参考线
  function fitStatus(member, wornStats, targetStats, settings) {
    const dt = defenseTargetsOf(member, settings);
    const statIndex = goalIndex(member.role);
    const powerTarget = Math.max(number(member.goal), number(member.fitPower));
    const cdmgTarget = ['support', 'shield', 'fixed', 'fixedMagic'].includes(member.role) ? 0 : number(member.fitCdmg);
    const hpTarget = number(member.minHp);
    const active = powerTarget > 0 || cdmgTarget > 0 || hpTarget > 0;
    if (!active) return { active: false };
    const gaps = [];
    if (powerTarget > 0 && targetStats[statIndex] + 1 < powerTarget) gaps.push(`${labels[statIndex]}差 ${Math.ceil(powerTarget - targetStats[statIndex])}`);
    if (cdmgTarget > 0 && targetStats[6] + .1 < cdmgTarget) gaps.push(`爆伤差 ${(cdmgTarget - targetStats[6]).toFixed(1)}%`);
    if (hpTarget > 0 && targetStats[0] + 1 < hpTarget) gaps.push(`生命差 ${Math.ceil(hpTarget - targetStats[0])}`);
    if (dt.phys > 0 && targetStats[3] + 1e-6 < dt.phys) gaps.push(`物抗差 ${(dt.phys - targetStats[3]).toFixed(1)}%`);
    if (dt.magic > 0 && targetStats[4] + 1e-6 < dt.magic) gaps.push(`魔抗差 ${(dt.magic - targetStats[4]).toFixed(1)}%`);
    let ratio = 1;
    if (powerTarget > 0 && cdmgTarget > 0) {
      ratio = (targetStats[statIndex] * (1 + targetStats[6] / 100)) / (powerTarget * (1 + cdmgTarget / 100));
    } else if (powerTarget > 0) {
      ratio = targetStats[statIndex] / powerTarget;
    } else if (cdmgTarget > 0) {
      ratio = targetStats[6] / cdmgTarget;
    } else if (hpTarget > 0) {
      ratio = targetStats[0] / hpTarget;
    }
    return { active: true, met: gaps.length === 0, powerTarget, cdmgTarget, hpTarget, statIndex, ratio, gaps };
  }

  // 毕业度：输出角色 = 必暴口径输出 ÷ 15 条理想副词条配比的输出；坦克/辅助 = 抗性或血量达标度。
  function graduation(member, ownedStats, targetStats, wiki, settings) {
    const dt = defenseTargetsOf(member, settings);
    const minHp = number(member.minHp);
    const defense = stats => {
      if (dt.phys > 0 && dt.magic > 0) return .5 * Math.min(1, Math.max(0, stats[3]) / dt.phys) + .5 * Math.min(1, Math.max(0, stats[4]) / dt.magic);
      if (dt.primaryTarget > 0) return Math.min(1, Math.max(0, stats[dt.primaryIndex]) / dt.primaryTarget);
      if (minHp > 0) return Math.min(1, Math.max(0, stats[0]) / minHp);
      return Math.min(1, Math.max(0, stats[0]) / Math.max(1, targetStats[0]));
    };
    if (!wiki) {
      const kind = dt.phys <= 0 && dt.magic <= 0 ? 'hp' : 'defense';
      return { kind, owned: defense(ownedStats), target: defense(targetStats), defenseIndex: dt.primaryIndex, defenseTarget: dt.primaryTarget, physTarget: dt.phys, magicTarget: dt.magic, minHp };
    }
    const metric = stats => outputMetric(member, stats, { ...settings, critMode: 'guaranteed', advantage: false });
    const ideal = wiki.neutral.unadvantaged;
    return { kind: 'output', owned: metric(ownedStats) / ideal, target: metric(targetStats) / ideal, ideal, defenseIndex: dt.primaryIndex, defenseTarget: dt.primaryTarget, physTarget: dt.phys, magicTarget: dt.magic, minHp,
      defenseOwned: defense(ownedStats), defenseTargetRatio: defense(targetStats), critOwned: ownedStats[5], critTarget: targetStats[5] };
  }

  // 通用词条：同类角色都吃的副词条（不含暴击率，避免溢出暴击挤占爆伤/主属性）。
  const universalSets = {
    physical: [3, 4, 10, 19], fixed: [3, 4, 19], magic: [5, 6, 10, 19], fixedMagic: [5, 6, 19],
    hp: [1, 2, 10], support: [1, 2, 7, 8, 20], shield: [5, 6, 7, 8]
  };
  const universalOption = (role, option) => Boolean(option) && (universalSets[role] ?? []).includes(option.Id);
  function universalBonus(roleOrMember) {
    const role = typeof roleOrMember === 'string' ? roleOrMember : roleOrMember?.role;
    const preferSub = typeof roleOrMember === 'object' ? roleOrMember?.preferSub : null;
    return subs => subs.reduce((sum, option) => sum + (universalOption(role, option) ? .002 : 0) + (preferSub && option?.Id === preferSub ? .008 : 0), 0);
  }

  // 判断某条副词条对该角色当前目标是否属于「有效词条」
  function isUsefulSub(member, settings, option) {
    if (!option) return false;
    const id = option.Id;
    const dt = defenseTargetsOf(member, settings);
    if (dt.phys > 0 && id === 7) return true;
    if (dt.magic > 0 && id === 8) return true;
    if (member.role === 'support') return id === 1 || id === 2 || id === 20 || (dt.phys <= 0 && dt.magic <= 0 && (id === 1 || id === 2));
    if (member.role === 'shield') return id === 5 || id === 6 || ((member.preferHp || member.minHp > 0) && (id === 1 || id === 2));
    if (member.role === 'hp') return id === 1 || id === 2 || id === 10 || (settings.critMode === 'expected' && id === 9);
    const isMag = member.role === 'magic' || member.role === 'fixedMagic';
    const isFixed = member.role === 'fixed' || member.role === 'fixedMagic';
    if (isMag ? (id === 5 || id === 6) : (id === 3 || id === 4)) return true;
    if (!isFixed && id === 10) return true;
    if (!isFixed && settings.critMode === 'expected' && id === 9) return true;
    if (member.minHp > 0 && (id === 1 || id === 2)) return true;
    return false;
  }

  function optimizeSubs(item, layout, slot, evaluate, replace, bonus = () => 0, ctx = null) {
    const slotPools = item.subSlots;
    const interchangeable = slotPools.every(pool => pool === slotPools[0] || pool.length === slotPools[0].length && pool.every((option, index) => option.Id === slotPools[0][index].Id && option.value === slotPools[0][index].value));
    const subTarget = ctx?.settings?.subTarget === 3 ? 3 : 2;
    let best = item.sub, bestScore = -Infinity, bestMatches = -1;
    const current = item.base?.sub ?? [];
    const candidate = replace(layout, slot, item);

    const tryCombo = subs => {
      item.sub = subs;
      // 真实洗练机制：0 锁或锁 1 洗 2 时，未锁定的无效词条会被一起洗掉，不能既洗练又把未锁无效词条算作保留收益
      if (item.base && subs.every(Boolean)) {
        const ch = subChanges(current, subs, interchangeable);
        const hasWash = ch.some(row => row.type === 'wash' || row.type === 'open');
        if (hasWash) {
          const keptUseful = ch.filter(row => row.type === 'keep' && (!ctx?.member || isUsefulSub(ctx.member, ctx.settings, row.to))).length;
          const keptJunk = ch.filter(row => row.type === 'keep' && ctx?.member && !isUsefulSub(ctx.member, ctx.settings, row.to)).length;
          if (keptUseful < 2 && keptJunk > 0) return;
        }
      }
      // 已有装备（2 词条模式）：非核心词条（如输出位的生命 +96）不计收益，避免「1 有效 + 2 垃圾」原样保留压过锁 1 洗 2
      const discountJunk = subTarget === 2 && item.base && ctx?.member;
      if (discountJunk) item.sub = subs.map(option => option && isUsefulSub(ctx.member, ctx.settings, option) ? option : null);
      const statValue = evaluate(candidate);
      item.sub = subs;
      const value = statValue - washCost(item, interchangeable, ctx) + bonus(item.sub);
      if (value < bestScore - 1e-8) return;
      const matches = item.base ? subChanges(current, item.sub, interchangeable).filter(row => row.type === 'keep').length : 0;
      if (value > bestScore + 1e-8 || matches > bestMatches) { best = subs; bestScore = value; bestMatches = matches; }
    };

    // 实用 2 词条模式：对新制作与已有装备均评估「2 有效词条 + 第 3 条任意(null)」，真实反映 0 锁 / 锁 1 洗 2 停手
    if (subTarget === 2) {
      for (const first of slotPools[0]) for (const second of slotPools[1]) {
        if (interchangeable && first.Id > second.Id) continue;
        tryCombo([first, second, null]);
      }
    }

    for (const first of slotPools[0]) for (const second of slotPools[1]) for (const third of slotPools[2]) {
      if (interchangeable && (first.Id > second.Id || second.Id > third.Id)) continue;
      tryCombo([first, second, third]);
    }
    if (interchangeable && current.length) {
      const arranged = [];
      for (const change of subChanges(current, best, true)) arranged[change.slot] = change.to;
      best = arranged;
    }
    item.sub = best;
  }

  function subChanges(before, after, interchangeable = false) {
    const len = Math.max(before.length, after.length);
    const rows = Array.from({ length: len }, (_, slot) => ({ slot, from: before[slot], to: after[slot] }));
    if (interchangeable) {
      const remaining = after.filter(Boolean);
      for (const row of rows) {
        const index = row.from ? remaining.findIndex(option => option?.Id === row.from.Id) : -1;
        row.to = index < 0 ? undefined : remaining.splice(index, 1)[0];
      }
      for (const row of rows) if (!row.to) row.to = remaining.shift() ?? null;
    }
    return rows.map(row => {
      if (!row.to) return { ...row, type: 'flex' };
      return { ...row, type: !row.from ? 'open' : row.from.Id === row.to.Id ? 'keep' : 'wash' };
    }).filter(row => row.to || row.type === 'flex');
  }

  function optionPools(snapshot) {
    const sub = new Map();
    const main = new Map();
    const add = (target, option) => {
      if (!option) return;
      if (!target.has(option.GroupId)) target.set(option.GroupId, new Map());
      target.get(option.GroupId).set(option.Id, option);
    };
    for (const item of snapshot.gear) {
      for (const option of item.sub) add(sub, option);
      if (item.Level === 9) for (const option of item.main) add(main, option);
    }
    for (const template of snapshot.catalog ?? []) {
      for (const option of template.subSlots?.flat() ?? []) add(sub, option);
    }
    return { sub, main };
  }

  // 计算一次洗练所需的最高锁定条数（0锁 / 锁1洗2 / 锁2洗1）：锁得越多单次精炼水晶越贵且随机槽越少
  function washPlan(item, interchangeable = false, ctx = null) {
    if (!item || (!item.craft && !item.base)) return { locks: 0, startLocked: 0, washes: 0, needIds: [], lockedNames: [], label: '' };
    const before = item.base?.sub ?? [];
    const after = item.sub ?? [];
    const changes = subChanges(before, after, interchangeable);
    const washChanges = changes.filter(change => change.type === 'wash' || change.type === 'open');
    const washes = washChanges.length;
    if (washes === 0) return { locks: 0, startLocked: 0, washes: 0, needIds: [], lockedNames: [], label: '' };
    const usefulCheck = option => Boolean(option) && (!ctx?.member || isUsefulSub(ctx.member, ctx.settings, option));
    const keptUseful = changes.filter(change => change.type === 'keep' && usefulCheck(change.to));
    const usefulFinal = after.filter(usefulCheck).length;
    const startLocked = item.craft ? 0 : Math.min(2, keptUseful.length);
    const locks = item.base
      ? Math.min(2, Math.max(keptUseful.length, usefulFinal - 1))
      : Math.min(2, Math.max(0, usefulFinal - 1));
    const needIds = washChanges.map(change => change.to?.Id).filter(Boolean);
    const lockedNames = keptUseful.map(change => options[change.to.Id - 1]?.replace(/%$/, '') ?? change.to.stat);
    const label = locks >= 2 ? '锁2洗1（高耗）' : locks === 1 ? '锁1洗2' : '0锁重洗';
    return { locks, startLocked, washes, needIds, lockedNames, usefulFinal, label };
  }

  function washCost(item, interchangeable = false, ctx = null) {
    const subTarget = ctx?.settings?.subTarget === 3 ? 3 : 2;
    const isSupport = ctx?.member?.role === 'support';
    const plan = washPlan(item, interchangeable, ctx);
    if (plan.washes === 0) return 0;
    let cost = 0;
    // 若有客户端实机经济表，直接用精确马尔可夫链期望精炼水晶数换算为代价权重（自动区分 8 词条池 / 10 词条饰品池 / 0-1-2 锁阶梯）
    const expCrystals = ctx?.eco?.hasEconomy && Budget
      ? Budget.expectedRerollCrystals(ctx.eco, item, plan.needIds, plan.startLocked, item.subSlots)
      : null;
    if (Number.isFinite(expCrystals) && expCrystals > 0) {
      // 0 锁 / 锁 1 洗 2（约 180~650 水晶）代价低于单条主属性收益（~0.02+），确保 1 有效词条装备正常推荐锁 1 洗 2；
      // 2 词条模式下对锁 2 洗 1（1440~1800 水晶）保持强抑制，3 词条模式则按真实水晶比例放行
      const crystalFactor = plan.locks >= 2
        ? (subTarget === 2 ? .00012 : .000012)
        : .000015;
      cost = expCrystals * crystalFactor;
    } else {
      // 兼容旧版 1.3.0 / 1.3.1 快照的阶梯式兜底权重
      if (plan.locks === 0) cost = plan.washes * .003;
      else if (plan.locks === 1) cost = .008 + Math.max(0, plan.washes - 1) * .003;
      else cost = (subTarget === 2 ? .18 : .018) + Math.max(0, plan.washes - 1) * .005;
    }
    // 已有装备原本就是 3 条相同极品词条时加重保留保护
    if (item.base) {
      const completed = item.base.sub.filter(Boolean);
      if (completed.length === 3 && completed.every(option => option.Id === completed[0].Id)) cost += plan.washes * .025;
    }
    return isSupport ? cost * 1.4 : cost;
  }

  function investmentCost(item, ctx = null) {
    if (!item) return 0;
    const isSupport = ctx?.member?.role === 'support';
    if (item.craft) {
      const prob = item.craftOdds?.prob > 0 ? item.craftOdds.prob : .05;
      const craftBase = (isSupport ? .095 : .065) * Math.min(2, .05 / prob);
      return craftBase + washCost(item, true, ctx);
    }
    if (!item.base) return 0;
    const targetScore = refineScore(item.rank) ?? 0;
    const baseScore = refineScore(item.base.rank) ?? 0;
    let refineCost = 0;
    if (targetScore > baseScore) {
      if (ctx?.eco?.hasEconomy && Budget) {
        const rb = Budget.refineBudget(ctx.eco, { Grade: item.Grade ?? 4, RankGroupId: item.RankGroupId ?? 43 }, baseScore, targetScore);
        const expPowder = rb.expectedCosts.get('8:10')?.Count ?? 15000;
        refineCost = Math.min(.14, .012 * Math.log1p(expPowder / 15000) / Math.LN2) * (isSupport ? 1.6 : 1);
      } else {
        refineCost = isSupport ? .02 : .012;
      }
    }
    return washCost(item, true, ctx) + refineCost + (item.Level > item.base.Level ? .025 : 0) + (item.estimatedMain ? .02 : 0);
  }

  // 图鉴 catalog[].main 默认按 A/S/S（23分）采集，按精炼目标档位（如 B/B/S 18分）线性换算精确主词条值
  function scaleTemplateMain(template, targetScore) {
    const rawMain = template.main.flat();
    const delta = (Number(targetScore) || 18) - 23;
    if (delta === 0) return rawMain;
    return rawMain.map(option => {
      if (!option) return option;
      const step = wikiMainStep(template, option);
      if (!step) return option;
      const value = option.percent ? Math.round((option.value + step * delta) * 100) / 100 : Math.round(option.value + step * delta);
      return { ...option, value, raw: value / (option.percent ? 100 : 1) };
    });
  }

  function upgradeVariants(base, template, observed, refinePreset = { score: 18, rank: [2, 2, 4] }) {
    const variants = [base];
    const knownSubs = base.sub.slice(0, 3).map(option => option && observed.sub.get(option.GroupId));
    const pools = template?.subSlots ?? (knownSubs.length === 3 && knownSubs.every(pool => pool?.size) ? knownSubs.map(pool => [...pool.values()]) : null);
    const shapes = [];
    if (base.Level === 9 && pools?.length === 3 && pools.every(pool => pool.length)) {
      shapes.push({ ...base, base, blueprint: true, subSlots: pools, partialPool: !template });
    }
    const baseRefine = refineScore(base.rank) ?? 0;
    const targetScore = refinePreset?.score ?? 18;
    const targetRank = refinePreset?.rank ?? [2, 2, 4];
    if (template && (base.Level < template.MaxLevel || baseRefine < targetScore)) {
      const keepRank = baseRefine >= targetScore;
      const finalScore = keepRank ? baseRefine : targetScore;
      const finalRank = keepRank ? [...base.rank] : [...targetRank];
      shapes.push({ ...base, base, blueprint: true, main: scaleTemplateMain(template, finalScore), subSlots: template.subSlots, Level: template.MaxLevel, rank: finalRank });
    }
    for (const shape of shapes) {
      variants.push(shape);
      if (shape.Level !== 9 || base.PrivateUniqueCharId <= 0 || !base.main[1]) continue;
      const second = base.main[1];
      const score = wikiRefineScore(base.rank);
      const step = wikiMainStep(base, second);
      if (!score || !step) continue;
      for (const alternative of observed.main.get(second.GroupId)?.values() ?? []) {
        if (alternative.Id === second.Id) continue;
        const increment = wikiMainStep(base, alternative);
        if (!increment) continue;
        const value = alternative.percent ? alternative.baseValue + increment * score : Math.round(alternative.baseValue + increment * score);
        variants.push({ ...shape, main: [shape.main[0], { ...alternative, value, raw: value / (alternative.percent ? 100 : 1) }], estimatedMain: true });
      }
    }
    return variants;
  }

  function wikiMainStep(item, option) {
    const table = [
      [5.2, 6.3, 8.4, 10.5, 9, 10.8, 14.5, 18],
      [.6, .7, .94, 1.18, 1, 1.2, 1.6, 2],
      [.9, 1, 1.4, 1.7, 1.2, 1.4, 2, 2.5],
      [.58, .7, .94, 1.18, .84, 1, 1.34, 1.68],
      [.9, 1, 1.4, 1.7, 1.2, 1.4, 2, 2.5],
      [.58, .7, .94, 1.18, .84, 1, 1.34, 1.68],
      [.17, .21, .28, .35, .3, .36, .48, .6],
      [.17, .21, .28, .35, .3, .36, .48, .6],
      [.196, .236, .312, .394, .28, .336, .446, .56],
      [1.18, 1.4, 1.88, 2.36, 1.67, 2, 2.68, 3.36]
    ];
    return item.Grade >= 3 ? table[option.Id - 1]?.[(item.Grade - 3) * 4 + item.QualityType] : undefined;
  }

  function equipmentSteps(member, item, base, ctx = null) {
    const sub = subChanges(base?.sub ?? [], item.sub ?? []).map(change => ({
      ...change,
      useful: change.to && ctx ? isUsefulSub(member, ctx.settings, change.to) : true
    }));
    return {
      equip: Boolean(base && base.owner !== member.character.instance),
      upgrade: item.Level > (base?.Level ?? 0) ? item.Level : 0,
      refine: (refineScore(item.rank) ?? 0) > (refineScore(base?.rank) ?? 0) ? item.rank : null,
      main: item.main.flatMap((to, slot) => to && base?.main[slot] && base.main[slot].Id !== to.Id ? [{ slot, from: base.main[slot], to }] : []),
      sub
    };
  }

  function inventoryReview(snapshot, results, settings, others = []) {
    const assigned = new Map();
    for (const result of results) {
      for (const row of result.recommendations) if (row.upgradeBase) assigned.set(row.upgradeBase.instance, { status: row.type, character: result.member.character, row });
      for (const item of result.gear) if (item && !assigned.has(item.instance)) assigned.set(item.instance, { status: 'bridge', character: result.member.character });
    }
    const byTemplate = new Map();
    for (const item of snapshot.gear) {
      if (!byTemplate.has(item.Id)) byTemplate.set(item.Id, []);
      byTemplate.get(item.Id).push(item);
    }
    const limits = settings.limits ?? snapshot.limits ?? defaultLimits;
    settings = { ...settings, limits };
    const evaluateFor = (member, gear) => score(member, panel(member, gear, limits, settings.buffs, settings.critMode === 'wiki'), settings);
    const otherBaselines = others.map(entry => ({ ...entry, baseline: evaluateFor(entry.member, entry.gear) }));
    // 阵容外已穿戴该部位装备的角色里，换上这件能明显变强的人（按收益排序，最多 3 个）。
    const fansOf = item => {
      if (item.PrivateUniqueCharId > 0) return [];
      return otherBaselines.flatMap(entry => {
        if (entry.member.character.instance === item.owner || !entry.gear[item.SlotType]) return [];
        const loadout = [...entry.gear];
        loadout[item.SlotType] = item;
        const gain = evaluateFor(entry.member, loadout) - entry.baseline;
        return gain > .01 ? [{ character: entry.member.character, gain }] : [];
      }).sort((left, right) => right.gain - left.gain).slice(0, 3);
    };
    return snapshot.gear.map(item => {
      if (assigned.has(item.instance)) return { item, ...assigned.get(item.instance) };
      if (item.LockFlag || item.owner !== '0' || item.PrivateUniqueCharId > 0 || (item.PrivateUniqueCharId == null && legacyPrivate(item))) {
        return { item, status: 'reserve', reason: item.LockFlag ? '已锁定' : item.owner !== '0' ? '有穿戴者' : '角色专属', fans: fansOf(item) };
      }
      const alternatives = results.filter(result => result.gear[item.SlotType]);
      let best = null;
      for (const result of alternatives) {
        const loadout = [...result.gear];
        const evaluate = gear => evaluateFor(result.member, gear);
        const baseline = evaluate(loadout);
        loadout[item.SlotType] = item;
        const gain = evaluate(loadout) - baseline;
        if (!best || gain > best.gain) best = { gain, character: result.member.character };
      }
      const copies = byTemplate.get(item.Id);
      const betterCopies = copies.filter(copy => copy !== item && copy.Level >= item.Level && (refineScore(copy.rank) ?? 0) >= (refineScore(item.rank) ?? 0)
        && item.main.every((option, slot) => !option || copy.main[slot]?.Id === option.Id && copy.main[slot].value >= option.value)
        && subChanges(item.sub, copy.sub, true).filter(row => row.type === 'keep').length === item.sub.filter(Boolean).length);
      const enough = betterCopies.length >= 2 && betterCopies.some(copy => assigned.has(copy.instance) || copy.Level > item.Level || (refineScore(copy.rank) ?? 0) > (refineScore(item.rank) ?? 0));
      const fans = fansOf(item);
      if (enough && best && best.gain < -.01) return { item, status: 'shelve', reason: `有 ${betterCopies.length} 件同款不弱于此件`, ...best, fans };
      if (best && best.gain < -.035) return { item, status: 'low', reason: '逐人替换均使本队方案评分下降', ...best, fans };
      return { item, status: 'reserve', reason: '备用或适用于其他目标', ...best, fans };
    });
  }

  function potentials(snapshot, member, baseline, settings) {
    const { character, scenario } = member;
    const outfits = snapshot.costumes.filter(outfit => outfit.UseUniqueCharId === character.UniqueCharId && outfit.treeActive);
    const changes = new Map((character.marginal ?? []).map(row => [`${row.costume}:${row.node}`, row]));
    return outfits.flatMap(outfit => {
      const byId = new Map(outfit.nodes.map(node => [node.Id, node]));
      function prerequisites(node, seen = new Set()) {
        for (const id of node.definition.ConditionNodeId ?? []) {
          if (seen.has(id)) continue;
          const parent = byId.get(id);
          if (parent && !parent.unlocked) { seen.add(id); prerequisites(parent, seen); }
        }
        return [...seen].sort((left, right) => left - right);
      }
      return outfit.nodes.filter(node => !node.unlocked || node.disabled).flatMap(node => {
        const change = changes.get(`${outfit.Id}:${node.Id}`);
        if (!nodeTypes.includes(node.type) && outfit.Id === (member.skillOutfit ?? scenario.target)) {
          return [{ outfit, node, prerequisites: prerequisites(node), gain: null }];
        }
        if (!change || (node.type === nodeTypes[0] && outfit.Id !== scenario.target)) return [];
        const delta = keys.map(key => change.delta[key]);
        const predicted = baseline.map((value, index) => value + delta[index]);
        const gain = score(member, predicted, settings) - score(member, baseline, settings);
        return gain > 1e-8 ? [{ outfit, node, prerequisites: prerequisites(node), gain, delta }] : [];
      });
    }).sort((left, right) => (right.gain ?? Infinity) - (left.gain ?? Infinity));
  }

  function validate(snapshot) {
    if (snapshot?.schema !== 3 || !['1.2.0', '1.3.0', '1.3.1', '1.3.2', '1.3.3', '1.3.4', '1.3.5'].includes(snapshot.generator)) throw Error('请选择采集器 1.2.0～1.3.5 生成的 schema 3 JSON');
    for (const [list, count] of [['characters', 'characterCount'], ['gear', 'gearCount'], ['costumes', 'costumeCount']]) {
      if (!Array.isArray(snapshot[list]) || snapshot[list].length !== snapshot[count]) throw Error(`快照条数不符（${list}）`);
      const instances = snapshot[list].map(row => row?.instance);
      if (instances.some(instance => typeof instance !== 'string' || !/^[1-9]\d*$/.test(instance)) || new Set(instances).size !== instances.length) {
        throw Error(`快照实例缺失或重复（${list}）`);
      }
    }
    const validPanel = stats => keys.every(key => Number.isFinite(stats?.[key]));
    const validOptions = options => Array.isArray(options) && options.every(option => !option || (Number.isFinite(option.value) && (option.raw == null || Number.isFinite(option.raw))));
    for (const character of snapshot.characters) {
      const validScenario = scenario => validPanel(scenario.stats) && (!scenario.components || keys.every(key => {
        const part = scenario.components[key];
        return part && [part.baseValue, part.flat, part.ratio].every(Number.isFinite);
      }));
      if (!validPanel(character.stats) || !Array.isArray(character.scenarios) || !character.scenarios.every(validScenario)) throw Error(`角色面板或换绑场景无效（${character.name}）`);
    }
    for (const item of snapshot.gear) {
      if (!validOptions(item.main) || !validOptions(item.sub) || !validOptions([item.exclusive])) throw Error(`装备词条无效（${item.name}）`);
    }
    if (snapshot.limits && (![snapshot.limits.critCap, snapshot.limits.critConversion, snapshot.limits.attackCap].every(Number.isFinite) || snapshot.limits.critCap <= 0)) throw Error('面板上限参数无效');
    return snapshot;
  }
  const api = { keys, labels, slots, options, panel, plan, goalIndex, validate, refineScore, rankText, wikiRatio, outputMetric, inventoryReview, subChanges, universalOption, defenseIndexOf, defenseTargetsOf, isUsefulSub, washPlan };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Gear = api;
})(globalThis);
