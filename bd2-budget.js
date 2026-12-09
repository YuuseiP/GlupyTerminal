(function (root) {
  'use strict';

  const RESOURCE_ORDER = new Map([
    ['8:17', 1],   // 精炼水晶
    ['8:10', 2],   // 精炼粉末
    ['4:0', 3],    // 金币
    ['8:603', 4],  // 远古水晶
    ['8:16', 5],   // 精炼石
    ['8:224', 6],  // 无烟煤
    ['8:521', 7],  // 强化胶合板
    ['8:223', 8],  // 白金块
  ]);

  const REFINE_PRESETS = [
    { score: 15, rank: [2, 2, 3], label: 'B/B/A · 15分（过渡）' },
    { score: 16, rank: [2, 4, 2], label: 'B/S/B · 16分' },
    { score: 17, rank: [1, 2, 4], label: 'C/B/S · 17分' },
    { score: 18, rank: [2, 2, 4], label: 'B/B/S · 18分（实用）' },
    { score: 19, rank: [3, 2, 4], label: 'A/B/S · 19分（进阶）' },
    { score: 20, rank: [2, 3, 4], label: 'B/A/S · 20分（极限）' },
    { score: 21, rank: [3, 3, 4], label: 'A/A/S · 21分' },
    { score: 22, rank: [2, 4, 4], label: 'B/S/S · 22分' },
    { score: 23, rank: [3, 4, 4], label: 'A/S/S · 23分（顶配）' },
    { score: 24, rank: [4, 4, 4], label: 'S/S/S · 24分（满分）' }
  ];

  function refinePresetFor(targetScore) {
    const score = Number(targetScore) || 18;
    return REFINE_PRESETS.find(p => p.score === score) || REFINE_PRESETS.find(p => p.score === 18);
  }

  function refineScoreOf(rank) {
    return rank?.length === 3 && rank.every(v => v >= 1 && v <= 4)
      ? rank[0] + rank[1] * 2 + rank[2] * 3
      : 0;
  }

  // 固定种子的确定性伪随机数生成器（Mulberry32），保证相同输入下 P50/P90 结果可复现
  function createRng(seed = 0x517cc1b7) {
    let state = seed >>> 0;
    return function next() {
      state = (state + 0x6d2b79f5) >>> 0;
      let t = Math.imul(state ^ (state >>> 15), 1 | state);
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }

  // 从几何分布 Geom(p) 采样一次（至少 1 次）
  function sampleGeom(p, rng) {
    if (p >= 1) return 1;
    if (p <= 0) return Infinity;
    const u = Math.max(1e-12, 1 - rng());
    return Math.max(1, Math.ceil(Math.log(u) / Math.log(1 - p)));
  }

  function geomQuantile(p, q) {
    if (p >= 1) return 1;
    if (p <= 0) return Infinity;
    if (p >= q) return 1;
    return Math.max(1, Math.ceil(Math.log(1 - q) / Math.log(1 - p)));
  }

  function sortedQuantile(sorted, q) {
    if (!sorted.length) return 0;
    const idx = Math.min(sorted.length - 1, Math.max(0, Math.ceil(sorted.length * q) - 1));
    return sorted[idx];
  }

  function costKey(c) {
    return `${c.Type}:${c.Id}`;
  }

  function addCostMap(map, costs, mult = 1) {
    if (!costs || !mult) return;
    for (const c of costs) {
      if (!c || !(c.Count > 0)) continue;
      const key = costKey(c);
      const prev = map.get(key);
      if (prev) prev.Count += c.Count * mult;
      else map.set(key, { key, Type: c.Type, Id: c.Id, name: c.name || `道具 ${key}`, Count: c.Count * mult });
    }
  }

  function buildEconomy(snapshot) {
    const eco = snapshot?.economy;
    const growthByGroup = new Map();
    const gradeById = new Map();
    const ranksByGroup = new Map();
    const rerollById = new Map();
    const optionPools = eco?.optionPools ?? {};
    const templateById = new Map();
    const stock = new Map();

    for (const row of snapshot?.catalog ?? []) templateById.set(row.Id, row);
    for (const entry of snapshot?.resources?.stacks ?? []) {
      const key = `${entry.Type}:${entry.Id}`;
      const prev = stock.get(key) ?? { Type: entry.Type, Id: entry.Id, name: entry.name || '', Count: 0 };
      prev.Count += entry.Count;
      stock.set(key, prev);
    }
    const balances = snapshot?.resources?.balances ?? {};

    if (eco) {
      for (const row of eco.growth ?? []) {
        if (!growthByGroup.has(row.GroupId)) growthByGroup.set(row.GroupId, new Map());
        growthByGroup.get(row.GroupId).set(row.Id, row);
      }
      for (const row of eco.grades ?? []) gradeById.set(row.Id, row);
      for (const row of eco.ranks ?? []) {
        if (!ranksByGroup.has(row.GroupId)) ranksByGroup.set(row.GroupId, []);
        ranksByGroup.get(row.GroupId).push(row);
      }
      for (const list of ranksByGroup.values()) list.sort((a, b) => a.Id - b.Id);
      for (const row of eco.reroll ?? []) rerollById.set(row.Id, row);
    }

    const rankCdfCache = new Map();
    function rankScoreProb(rankGroupId) {
      if (rankCdfCache.has(rankGroupId)) return rankCdfCache.get(rankGroupId);
      const slots = ranksByGroup.get(rankGroupId);
      if (!slots || slots.length < 3) return null;
      const dist = new Map();
      for (let i = 0; i < slots[0].ratios.length; i++) {
        for (let j = 0; j < slots[1].ratios.length; j++) {
          for (let k = 0; k < slots[2].ratios.length; k++) {
            const p = slots[0].ratios[i] * slots[1].ratios[j] * slots[2].ratios[k];
            if (p <= 0) continue;
            const score = slots[0].values[i] + slots[1].values[j] + slots[2].values[k];
            dist.set(score, (dist.get(score) || 0) + p);
          }
        }
      }
      const cdf = new Map();
      for (let t = 6; t <= 24; t++) {
        let sum = 0;
        for (const [sc, pr] of dist.entries()) if (sc >= t) sum += pr;
        cdf.set(t, sum);
      }
      const result = { dist, cdf, slots };
      rankCdfCache.set(rankGroupId, result);
      return result;
    }

    function getStock(type, id) {
      if (type === 4 && id === 0) return balances['金币'] ?? 0;
      return stock.get(`${type}:${id}`)?.Count ?? 0;
    }

    function itemName(type, id, fallback = '') {
      if (type === 4 && id === 0) return '金币';
      return stock.get(`${type}:${id}`)?.name || fallback || `道具 ${type}:${id}`;
    }

    return {
      hasEconomy: Boolean(eco && (eco.growth?.length || eco.ranks?.length || eco.reroll?.length)),
      growthByGroup,
      gradeById,
      ranksByGroup,
      rerollById,
      optionPools,
      templateById,
      rerollDefault: eco?.rerollDefault ?? null,
      mileage: eco?.mileage ?? [],
      balances,
      stock,
      rankScoreProb,
      getStock,
      itemName
    };
  }

  // 客户端 IL 实机验证公式：count[i] = baseCount[i] + (lockCounts[i] > 0 && locks > 0 ? lockCounts[i] * locks : 0)
  function rerollClickCosts(eco, rerollId, locks = 0) {
    const row = eco?.rerollById?.get(rerollId);
    if (!row) return [];
    const lc = row.lockCounts ?? [];
    const nLocks = Math.max(0, Math.min(2, locks | 0));
    return (row.costs ?? []).map((c, idx) => {
      const add = (lc[idx] > 0 && nLocks > 0) ? lc[idx] * nLocks : 0;
      return { Type: c.Type, Id: c.Id, name: c.name || eco.itemName(c.Type, c.Id), Count: c.Count + add };
    });
  }

  function resolveMeta(eco, item, base) {
    const src = base || item || {};
    const tpl = eco.templateById.get(src.Id ?? item?.Id);
    return {
      Grade: src.Grade ?? tpl?.Grade ?? 4,
      QualityType: src.QualityType ?? tpl?.QualityType ?? 3,
      GrowthGroupId: src.GrowthGroupId ?? tpl?.GrowthGroupId ?? (src.Grade === 4 ? 43 : 0),
      RankGroupId: src.RankGroupId ?? tpl?.RankGroupId ?? (src.Grade === 4 ? 43 : 0),
      OptionRerollId: src.OptionRerollId ?? tpl?.OptionRerollId ?? (src.Grade === 4 ? 404 : 0),
      subOptionGroupIds: src.subOptionGroupIds ?? tpl?.subOptionGroupIds ?? [],
      template: tpl
    };
  }

  // 1. 装备强化：fromLv -> toLv（每级独立几何分布）
  function upgradeBudget(eco, meta, fromLv, toLv) {
    const from = Math.max(0, fromLv | 0);
    const to = Math.max(from, toLv | 0);
    if (!eco.hasEconomy || to <= from) {
      return { needed: false, expectedClicks: 0, p50Clicks: 0, p90Clicks: 0, expectedCosts: new Map(), steps: [], sample: () => [] };
    }
    const group = eco.growthByGroup.get(meta.GrowthGroupId);
    if (!group) {
      return { needed: false, expectedClicks: 0, p50Clicks: 0, p90Clicks: 0, expectedCosts: new Map(), steps: [], sample: () => [] };
    }
    const steps = [];
    const expectedCosts = new Map();
    let expectedClicks = 0;
    for (let lv = from; lv < to; lv++) {
      const row = group.get(lv);
      if (!row || !(row.ratio > 0)) continue;
      const p = Math.min(1, Math.max(1e-9, row.ratio));
      const eClicks = 1 / p;
      expectedClicks += eClicks;
      addCostMap(expectedCosts, row.costs, eClicks);
      steps.push({ from: lv, to: lv + 1, prob: p, expectedClicks: eClicks, costs: row.costs });
    }
    if (!steps.length) {
      return { needed: false, expectedClicks: 0, p50Clicks: 0, p90Clicks: 0, expectedCosts: new Map(), steps: [], sample: () => [] };
    }
    const sample = rng => {
      const out = [];
      for (const st of steps) {
        const clicks = sampleGeom(st.prob, rng);
        for (const c of st.costs) out.push({ Type: c.Type, Id: c.Id, name: c.name, Count: c.Count * clicks });
      }
      return out;
    };
    // 快速单件 P50/P90 估算（确定性 400 次采样）
    const rng = createRng(0x12345 + meta.GrowthGroupId * 97 + from * 13 + to);
    const clickSamples = [];
    for (let t = 0; t < 400; t++) {
      let c = 0;
      for (const st of steps) c += sampleGeom(st.prob, rng);
      clickSamples.push(c);
    }
    clickSamples.sort((a, b) => a - b);
    const p50Clicks = sortedQuantile(clickSamples, 0.5);
    const p90Clicks = sortedQuantile(clickSamples, 0.9);
    const p50Ratio = expectedClicks > 0 ? p50Clicks / expectedClicks : 1;
    const p90Ratio = expectedClicks > 0 ? p90Clicks / expectedClicks : 1;
    const p50Costs = new Map();
    const p90Costs = new Map();
    for (const [k, v] of expectedCosts.entries()) {
      p50Costs.set(k, { ...v, Count: v.Count * p50Ratio });
      p90Costs.set(k, { ...v, Count: v.Count * p90Ratio });
    }
    return { needed: true, from, to, expectedClicks, p50Clicks, p90Clicks, expectedCosts, p50Costs, p90Costs, steps, sample };
  }

  // 2. 装备精炼：从 currentScore 精炼到 >= targetScore（4x4x4 全组合精确概率 + 几何分布）
  function refineBudget(eco, meta, currentScore, targetScore) {
    const cur = Number(currentScore) || 0;
    const tgt = Number(targetScore) || 18;
    if (!eco.hasEconomy || cur >= tgt) {
      return { needed: false, prob: 1, targetScore: tgt, expectedClicks: 0, p50Clicks: 0, p90Clicks: 0, perClickCosts: [], expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    const grade = eco.gradeById.get(meta.Grade);
    const dist = eco.rankScoreProb(meta.RankGroupId);
    if (!grade || !dist) {
      return { needed: false, prob: 0, targetScore: tgt, expectedClicks: 0, p50Clicks: 0, p90Clicks: 0, perClickCosts: [], expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    const prob = dist.cdf.get(tgt) ?? 0;
    const perClickCosts = grade.smeltCosts ?? [];
    if (!(prob > 0)) {
      return { needed: true, prob: 0, targetScore: tgt, expectedClicks: Infinity, p50Clicks: Infinity, p90Clicks: Infinity, perClickCosts, expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    const expectedClicks = 1 / prob;
    const p50Clicks = geomQuantile(prob, 0.5);
    const p90Clicks = geomQuantile(prob, 0.9);
    const expectedCosts = new Map();
    const p50Costs = new Map();
    const p90Costs = new Map();
    addCostMap(expectedCosts, perClickCosts, expectedClicks);
    addCostMap(p50Costs, perClickCosts, p50Clicks);
    addCostMap(p90Costs, perClickCosts, p90Clicks);
    const sample = rng => {
      const clicks = sampleGeom(prob, rng);
      return perClickCosts.map(c => ({ Type: c.Type, Id: c.Id, name: c.name, Count: c.Count * clicks }));
    };
    return { needed: true, prob, targetScore: tgt, expectedClicks, p50Clicks, p90Clicks, perClickCosts, expectedCosts, p50Costs, p90Costs, sample };
  }

  // 3. 副词条洗练：基于实机 optionPools 权重 + 实机 0/1/2 锁阶梯消耗的精确吸收马尔可夫链
  // 将目标剩余需求 multiset 编码为排序后的 Id 数组 key，最多 2^3 = 8 个状态，毫秒级精确解
  function solveRerollMarkov(eco, rerollId, slotPools, startNeedIds, startLocked) {
    const needInit = [...startNeedIds].sort((a, b) => a - b);
    const targetCount = startLocked + needInit.length;
    if (!needInit.length) {
      return {
        needed: false, startLocked, targetCount, maxLocks: startLocked,
        expectedClicks: 0, clicksByLock: [0, 0, 0], expectedCosts: new Map(),
        p50Clicks: 0, p90Clicks: 0, p50Costs: new Map(), p90Costs: new Map(),
        clickCostsByLock: [rerollClickCosts(eco, rerollId, 0), rerollClickCosts(eco, rerollId, 1), rerollClickCosts(eco, rerollId, 2)],
        poolSizes: slotPools.map(p => p.length),
        sample: () => []
      };
    }

    const clickCostsByLock = [0, 1, 2].map(l => rerollClickCosts(eco, rerollId, l));
    // 假设 3 个槽同池（实际 49 个已用池全部同池；若未来不同池则取第 0 槽或平均概率）
    const pool = slotPools[0] || [];
    const totalWeight = pool.reduce((s, o) => s + (o.weight > 0 ? o.weight : 0), 0);
    if (!pool.length || !(totalWeight > 0)) {
      return {
        needed: false, startLocked, targetCount, maxLocks: startLocked,
        expectedClicks: 0, clicksByLock: [0, 0, 0], expectedCosts: new Map(),
        p50Clicks: 0, p90Clicks: 0, p50Costs: new Map(), p90Costs: new Map(),
        clickCostsByLock, poolSizes: slotPools.map(p => p.length), sample: () => []
      };
    }

    const probOfId = id => {
      const row = pool.find(o => o.Id === id);
      return row && row.weight > 0 ? row.weight / totalWeight : 0;
    };

    // 状态 key -> { need: number[], locks: number, unlocked: number, transitions: Map<nextKey, prob> }
    const memo = new Map();
    const keyOf = arr => arr.join(',');

    function buildState(need) {
      const k = keyOf(need);
      if (memo.has(k)) return memo.get(k);
      const locks = targetCount - need.length;
      const unlocked = Math.max(1, 3 - locks);
      const distinct = [...new Set(need)];
      const probs = distinct.map(probOfId);
      const sumP = probs.reduce((a, b) => a + b, 0);
      const missP = Math.max(0, 1 - sumP);
      // 枚举 unlocked 个独立槽各自命中 distinct[0..m-1] 或 miss 的所有结果（最多 4^3 = 64 种）
      const outcomes = [...distinct.map((id, i) => ({ id, p: probs[i] })), { id: 0, p: missP }].filter(o => o.p > 0);
      const trans = new Map();

      function dfs(slotIdx, accP, rolled) {
        if (slotIdx === unlocked) {
          // 贪心匹配：每命中一个 need 中的词条就扣除一个
          const rem = [...need];
          for (const id of rolled) {
            if (!id) continue;
            const pos = rem.indexOf(id);
            if (pos >= 0) rem.splice(pos, 1);
          }
          const nk = keyOf(rem);
          trans.set(nk, (trans.get(nk) || 0) + accP);
          return;
        }
        for (const o of outcomes) {
          rolled.push(o.id);
          dfs(slotIdx + 1, accP * o.p, rolled);
          rolled.pop();
        }
      }
      dfs(0, 1, []);

      const st = { key: k, need, locks: Math.min(2, locks), unlocked, trans, selfProb: trans.get(k) || 0 };
      memo.set(k, st);
      for (const nk of trans.keys()) {
        if (nk && nk !== k && !memo.has(nk)) {
          buildState(nk.split(',').map(Number));
        }
      }
      return st;
    }

    const rootState = buildState(needInit);
    // 状态转移是严格 DAG（need.length 单调递减，只含自环），自底向上精确求解 E[clicksByLock]！
    const solved = new Map();
    solved.set('', { clicksByLock: [0, 0, 0] });

    function solveDP(k) {
      if (solved.has(k)) return solved.get(k);
      const st = memo.get(k);
      const leaveProb = 1 - st.selfProb;
      if (!(leaveProb > 1e-12)) {
        const inf = { clicksByLock: [Infinity, Infinity, Infinity] };
        solved.set(k, inf);
        return inf;
      }
      const res = [0, 0, 0];
      res[st.locks] += 1 / leaveProb;
      for (const [nk, p] of st.trans.entries()) {
        if (nk === k) continue;
        const sub = solveDP(nk);
        const condP = p / leaveProb;
        for (let l = 0; l < 3; l++) res[l] += condP * sub.clicksByLock[l];
      }
      const entry = { clicksByLock: res };
      solved.set(k, entry);
      return entry;
    }

    const ans = solveDP(rootState.key);
    const clicksByLock = ans.clicksByLock;
    const expectedClicks = clicksByLock[0] + clicksByLock[1] + clicksByLock[2];
    const expectedCosts = new Map();
    for (let l = 0; l < 3; l++) {
      if (clicksByLock[l] > 0) addCostMap(expectedCosts, clickCostsByLock[l], clicksByLock[l]);
    }

    // 预构建用于快速采样的离开转移 CDF
    const transList = new Map();
    for (const [k, st] of memo.entries()) {
      const leaveProb = 1 - st.selfProb;
      const edges = [];
      let acc = 0;
      for (const [nk, p] of st.trans.entries()) {
        if (nk === k) continue;
        acc += p / leaveProb;
        edges.push({ next: nk, cdf: acc });
      }
      if (edges.length) edges[edges.length - 1].cdf = 1;
      transList.set(k, { locks: st.locks, leaveProb, edges });
    }

    const sampleClicksByLock = rng => {
      const counts = [0, 0, 0];
      let cur = rootState.key;
      let guard = 0;
      while (cur && guard++ < 16) {
        const info = transList.get(cur);
        if (!info || !(info.leaveProb > 1e-12)) break;
        counts[info.locks] += sampleGeom(info.leaveProb, rng);
        const u = rng();
        let next = '';
        for (const e of info.edges) {
          if (u <= e.cdf) { next = e.next; break; }
        }
        cur = next;
      }
      return counts;
    };

    const sample = rng => {
      const counts = sampleClicksByLock(rng);
      const out = [];
      for (let l = 0; l < 3; l++) {
        if (!counts[l]) continue;
        for (const c of clickCostsByLock[l]) out.push({ Type: c.Type, Id: c.Id, name: c.name, Count: c.Count * counts[l] });
      }
      return out;
    };

    // 单件确定性 P50 / P90（400 次）
    const rng = createRng(0x9e3779b9 ^ (rerollId * 131) ^ (startLocked * 17) ^ needInit.reduce((a, b) => a * 31 + b, 7));
    const crystalKey = '8:17';
    const hasCrystal = expectedCosts.has(crystalKey);
    const primaryKey = hasCrystal ? crystalKey : (expectedCosts.keys().next().value || '4:0');
    const trialList = [];
    for (let t = 0; t < 400; t++) {
      const counts = sampleClicksByLock(rng);
      const totalClicks = counts[0] + counts[1] + counts[2];
      let primaryVal = 0;
      for (let l = 0; l < 3; l++) {
        if (!counts[l]) continue;
        for (const c of clickCostsByLock[l]) if (costKey(c) === primaryKey) primaryVal += c.Count * counts[l];
      }
      trialList.push({ totalClicks, primaryVal, counts });
    }
    trialList.sort((a, b) => a.primaryVal - b.primaryVal || a.totalClicks - b.totalClicks);
    const p50Entry = sortedQuantile(trialList, 0.5);
    const p90Entry = sortedQuantile(trialList, 0.9);
    const p50Costs = new Map();
    const p90Costs = new Map();
    for (let l = 0; l < 3; l++) {
      if (p50Entry.counts[l]) addCostMap(p50Costs, clickCostsByLock[l], p50Entry.counts[l]);
      if (p90Entry.counts[l]) addCostMap(p90Costs, clickCostsByLock[l], p90Entry.counts[l]);
    }
    const maxLocks = Math.min(2, Math.max(startLocked, targetCount - 1));
    const probFirstStep = 1 - rootState.selfProb;
    return {
      needed: true,
      startLocked,
      targetCount,
      maxLocks,
      probFirstStep,
      expectedClicks,
      clicksByLock,
      p50Clicks: p50Entry.totalClicks,
      p90Clicks: p90Entry.totalClicks,
      clickCostsByLock,
      expectedCosts,
      p50Costs,
      p90Costs,
      poolSizes: slotPools.map(p => p.length),
      sample
    };
  }

  function resolveSubPools(eco, meta, item) {
    if (meta.subOptionGroupIds?.length) {
      const pools = meta.subOptionGroupIds.map(gid => eco.optionPools[String(gid)] || []);
      if (pools.every(p => p.length > 0)) return pools;
    }
    if (item?.subSlots?.length && item.subSlots.every(p => p.length > 0)) {
      return item.subSlots.map(p => p.map(o => ({ Id: o.Id, stat: o.stat, weight: o.weight > 0 ? o.weight : 100 })));
    }
    const tpl = meta.template;
    if (tpl?.subSlots?.length && tpl.subSlots.every(p => p.length > 0)) {
      return tpl.subSlots.map(p => p.map(o => ({ Id: o.Id, stat: o.stat, weight: o.weight > 0 ? o.weight : 100 })));
    }
    return [];
  }

  function rerollBudget(eco, meta, item, steps, lockInfo) {
    if (!eco.hasEconomy) {
      return { needed: false, expectedClicks: 0, clicksByLock: [0, 0, 0], expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    const subSteps = steps?.sub ?? [];
    const washSteps = subSteps.filter(c => c.type === 'wash' || c.type === 'open');
    if (!washSteps.length) {
      return { needed: false, expectedClicks: 0, clicksByLock: [0, 0, 0], expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    const slotPools = resolveSubPools(eco, meta, item);
    if (!slotPools.length) {
      return { needed: false, expectedClicks: 0, clicksByLock: [0, 0, 0], expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    // kept 有效词条数决定起始锁定数；如果一件已有装备保留了 1 条有效词条且要洗第 2 条，起始就是 1 锁
    const keptUseful = subSteps.filter(c => c.type === 'keep' && c.useful !== false).length;
    const startLocked = item.craft ? 0 : Math.min(2, keptUseful);
    // 需要洗出的目标词条 Id 列表
    const needIds = washSteps.map(c => c.to?.Id).filter(Boolean);
    return solveRerollMarkov(eco, meta.OptionRerollId, slotPools, needIds, startLocked);
  }

  // 4. 专武主词条变更估算（使用 optionPools[main.GroupId] 权重 + 0 锁洗练费用）
  function mainRerollBudget(eco, meta, mainSteps) {
    if (!eco.hasEconomy || !mainSteps?.length) {
      return { needed: false, expectedClicks: 0, expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    const clickCosts = rerollClickCosts(eco, meta.OptionRerollId, 0);
    const expectedCosts = new Map();
    const p50Costs = new Map();
    const p90Costs = new Map();
    let expectedClicks = 0;
    const probs = [];
    for (const ch of mainSteps) {
      const gid = ch.from?.GroupId ?? ch.to?.GroupId;
      const pool = eco.optionPools[String(gid)] || [];
      const total = pool.reduce((s, o) => s + (o.weight > 0 ? o.weight : 0), 0);
      const row = pool.find(o => o.Id === ch.to?.Id);
      const p = total > 0 && row?.weight > 0 ? row.weight / total : 0.25;
      probs.push(p);
      const e = 1 / p;
      expectedClicks += e;
      addCostMap(expectedCosts, clickCosts, e);
      addCostMap(p50Costs, clickCosts, geomQuantile(p, 0.5));
      addCostMap(p90Costs, clickCosts, geomQuantile(p, 0.9));
    }
    const sample = rng => {
      let clicks = 0;
      for (const p of probs) clicks += sampleGeom(p, rng);
      return clickCosts.map(c => ({ Type: c.Type, Id: c.Id, name: c.name, Count: c.Count * clicks }));
    };
    return { needed: true, expectedClicks, expectedCosts, p50Costs, p90Costs, sample };
  }

  // 5. 装备制作：基于 RewardGroupTable 传说出率（UR4 为 5%，期望 20 次）
  function craftBudget(eco, meta, item) {
    if (!item?.craft) {
      return { needed: false, prob: 1, expectedClicks: 0, p50Clicks: 0, p90Clicks: 0, perCraftCosts: [], expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    const tpl = meta.template || item;
    const perCraftCosts = tpl?.costs ?? [];
    const prob = tpl?.craftOdds?.prob > 0 ? tpl.craftOdds.prob : (eco.hasEconomy ? 0.05 : 0);
    if (!(prob > 0) || !perCraftCosts.length) {
      return { needed: true, prob: 0, expectedClicks: 1, p50Clicks: 1, p90Clicks: 1, perCraftCosts, expectedCosts: new Map(), p50Costs: new Map(), p90Costs: new Map(), sample: () => [] };
    }
    const expectedClicks = 1 / prob;
    const p50Clicks = geomQuantile(prob, 0.5);
    const p90Clicks = geomQuantile(prob, 0.9);
    const expectedCosts = new Map();
    const p50Costs = new Map();
    const p90Costs = new Map();
    addCostMap(expectedCosts, perCraftCosts, expectedClicks);
    addCostMap(p50Costs, perCraftCosts, p50Clicks);
    addCostMap(p90Costs, perCraftCosts, p90Clicks);
    const sample = rng => {
      const clicks = sampleGeom(prob, rng);
      return perCraftCosts.map(c => ({ Type: c.Type, Id: c.Id, name: c.name, Count: c.Count * clicks }));
    };
    return { needed: true, prob, expectedClicks, p50Clicks, p90Clicks, perCraftCosts, expectedCosts, p50Costs, p90Costs, sample };
  }

  // 汇总单件推荐装备的全部培养消耗（制作 + 强化 + 精炼 + 改主词条 + 洗副词条）
  function itemBudget(eco, rec, settings = {}) {
    if (!eco?.hasEconomy || !rec?.item || !['craft', 'invest'].includes(rec.type)) {
      return {
        hasEconomy: Boolean(eco?.hasEconomy),
        needed: false,
        craft: null, upgrade: null, refine: null, mainReroll: null, reroll: null,
        expectedCosts: [],
        summary: { gold: 0, powder: 0, crystal: 0, ancientCrystal: 0 },
        sample: () => []
      };
    }
    const item = rec.item;
    const base = rec.upgradeBase;
    const steps = rec.steps ?? {};
    const meta = resolveMeta(eco, item, base);
    const targetRefineScore = refineScoreOf(steps.refine || item.rank) || Number(settings.refineTarget) || 18;
    const currentRefineScore = item.craft ? 0 : refineScoreOf(base?.rank);

    const craft = craftBudget(eco, meta, item);
    const upgrade = upgradeBudget(eco, meta, item.craft ? 0 : (base?.Level ?? 0), steps.upgrade || (item.craft ? item.Level : (base?.Level ?? 0)));
    const refine = refineBudget(eco, meta, currentRefineScore, steps.refine ? targetRefineScore : currentRefineScore);
    const mainReroll = mainRerollBudget(eco, meta, steps.main);
    const reroll = rerollBudget(eco, meta, item, steps, rec.lockInfo);

    const totalExp = new Map();
    const totalP50 = new Map();
    const totalP90 = new Map();
    for (const part of [craft, upgrade, refine, mainReroll, reroll]) {
      if (!part?.needed) continue;
      for (const v of part.expectedCosts.values()) addCostMap(totalExp, [v], 1);
      for (const v of (part.p50Costs || part.expectedCosts).values()) addCostMap(totalP50, [v], 1);
      for (const v of (part.p90Costs || part.expectedCosts).values()) addCostMap(totalP90, [v], 1);
    }

    const expectedCosts = [...totalExp.values()].map(v => ({
      key: v.key,
      Type: v.Type,
      Id: v.Id,
      name: v.name || eco.itemName(v.Type, v.Id),
      expected: v.Count,
      p50: totalP50.get(v.key)?.Count ?? v.Count,
      p90: totalP90.get(v.key)?.Count ?? v.Count,
      stock: eco.getStock(v.Type, v.Id)
    })).sort((a, b) => (RESOURCE_ORDER.get(a.key) ?? 99) - (RESOURCE_ORDER.get(b.key) ?? 99) || b.expected - a.expected);

    const byKey = k => totalExp.get(k)?.Count ?? 0;
    const sample = rng => {
      const out = [];
      for (const part of [craft, upgrade, refine, mainReroll, reroll]) {
        if (!part?.needed) continue;
        const rows = part.sample(rng);
        for (const r of rows) out.push(r);
      }
      return out;
    };

    return {
      hasEconomy: true,
      needed: expectedCosts.length > 0,
      meta,
      craft,
      upgrade,
      refine,
      mainReroll,
      reroll,
      expectedCosts,
      summary: {
        gold: byKey('4:0'),
        powder: byKey('8:10'),
        crystal: byKey('8:17'),
        ancientCrystal: byKey('8:603')
      },
      sample
    };
  }

  // 全队 / 当前筛选待办的组合预算：解析期望 + 固定种子蒙特卡洛（精确组合 P50/P90 与库存达成概率）
  function aggregateBudget(eco, budgets, trials = 2000) {
    const active = (budgets ?? []).filter(b => b && b.needed);
    if (!eco?.hasEconomy) {
      return { hasEconomy: false, itemCount: 0, trials: 0, resources: [], allPassProb: 1 };
    }
    if (!active.length) {
      return { hasEconomy: true, itemCount: 0, trials: 0, resources: [], allPassProb: 1 };
    }

    const expectedMap = new Map();
    for (const b of active) {
      for (const r of b.expectedCosts) {
        const prev = expectedMap.get(r.key);
        if (prev) prev.expected += r.expected;
        else expectedMap.set(r.key, { key: r.key, Type: r.Type, Id: r.Id, name: r.name, expected: r.expected, stock: eco.getStock(r.Type, r.Id) });
      }
    }

    const keys = [...expectedMap.keys()];
    const samplesByKey = new Map(keys.map(k => [k, new Float64Array(trials)]));
    const rng = createRng(0x517cc1b7 ^ (active.length * 2654435761));
    let allPassCount = 0;

    for (let t = 0; t < trials; t++) {
      const totals = new Map();
      for (const b of active) {
        const drawn = b.sample(rng);
        for (const c of drawn) {
          const k = costKey(c);
          totals.set(k, (totals.get(k) || 0) + c.Count);
        }
      }
      let allOk = true;
      for (const k of keys) {
        const val = totals.get(k) || 0;
        samplesByKey.get(k)[t] = val;
        if (val > expectedMap.get(k).stock) allOk = false;
      }
      if (allOk) allPassCount++;
    }

    const resources = keys.map(k => {
      const info = expectedMap.get(k);
      const arr = samplesByKey.get(k);
      let passCount = 0;
      for (let i = 0; i < trials; i++) if (arr[i] <= info.stock) passCount++;
      arr.sort();
      const p50 = sortedQuantile(arr, 0.5);
      const p90 = sortedQuantile(arr, 0.9);
      return {
        ...info,
        p50,
        p90,
        passProb: passCount / trials,
        gapExpected: Math.max(0, info.expected - info.stock),
        gapP90: Math.max(0, p90 - info.stock)
      };
    }).sort((a, b) => (RESOURCE_ORDER.get(a.key) ?? 99) - (RESOURCE_ORDER.get(b.key) ?? 99) || b.expected - a.expected);

    return {
      hasEconomy: true,
      itemCount: active.length,
      trials,
      resources,
      allPassProb: allPassCount / trials
    };
  }

  // 快速给出单个洗练方案的精确期望精炼水晶数，供配装引擎 washCost() 直接使用真实代价权重
  function expectedRerollCrystals(eco, item, needIds, startLocked, slotPools) {
    if (!eco?.hasEconomy || !needIds?.length) return null;
    const meta = resolveMeta(eco, item, item?.base);
    const pools = slotPools?.length ? slotPools : resolveSubPools(eco, meta, item);
    if (!pools.length) return null;
    const pool = pools[0];
    const needInit = [...needIds].sort((a, b) => a - b);
    const cacheKey = `${meta.OptionRerollId}|${pool.length}|${startLocked}|${needInit.join(',')}`;
    if (!eco._rerollCrystalCache) eco._rerollCrystalCache = new Map();
    if (eco._rerollCrystalCache.has(cacheKey)) return eco._rerollCrystalCache.get(cacheKey);
    // 只算精确期望，跳过单件 400 次采样（热路径毫秒级）
    const targetCount = startLocked + needInit.length;
    const totalWeight = pool.reduce((s, o) => s + (o.weight > 0 ? o.weight : 0), 0);
    if (!(totalWeight > 0)) return null;
    const probOfId = id => {
      const row = pool.find(o => o.Id === id);
      return row && row.weight > 0 ? row.weight / totalWeight : 0;
    };
    const clickCrystals = [0, 1, 2].map(l => {
      const cs = rerollClickCosts(eco, meta.OptionRerollId, l);
      const cr = cs.find(c => c.Type === 8 && c.Id === 17);
      if (cr) return cr.Count;
      const st = cs.find(c => c.Type === 8 && c.Id === 16);
      return st ? st.Count * 0.1 : 10;
    });
    const memo = new Map();
    const keyOf = arr => arr.join(',');
    function solve(need) {
      if (!need.length) return 0;
      const k = keyOf(need);
      if (memo.has(k)) return memo.get(k);
      const locks = Math.min(2, targetCount - need.length);
      const unlocked = Math.max(1, 3 - locks);
      const distinct = [...new Set(need)];
      const probs = distinct.map(probOfId);
      const sumP = probs.reduce((a, b) => a + b, 0);
      const outcomes = [...distinct.map((id, i) => ({ id, p: probs[i] })), { id: 0, p: Math.max(0, 1 - sumP) }].filter(o => o.p > 0);
      const trans = new Map();
      function dfs(slotIdx, accP, rolled) {
        if (slotIdx === unlocked) {
          const rem = [...need];
          for (const id of rolled) {
            if (!id) continue;
            const pos = rem.indexOf(id);
            if (pos >= 0) rem.splice(pos, 1);
          }
          const nk = keyOf(rem);
          trans.set(nk, (trans.get(nk) || 0) + accP);
          return;
        }
        for (const o of outcomes) {
          rolled.push(o.id);
          dfs(slotIdx + 1, accP * o.p, rolled);
          rolled.pop();
        }
      }
      dfs(0, 1, []);
      const selfP = trans.get(k) || 0;
      const leaveP = 1 - selfP;
      if (!(leaveP > 1e-12)) { memo.set(k, Infinity); return Infinity; }
      let exp = clickCrystals[locks] / leaveP;
      for (const [nk, p] of trans.entries()) {
        if (nk === k || !nk) continue;
        exp += (p / leaveP) * solve(nk.split(',').map(Number));
      }
      memo.set(k, exp);
      return exp;
    }
    const result = solve(needInit);
    eco._rerollCrystalCache.set(cacheKey, result);
    return result;
  }

  // 计算指定精炼组 6～24 分全阶段（共 19 档）的精确出现概率与期望/P50/P90 消耗
  function refineStageTable(eco, rankGroupId = 43, gradeId = 4, ownedCountsByScore = null) {
    if (!eco?.hasEconomy) return null;
    const slots = eco.ranksByGroup.get(rankGroupId);
    const grade = eco.gradeById.get(gradeId);
    if (!slots || slots.length < 3 || !grade) return null;
    const smeltPowder = grade.smeltCosts?.find(c => c.Type === 8 && c.Id === 10)?.Count ?? 0;
    const smeltGold = grade.smeltCosts?.find(c => c.Type === 4 && c.Id === 0)?.Count ?? 0;
    const letters = ['C', 'B', 'A', 'S'];
    const byScore = new Map();
    for (let i = 0; i < slots[0].ratios.length; i++) {
      for (let j = 0; j < slots[1].ratios.length; j++) {
        for (let k = 0; k < slots[2].ratios.length; k++) {
          const p = slots[0].ratios[i] * slots[1].ratios[j] * slots[2].ratios[k];
          if (!(p > 0)) continue;
          const sc = slots[0].values[i] + slots[1].values[j] + slots[2].values[k];
          const combo = `${letters[i]}/${letters[j]}/${letters[k]}`;
          if (!byScore.has(sc)) byScore.set(sc, { prob: 0, combos: [] });
          const entry = byScore.get(sc);
          entry.prob += p;
          entry.combos.push({ combo, p });
        }
      }
    }
    const rows = [];
    for (let sc = 6; sc <= 24; sc++) {
      const entry = byScore.get(sc) || { prob: 0, combos: [] };
      let geProb = 0;
      for (let t = sc; t <= 24; t++) geProb += byScore.get(t)?.prob || 0;
      const expClicks = geProb > 0 ? 1 / geProb : Infinity;
      const p50Clicks = geomQuantile(geProb, 0.5);
      const p90Clicks = geomQuantile(geProb, 0.9);
      const topCombos = entry.combos.slice().sort((a, b) => b.p - a.p).slice(0, 3).map(c => c.combo);
      rows.push({
        score: sc,
        wikiScore: sc + 6,
        topCombos,
        exactProb: entry.prob,
        geProb,
        expClicks,
        p50Clicks,
        p90Clicks,
        expPowder: expClicks * smeltPowder,
        p50Powder: p50Clicks * smeltPowder,
        p90Powder: p90Clicks * smeltPowder,
        expGold: expClicks * smeltGold,
        ownedCount: ownedCountsByScore ? (ownedCountsByScore.get(sc) || 0) : null
      });
    }
    return { rankGroupId, gradeId, smeltPowder, smeltGold, slots: slots.map((s, idx) => ({ slot: idx + 1, ratios: s.ratios, values: s.values })), rows };
  }

  // 生成「客户端实机概率与消耗表」展示数据（资源页用）
  function economySummary(eco, snapshot = null) {
    if (!eco?.hasEconomy) return null;
    const growth43 = eco.growthByGroup.get(43);
    const upgradeRows = [];
    let totalUpgradeClicks = 0, totalUpgradeGold = 0;
    if (growth43) {
      for (let lv = 0; lv < 9; lv++) {
        const r = growth43.get(lv);
        if (!r || !(r.ratio > 0)) continue;
        const expClicks = 1 / r.ratio;
        const gold = r.costs.find(c => c.Type === 4 && c.Id === 0)?.Count ?? 0;
        totalUpgradeClicks += expClicks;
        totalUpgradeGold += expClicks * gold;
        upgradeRows.push({
          from: lv, to: lv + 1, prob: r.ratio, gold, expClicks, expGold: expClicks * gold,
          cumExpClicks: totalUpgradeClicks, cumExpGold: totalUpgradeGold
        });
      }
    }

    // 统计账号内已精炼 UR4 / 全 UR 装备各分数分布
    const ownedUr4Counts = new Map();
    const ownedSrExCounts = new Map();
    let ownedUr4Unrefined = 0, ownedUr4Total = 0;
    for (const g of snapshot?.gear ?? []) {
      const sc = refineScoreOf(g.rank);
      if (g.Grade === 4 && g.QualityType === 3) {
        ownedUr4Total++;
        if (sc > 0) ownedUr4Counts.set(sc, (ownedUr4Counts.get(sc) || 0) + 1);
        else ownedUr4Unrefined++;
      }
      if (g.Grade === 3 && g.PrivateUniqueCharId > 0 && sc > 0) {
        ownedSrExCounts.set(sc, (ownedSrExCounts.get(sc) || 0) + 1);
      }
    }

    const urStage = refineStageTable(eco, 43, 4, snapshot ? ownedUr4Counts : null);
    const srExStage = refineStageTable(eco, 903, 3, snapshot ? ownedSrExCounts : null);
    const rStage = refineStageTable(eco, 23, 2, null);
    const refineStageGroups = [
      urStage && { id: 'ur', label: 'UR 传说 / 普通 / UR 专武（单次 30 粉 + 80 金币）', unrefined: ownedUr4Unrefined, totalOwned: ownedUr4Total, ...urStage },
      srExStage && { id: 'srex', label: 'SR 专武（单次 15 粉 + 60 金币）', unrefined: 0, totalOwned: 0, ...srExStage },
      rStage && { id: 'r', label: 'R 传说装备（单次 5 粉 + 40 金币）', unrefined: 0, totalOwned: 0, ...rStage }
    ].filter(Boolean);

    const rank43 = eco.rankScoreProb(43);
    const urGrade = eco.gradeById.get(4);
    const smeltPowder = urGrade?.smeltCosts?.find(c => c.Type === 8 && c.Id === 10)?.Count ?? 30;
    const smeltGold = urGrade?.smeltCosts?.find(c => c.Type === 4 && c.Id === 0)?.Count ?? 80;
    const refineSlots = rank43 ? rank43.slots.map((s, idx) => ({ slot: idx + 1, ratios: s.ratios, values: s.values })) : [];
    const refineTargets = urStage ? urStage.rows.filter(r => [15, 18, 19, 20, 22, 23, 24].includes(r.score)).map(r => ({
      score: r.score, label: `${r.topCombos[0] || ''} · ${r.score}分`, prob: r.geProb, expClicks: r.expClicks, expPowder: r.expPowder, p50Powder: r.p50Powder, p90Powder: r.p90Powder, expGold: r.expGold
    })) : [];

    const reroll404 = [0, 1, 2].map(locks => {
      const cs = rerollClickCosts(eco, 404, locks);
      return {
        locks,
        gold: cs.find(c => c.Type === 4 && c.Id === 0)?.Count ?? 0,
        crystal: cs.find(c => c.Type === 8 && c.Id === 17)?.Count ?? 0
      };
    });

    // 典型洗练案例（8池普通位 vs 10池饰品位）
    const pool8 = Array.from({ length: 8 }, (_, i) => ({ Id: i + 1, weight: 100 }));
    const pool10 = Array.from({ length: 10 }, (_, i) => ({ Id: i + 1, weight: 100 }));
    const sampleRerolls = [
      { label: '0锁→2条同指定词条（如双爆伤，8词条池）', res: solveRerollMarkov(eco, 404, [pool8, pool8, pool8], [1, 1], 0) },
      { label: '0锁→2条不同指定词条（如攻%+爆伤，8词条池）', res: solveRerollMarkov(eco, 404, [pool8, pool8, pool8], [1, 2], 0) },
      { label: '锁1洗2→补第2条指定词条（8词条池）', res: solveRerollMarkov(eco, 404, [pool8, pool8, pool8], [1], 1) },
      { label: '锁2洗1→追第3条指定词条（8词条池）', res: solveRerollMarkov(eco, 404, [pool8, pool8, pool8], [1], 2) },
      { label: '锁2洗1→追第3条指定词条（饰品10词条池）', res: solveRerollMarkov(eco, 404, [pool10, pool10, pool10], [1], 2) }
    ].map(row => ({
      label: row.label,
      expClicks: row.res.expectedClicks,
      expCrystal: row.res.expectedCosts.get('8:17')?.Count ?? 0,
      p90Crystal: row.res.p90Costs.get('8:17')?.Count ?? 0,
      expGold: row.res.expectedCosts.get('4:0')?.Count ?? 0
    }));

    const sampleCatalog = [...eco.templateById.values()].find(t => t.craftOdds?.prob > 0);
    const craftProb = sampleCatalog?.craftOdds?.prob ?? 0.05;
    const craft = {
      prob: craftProb,
      expClicks: 1 / craftProb,
      p50Clicks: geomQuantile(craftProb, 0.5),
      p90Clicks: geomQuantile(craftProb, 0.9)
    };

    return {
      upgradeRows,
      totalUpgradeClicks,
      totalUpgradeGold,
      smeltPowder,
      smeltGold,
      refineSlots,
      refineTargets,
      refineStageGroups,
      reroll404,
      sampleRerolls,
      craft,
      rerollDefault: eco.rerollDefault,
      mileage: eco.mileage
    };
  }

  const api = {
    REFINE_PRESETS,
    refinePresetFor,
    refineScoreOf,
    buildEconomy,
    rerollClickCosts,
    upgradeBudget,
    refineBudget,
    refineStageTable,
    rerollBudget,
    mainRerollBudget,
    craftBudget,
    itemBudget,
    aggregateBudget,
    expectedRerollCrystals,
    economySummary
  };

  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Budget = api;
})(globalThis);
