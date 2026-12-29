// 锻造补缺规划：珍藏集装备缺口 + 末日之书空格 → 每件装备至少搓几次 → 总材料 → 对比账号库存（含炼金能补的部分）。
// 供「装备 → 末日之书 → 锻造清单」（ui/view-gear.js）和体检脚本使用。
// 数据：
//   配方 = 快照 crafting.recipes（采集器 1.3.4 起，tools/AccountSnapshot.cs 的 Crafting()）：每个配方的材料 + 盒子奖励组里每件装备（含品质）的出率；
//   旧快照只有 catalog 里 UR 传说 30 条的出率，此时只能算 UR 传说，其余品质标「概率待采集」。
//   缺口 = 快照 collection 的 equipment.missing（采集器 1.3.3 起）；末日空格 = bd2-gearai.js doomLoadout 的 perSlot[].short。
// 次数口径：同一配方要凑齐几种品质 = 不等概率集卡问题，期望 E = Σ(-1)^(|S|+1) / P(S)（S 取遍缺口的非空子集），
//   「N 成把握」= 最小的 n 使 P(n 次内全部出过) ≥ N 成，P = Σ(-1)^|S| (1 − P(S))^n。搓出来的装备再按部位填末日空格，不够的另用补位配方补。
(function (root) {
  'use strict';

  const SLOT = ['武器', '盔甲', '头盔', '饰品', '手部'];
  const QUALITY = ['普通', '高级', '顶级', '传说'];
  const GRADE = { 1: 'N', 2: 'R', 3: 'SR', 4: 'UR' };
  const BASIS = { mean: '期望', p50: '五成把握', p90: '九成把握' };
  const PREFIX = /^(高级|顶级|传说)\s*/;
  const baseName = name => String(name ?? '').replace(PREFIX, '').trim();
  const keyOf = c => `${c.Type}:${c.Id}`;

  // ---------- 概率：不等概率集卡 ----------
  function subsets(probs) {
    const out = [];
    for (let mask = 1; mask < (1 << probs.length); mask++) {
      let p = 0, size = 0;
      for (let i = 0; i < probs.length; i++) if (mask & (1 << i)) { p += probs[i]; size++; }
      out.push({ size, p: Math.min(1, p) });
    }
    return out;
  }
  // 凑齐全部 probs 对应结果的期望抽数
  function expectedDraws(probs) {
    if (!probs.length) return 0;
    if (probs.some(p => !(p > 0))) return Infinity;
    return subsets(probs).reduce((sum, s) => sum + (s.size % 2 ? 1 : -1) / s.p, 0);
  }
  // n 抽内全部出过的概率
  function cdf(subs, n) {
    let sum = 1;
    for (const s of subs) sum += (s.size % 2 ? -1 : 1) * Math.pow(1 - s.p, n);
    return Math.max(0, Math.min(1, sum));
  }
  // 至少要几抽才有 q 的把握全部出过
  function quantileDraws(probs, q) {
    if (!probs.length) return 0;
    if (probs.some(p => !(p > 0))) return Infinity;
    const subs = subsets(probs);
    let lo = 0, hi = Math.max(1, probs.length);
    while (cdf(subs, hi) < q) { lo = hi; hi *= 2; if (hi > 1e7) return Infinity; }
    while (hi - lo > 1) { const mid = (lo + hi) >> 1; if (cdf(subs, mid) >= q) hi = mid; else lo = mid; }
    return hi;
  }

  // ---------- 配方 ----------
  // 完整配方（1.3.4）：只留装备奖励；部位 / 品阶取奖励里最多的那个
  function normalize(recipe) {
    const rewards = (recipe.rewards ?? []).filter(r => r.Type === 10 && r.prob > 0).map(r => ({
      Id: r.Id, prob: r.prob, name: r.name || `#${r.Id}`, grade: r.grade ?? 0, quality: r.quality ?? -1, slot: r.slot ?? -1, exclusive: r.exclusive ?? 0, count: r.Count || 1,
    }));
    const mode = key => { const n = new Map(); for (const r of rewards) n.set(r[key], (n.get(r[key]) ?? 0) + 1); return [...n].sort((a, b) => b[1] - a[1])[0]?.[0]; };
    const named = rewards.find(r => r.quality === 0) ?? rewards[0];
    return {
      id: recipe.Id, name: baseName(named?.name) || recipe.name || `配方 ${recipe.Id}`, recipeName: recipe.name ?? '', talentLevel: recipe.talentLevel ?? 0, sortOrder: recipe.sortOrder ?? recipe.Id,
      slot: mode('slot') ?? -1, grade: mode('grade') ?? 0, exclusive: rewards.some(r => r.exclusive > 0),
      costs: (recipe.costs ?? []).filter(c => c.Count > 0).map(c => ({ Type: c.Type, Id: c.Id, Count: c.Count, name: c.name || `#${c.Id}` })),
      perCraft: Math.max(1, recipe.result?.Count ?? 1) * Math.max(1, recipe.dropCount > 1 ? recipe.dropCount : 1),
      rewards, partial: false,
    };
  }

  // 旧快照：catalog 只有 UR 传说的出率；同名（去掉品质前缀）的其他品质挂到同一配方，但概率未知
  function fromCatalog(catalog) {
    const map = new Map();
    for (const t of catalog ?? []) {
      if (!t.recipeId || !(t.craftOdds?.prob > 0)) continue;
      if (!map.has(t.recipeId)) map.set(t.recipeId, {
        id: t.recipeId, name: baseName(t.name), recipeName: '', talentLevel: 0, sortOrder: t.recipeId, slot: t.SlotType, grade: t.Grade, exclusive: false,
        costs: (t.costs ?? []).map(c => ({ Type: c.Type, Id: c.Id, Count: c.Count, name: c.name || `#${c.Id}` })), perCraft: 1, rewards: [], partial: true,
      });
      map.get(t.recipeId).rewards.push({ Id: t.Id, prob: t.craftOdds.prob, name: t.name, grade: t.Grade, quality: t.QualityType, slot: t.SlotType, exclusive: 0, count: 1 });
    }
    return [...map.values()];
  }

  function recipesOf(snapshot) {
    const list = snapshot?.crafting?.recipes;
    if (Array.isArray(list) && list.length) {
      const recipes = list.map(normalize).filter(r => r.rewards.length);
      if (recipes.length) return { full: true, recipes, errors: snapshot.crafting.errors ?? [] };
    }
    return { full: false, recipes: fromCatalog(snapshot?.catalog), errors: snapshot?.crafting?.errors ?? [] };
  }

  // ---------- 库存与炼金 ----------
  function inventory(snapshot) {
    const stock = new Map();
    for (const s of snapshot?.resources?.stacks ?? []) stock.set(keyOf(s), (stock.get(keyOf(s)) ?? 0) + (s.Count ?? 0));
    const balances = snapshot?.resources?.balances ?? {};
    // 货币类材料（金币等）不在背包堆叠里，按名字对 balances
    return (c) => stock.has(keyOf(c)) ? stock.get(keyOf(c)) : (c.name && Number.isFinite(balances[c.name]) ? balances[c.name] : 0);
  }

  // 在 stock 上尝试拿到 qty 个 key（先用库存，不够就按炼金配方往下拆）；成功返回 true 并改写 stock / log
  function obtain(ctx, stock, c, qty, path, log) {
    const key = keyOf(c);
    if (!stock.has(key)) stock.set(key, ctx.have(c));
    const have = stock.get(key);
    const use = Math.min(have, qty);
    stock.set(key, have - use);
    const rest = qty - use;
    if (rest <= 0) return true;
    if (path.length >= 6) return false;
    for (const r of ctx.alchemyFor.get(key) ?? []) {
      if (r.costs.some(x => path.includes(keyOf(x)) || keyOf(x) === key)) continue;
      const runs = Math.ceil(rest / r.result.Count);
      const trial = new Map(stock), trialLog = [];
      if (r.costs.every(x => obtain(ctx, trial, x, x.Count * runs, [...path, key], trialLog))) {
        for (const [k, v] of trial) stock.set(k, v);
        stock.set(key, stock.get(key) + runs * r.result.Count - rest);
        log.push(...trialLog, { recipe: r, runs, made: { ...r.result, Count: runs * r.result.Count } });
        return true;
      }
    }
    return false;
  }

  // 每种材料：库存先扣；缺的再看能从原料炼出多少（二分找最大可炼数量，按缺口从大到小依次占用原料）
  function compareMaterials(snapshot, need) {
    const have = inventory(snapshot);
    const alchemyFor = new Map();
    for (const a of snapshot?.crafting?.alchemy ?? []) {
      if (!a?.result || !(a.result.Count > 0) || !(a.costs ?? []).length) continue;
      const k = keyOf(a.result);
      if (!alchemyFor.has(k)) alchemyFor.set(k, []);
      alchemyFor.get(k).push({ id: a.Id, talentLevel: a.talentLevel ?? 0, result: a.result, costs: a.costs.filter(c => c.Count > 0) });
    }
    for (const list of alchemyFor.values()) list.sort((x, y) => x.costs.length - y.costs.length || x.id - y.id);
    const ctx = { have, alchemyFor };
    const stock = new Map();
    const rows = [...need.values()].map(m => {
      const own = have(m);
      return { ...m, have: own, short: Math.max(0, m.need - own) };
    });
    for (const row of rows) { const k = keyOf(row); stock.set(k, Math.max(0, row.have - row.need)); }
    for (const row of rows.filter(r => r.short > 0).sort((a, b) => b.short - a.short)) {
      row.alchemy = { made: 0, steps: [], possible: alchemyFor.has(keyOf(row)) };
      if (!row.alchemy.possible) { row.deficit = row.short; continue; }
      let lo = 0, hi = row.short;
      while (lo < hi) {
        const mid = Math.ceil((lo + hi) / 2);
        if (obtain(ctx, new Map(stock), row, mid, [], [])) lo = mid; else hi = mid - 1;
      }
      if (lo > 0) {
        const log = [];
        obtain(ctx, stock, row, lo, [], log);
        row.alchemy.made = lo;
        row.alchemy.steps = mergeSteps(log);
      }
      row.deficit = row.short - lo;
    }
    for (const row of rows) if (row.deficit == null) row.deficit = 0;
    return rows.sort((a, b) => b.deficit - a.deficit || b.short - a.short || b.need - a.need);
  }

  function mergeSteps(log) {
    const map = new Map();
    for (const s of log) {
      const k = s.recipe.id;
      if (!map.has(k)) map.set(k, { recipe: s.recipe, runs: 0, made: 0 });
      const m = map.get(k);
      m.runs += s.runs; m.made += s.made.Count;
    }
    return [...map.values()].map(m => ({ id: m.recipe.id, runs: m.runs, made: m.made, result: m.recipe.result.name, costs: m.recipe.costs.map(c => ({ name: c.name, Count: c.Count * m.runs })) }));
  }

  // ---------- 主入口 ----------
  // opts.basis：mean（期望，向上取整）/ p50 / p90；opts.fillGrade：末日空格用哪个品阶的配方补（默认 3 = SR，〔609881〕SR 强化到 +9 垫上）
  function plan(snapshot, doom, opts = {}) {
    const basis = BASIS[opts.basis] ? opts.basis : 'mean';
    const fillGrade = opts.fillGrade ?? 3;
    const eq = snapshot?.collection?.loaded ? (snapshot.collection.categories ?? []).find(c => c.key === 'equipment') : null;
    const src = recipesOf(snapshot);
    const result = {
      available: !!eq || !!doom?.perSlot, basis, basisName: BASIS[basis], fillGrade, full: src.full, generator: snapshot?.generator ?? '',
      errors: src.errors, rows: [], uncraftable: [], unknown: [], materials: [], totals: {}, hasAlchemy: (snapshot?.crafting?.alchemy ?? []).length > 0,
      reason: '',
    };
    if (!eq) result.reason = snapshot?.collection ? '游戏里还没读到珍藏集记录，进主界面等一分钟再看' : `当前快照（采集器 ${snapshot?.generator ?? '未知'}）没有珍藏集数据：采集器 1.3.3 起才采集`;
    if (!src.recipes.length) result.reason = result.reason || '快照里没有锻造配方';

    // 每件缺口装备找能出它的配方：出率最高的优先，同率时选能顺带补更多缺口的
    const byReward = new Map();
    for (const r of src.recipes) for (const w of r.rewards) {
      if (!byReward.has(w.Id)) byReward.set(w.Id, []);
      byReward.get(w.Id).push({ recipe: r, reward: w });
    }
    const missing = eq?.missing ?? [];
    const missingIds = new Set(missing.map(m => m.refId));
    const cover = r => r.rewards.filter(w => missingIds.has(w.Id)).length;
    // 旧快照：只知道 UR 传说的出率，同名其他品质只能按名字挂到配方上
    const byBase = new Map();
    if (!src.full) for (const r of src.recipes) byBase.set(`${r.slot}|${r.grade}|${r.name}`, r);
    const groups = new Map();
    for (const m of missing) {
      const options = (byReward.get(m.refId) ?? []).sort((a, b) => b.reward.prob - a.reward.prob || cover(b.recipe) - cover(a.recipe) || a.recipe.sortOrder - b.recipe.sortOrder);
      const pick = options[0];
      const entry = { bookId: m.Id, refId: m.refId, name: m.name || `#${m.refId}`, grade: m.grade, quality: m.quality, slot: m.slot, exclusive: m.exclusive, sources: (m.sources ?? []).map(s => s.title || s.desc).filter(Boolean) };
      if (pick) {
        if (!groups.has(pick.recipe.id)) groups.set(pick.recipe.id, { recipe: pick.recipe, items: [], unknownItems: [] });
        groups.get(pick.recipe.id).items.push({ ...entry, prob: pick.reward.prob });
        continue;
      }
      const guess = !src.full && !(m.exclusive > 0) ? byBase.get(`${m.slot}|${m.grade}|${baseName(m.name)}`) : null;
      if (guess) {
        if (!groups.has(guess.id)) groups.set(guess.id, { recipe: guess, items: [], unknownItems: [] });
        groups.get(guess.id).unknownItems.push(entry);
      } else if (!src.full && !(m.exclusive > 0) && (m.sources ?? []).some(s => /制作|锻造/.test(`${s.title}${s.desc}`))) result.unknown.push(entry);
      else result.uncraftable.push(entry);
    }

    // 每个配方：凑齐缺口要几抽 → 几次
    const craftsOf = (draws, recipe) => Number.isFinite(draws) ? Math.max(0, Math.ceil(draws / recipe.perCraft)) : Infinity;
    for (const g of groups.values()) {
      const probs = g.items.map(i => i.prob);
      const mean = expectedDraws(probs);
      const row = {
        recipe: g.recipe, slot: g.recipe.slot, grade: g.recipe.grade, name: g.recipe.name,
        items: g.items.sort((a, b) => a.quality - b.quality), unknownItems: g.unknownItems.sort((a, b) => a.quality - b.quality),
        min: craftsOf(g.items.length + g.unknownItems.length, g.recipe),
        mean: craftsOf(Math.ceil(mean - 1e-9), g.recipe), meanExact: mean / g.recipe.perCraft,
        p50: craftsOf(quantileDraws(probs, .5), g.recipe), p90: craftsOf(quantileDraws(probs, .9), g.recipe),
        partial: g.unknownItems.length > 0,
        doom: 0,
      };
      row.collect = row[basis];
      result.rows.push(row);
    }

    // 末日之书空格：先用补珍藏集搓出来的同部位装备填，不够的用补位配方再搓
    const slotRows = [];
    for (let slot = 0; slot < 5; slot++) {
      const short = doom?.perSlot?.[slot]?.short ?? 0;
      const fromCollect = result.rows.filter(r => r.slot === slot && Number.isFinite(r.collect)).reduce((sum, r) => sum + r.collect * r.recipe.perCraft, 0);
      const extra = Math.max(0, short - fromCollect);
      let filler = null;
      if (extra > 0) {
        const candidates = src.recipes.filter(r => r.slot === slot && !r.exclusive && r.costs.length);
        const graded = candidates.filter(r => r.grade === fillGrade);
        const pool = graded.length ? graded : candidates.filter(r => r.grade === Math.max(...candidates.map(c => c.grade)));
        const inPlan = new Map(result.rows.map(r => [r.recipe.id, r]));
        filler = pool.sort((a, b) => (inPlan.get(b.id)?.collect ?? 0) - (inPlan.get(a.id)?.collect ?? 0) || a.sortOrder - b.sortOrder)[0] ?? null;
        if (filler) {
          let row = result.rows.find(r => r.recipe.id === filler.id);
          if (!row) {
            row = { recipe: filler, slot, grade: filler.grade, name: filler.name, items: [], unknownItems: [], min: 0, mean: 0, meanExact: 0, p50: 0, p90: 0, partial: false, collect: 0, doom: 0 };
            result.rows.push(row);
          }
          row.doom += Math.ceil(extra / filler.perCraft);
        }
      }
      slotRows.push({ slot: SLOT[slot], short, fromCollect, extra, filler: filler ? `${GRADE[filler.grade] ?? ''} ${filler.name}`.trim() : null, gap: extra > 0 && !filler ? extra : 0 });
    }
    result.slots = slotRows;

    for (const r of result.rows) r.crafts = (Number.isFinite(r.collect) ? r.collect : 0) + r.doom;
    result.rows.sort((a, b) => b.grade - a.grade || a.slot - b.slot || a.recipe.sortOrder - b.recipe.sortOrder);

    // 材料：次数 × 单次消耗
    const need = new Map();
    for (const r of result.rows) for (const c of r.recipe.costs) {
      const k = keyOf(c);
      if (!need.has(k)) need.set(k, { Type: c.Type, Id: c.Id, name: c.name, need: 0, collect: 0, doom: 0 });
      const m = need.get(k);
      m.need += c.Count * r.crafts;
      m.collect += c.Count * (Number.isFinite(r.collect) ? r.collect : 0);
      m.doom += c.Count * r.doom;
    }
    result.materials = compareMaterials(snapshot, need);
    // 库存（不炼金）最多够搓多少次：按计划里每次的平均消耗折算
    const crafts = result.rows.reduce((s, r) => s + r.crafts, 0);
    const directShort = result.materials.filter(m => m.short > 0).length;
    const directCoverage = result.materials.length && crafts ? Math.min(1, ...result.materials.map(m => m.need ? m.have / m.need : 1)) : 1;
    const needAlchemy = result.materials.filter(m => m.short > 0 && (m.alchemy?.made ?? 0) > 0).length;
    const coverage = result.materials.length && crafts ? Math.min(1, ...result.materials.map(m => m.need ? (m.have + (m.alchemy?.made ?? 0)) / m.need : 1)) : 1;
    result.totals = {
      crafts, collect: result.rows.reduce((s, r) => s + (Number.isFinite(r.collect) ? r.collect : 0), 0), doom: result.rows.reduce((s, r) => s + r.doom, 0),
      missing: missing.length, craftable: result.rows.reduce((s, r) => s + r.items.length, 0), partial: result.rows.reduce((s, r) => s + r.unknownItems.length, 0) + result.unknown.length,
      uncraftable: result.uncraftable.length, infinite: result.rows.filter(r => !Number.isFinite(r.collect)).length,
      short: result.materials.filter(m => m.deficit > 0).length, coverage,
      directShort, directCoverage, needAlchemy,
      doomShort: slotRows.reduce((s, x) => s + x.short, 0),
    };
    return result;
  }

  // ---------- 补装备图鉴（珍藏集 → 补装备图鉴，issue #6） ----------
  // 只算图鉴缺口（不管末日空格），从低品阶、便宜的配方排起；插件集齐就停，所以这里的次数是上限（按 basis 取，默认九成把握，最多 200）。
  // 库存按这个顺序依次扣，后面的配方看到的是前面做完剩下的。opts：grades 做哪些品阶、off 不做的配方编号、basis 上限口径
  const CODEX_CAP = 200;
  function codex(snapshot, opts = {}) {
    const basis = BASIS[opts.basis] ? opts.basis : 'p90';
    const grades = new Set(opts.grades ?? [1, 2, 3, 4]), off = new Set(opts.off ?? []);
    const base = plan(snapshot, null, { basis });
    const talent = snapshot?.crafting?.talent ?? null;   // 助手 0.1.38 起；没有时等级和天赋神药都不知道
    const have = inventory(snapshot), left = new Map();
    const stock = c => { const k = keyOf(c); if (!left.has(k)) left.set(k, have(c)); return left.get(k); };
    const rows = base.rows.filter(r => r.items.length && Number.isFinite(r.collect) && r.recipe.costs.length)
      .sort((a, b) => a.grade - b.grade || a.recipe.talentLevel - b.recipe.talentLevel || a.recipe.sortOrder - b.recipe.sortOrder)
      .map(r => {
        const want = Math.min(CODEX_CAP, Math.max(1, r.collect));
        const locked = !!talent && r.recipe.talentLevel > (talent.level ?? 0);
        const on = !locked && grades.has(r.grade) && !off.has(r.recipe.id);
        const can = Math.min(...r.recipe.costs.map(c => Math.floor(stock(c) / c.Count)));
        const lack = r.recipe.costs.filter(c => stock(c) < c.Count).map(c => ({ name: c.name, short: c.Count - stock(c) }));
        if (on) for (const c of r.recipe.costs) left.set(keyOf(c), stock(c) - c.Count * Math.min(want, can));
        return { ...r, want, capped: r.collect > CODEX_CAP, locked, on, can, lack, potion: talent?.catalyst?.[r.recipe.talentLevel - 1] ?? 0 };
      });
    const pick = rows.filter(r => r.on);
    const need = new Map();
    for (const r of pick) for (const c of r.recipe.costs) {
      const k = keyOf(c);
      if (!need.has(k)) need.set(k, { Type: c.Type, Id: c.Id, name: c.name, need: 0, collect: 0, doom: 0 });
      need.get(k).need += c.Count * r.want;
    }
    const sum = (list, f) => list.reduce((s, r) => s + f(r), 0);
    const cap = snapshot?.resources?.capacity?.EquipSlot;
    return {
      available: base.available, full: base.full, reason: base.reason, generator: base.generator, basis, basisName: BASIS[basis], talent, rows, uncraftable: base.uncraftable, unknown: base.unknown,
      materials: compareMaterials(snapshot, need), hasAlchemy: base.hasAlchemy,
      totals: {
        items: sum(rows, r => r.items.length), recipes: pick.length, pickItems: sum(pick, r => r.items.length), want: sum(pick, r => r.want), mean: sum(pick, r => Math.min(r.want, r.meanExact)),
        potion: sum(pick, r => r.want * r.potion), potionHave: snapshot?.resources?.balances?.['天赋神药'] ?? null, blocked: pick.filter(r => r.can < 1).length,
        slots: Number.isFinite(cap) ? Math.max(0, cap - (snapshot.gear ?? []).length) : null,
      },
    };
  }
  // 给 F10 助手的计划（craft-plan.json）：targets = 图鉴行号 + 出率，助手每批做完按图鉴字典核对，集齐就停
  function codexPlan(result, createdAt) {
    return { kind: 'craft-codex', createdAt, basis: result.basis, items: result.rows.filter(r => r.on).map(r => ({
      recipeId: r.recipe.id, name: r.name, grade: r.grade, slot: r.slot, crafts: r.want, targets: r.items.map(i => ({ book: i.bookId, prob: i.prob, name: i.name })) })) };
  }

  // ---------- 自定义制作（装备分析 → 装备制作） ----------
  // cfg = { items: [{ recipeId, count }], keepQuality: -1|1|2|3, batchSize: 0|正整数 }
  // keepQuality >= 0 时 count 为目标达标件数（低于门槛自动分解，到位或超过即停）；keepQuality < 0 时 count 为总制作件数。
  function customPlan(snapshot, cfg = {}) {
    const src = recipesOf(snapshot);
    const rawQ = Number(cfg?.keepQuality);
    const keepQuality = Number.isFinite(rawQ) && rawQ >= 0 ? Math.min(3, Math.floor(rawQ)) : -1;
    const batchSize = Math.max(0, Math.floor(Number(cfg?.batchSize) || 0));
    const talent = snapshot?.crafting?.talent ?? null;
    const byId = new Map(src.recipes.map(r => [r.id, r]));
    const rows = [];
    const merged = new Map();
    for (const raw of cfg?.items ?? []) {
      const recipeId = Number(raw?.recipeId);
      const count = Math.max(1, Math.floor(Number(raw?.count) || 1));
      if (!Number.isFinite(recipeId) || !byId.has(recipeId)) continue;
      if (merged.has(recipeId)) merged.get(recipeId).count += count;
      else merged.set(recipeId, { recipeId, count });
    }
    for (const entry of merged.values()) {
      const recipe = byId.get(entry.recipeId);
      const maxQuality = recipe.rewards.reduce((m, w) => Math.max(m, w.quality ?? -1), -1);
      let hitProb = 1, impossible = false, estCrafts = entry.count;
      if (keepQuality >= 0) {
        hitProb = Math.min(1, recipe.rewards.filter(w => (w.quality ?? -1) >= keepQuality).reduce((s, w) => s + w.prob, 0));
        if (!(hitProb > 0)) { impossible = true; estCrafts = 0; }
        else estCrafts = Math.ceil(entry.count / Math.max(1e-9, hitProb * recipe.perCraft));
      }
      const locked = !!talent && recipe.talentLevel > (talent.level ?? 0);
      const potion = talent?.catalyst?.[recipe.talentLevel - 1] ?? 0;
      rows.push({
        recipe, name: recipe.name, grade: recipe.grade, slot: recipe.slot, count: entry.count,
        hitProb, impossible, estCrafts, maxQuality, locked, potion,
        costs: recipe.costs,
      });
    }
    const need = new Map();
    for (const r of rows) {
      if (r.impossible || r.estCrafts <= 0) continue;
      for (const c of r.recipe.costs) {
        const k = keyOf(c);
        if (!need.has(k)) need.set(k, { Type: c.Type, Id: c.Id, name: c.name, need: 0, collect: 0, doom: 0 });
        const m = need.get(k);
        m.need += c.Count * r.estCrafts;
        m.collect += c.Count * r.estCrafts;
      }
    }
    const materials = compareMaterials(snapshot, need);
    const active = rows.filter(r => !r.impossible && r.estCrafts > 0);
    const estCrafts = active.reduce((s, r) => s + r.estCrafts, 0);
    const directShort = materials.filter(m => m.short > 0).length;
    const directCoverage = materials.length && estCrafts ? Math.min(1, ...materials.map(m => m.need ? m.have / m.need : 1)) : 1;
    const needAlchemy = materials.filter(m => m.short > 0 && (m.alchemy?.made ?? 0) > 0).length;
    const coverage = materials.length && estCrafts ? Math.min(1, ...materials.map(m => m.need ? (m.have + (m.alchemy?.made ?? 0)) / m.need : 1)) : 1;
    const cap = snapshot?.resources?.capacity?.EquipSlot;
    return {
      available: src.recipes.length > 0, full: src.full, generator: snapshot?.generator ?? '', errors: src.errors,
      keepQuality, batchSize, talent, allRecipes: src.recipes, rows, materials,
      hasAlchemy: (snapshot?.crafting?.alchemy ?? []).length > 0,
      totals: {
        recipes: active.length,
        targetKept: active.reduce((s, r) => s + r.count, 0),
        estCrafts,
        short: materials.filter(m => m.deficit > 0).length,
        coverage,
        directShort,
        directCoverage,
        needAlchemy,
        potion: active.reduce((s, r) => s + r.estCrafts * r.potion, 0),
        potionHave: snapshot?.resources?.balances?.['天赋神药'] ?? null,
        slots: Number.isFinite(cap) ? Math.max(0, cap - (snapshot.gear ?? []).length) : null,
      },
    };
  }

  function dismantleLevelsFor(tierObj) {
    const AI = root.BD2GearAI;
    const tier = typeof tierObj === 'string' ? tierObj : tierObj?.tier;
    if (!tier || !AI?.dismantleLevel) return null;
    const levels = {};
    for (let g = 1; g <= 4; g++) {
      levels[String(g)] = AI.dismantleLevel({ Grade: g, PrivateUniqueCharId: 0 }, tier);
    }
    const label = typeof tierObj?.why === 'string' && tierObj.why
      ? tierObj.why
      : (tier === 'rich' ? '金币充足' : tier === 'poor' ? '缺金币且缺天赋神药' : '缺金币、不缺天赋神药');
    return { tier, label, levels };
  }

  function customPlanJson(result, cfg = {}, createdAt = new Date().toISOString()) {
    const rawQ = Number(cfg?.keepQuality ?? result?.keepQuality);
    const keepQuality = Number.isFinite(rawQ) && rawQ >= 0 ? Math.min(3, Math.floor(rawQ)) : -1;
    const batchSize = Math.max(0, Math.floor(Number(cfg?.batchSize ?? result?.batchSize) || 0));
    const keepRefineTo = Math.min(24, Math.max(0, Math.floor(Number(cfg?.keepRefineTo ?? result?.keepRefineTo) || 0)));
    const keepUpgrade = !!(cfg?.keepUpgrade ?? result?.keepUpgrade) || keepRefineTo > 0;
    const keepRefineMaxClicks = Math.max(0, Math.floor(Number(cfg?.keepRefineMaxClicks ?? result?.keepRefineMaxClicks) || 0));
    const rows = result?.rows ?? [];
    const out = {
      kind: 'craft-plan',
      mode: 'custom',
      createdAt,
      keepQuality,
      batchSize,
      keepUpgrade,
      keepRefineTo: keepUpgrade ? keepRefineTo : 0,
      keepRefineMaxClicks: keepUpgrade && keepRefineTo > 0 ? keepRefineMaxClicks : 0,
      items: rows.filter(r => r.count > 0 && !r.impossible).map(r => ({
        recipeId: r.recipe.id,
        name: r.name,
        grade: r.grade,
        slot: r.slot,
        crafts: r.count,
        targetKept: r.count,
      })),
    };
    if (keepQuality >= 0) {
      if (cfg?.dismantleLevels && typeof cfg.dismantleLevels === 'object') {
        out.dismantleLevels = cfg.dismantleLevels;
        if (cfg.dismantleTier) out.dismantleTier = String(cfg.dismantleTier);
      } else {
        const meta = dismantleLevelsFor(cfg?.tier);
        if (meta) {
          out.dismantleLevels = meta.levels;
          out.dismantleTier = meta.label;
        }
      }
    }
    return out;
  }

  // 按模板 Id 统计账号背包里的装备件数与穿戴件数（供前端展示每个配方已拥有多少各品质装备）
  function ownedIndex(snapshot) {
    const total = new Map(), worn = new Map();
    for (const g of snapshot?.gear ?? []) {
      const id = Number(g?.Id);
      if (!Number.isFinite(id)) continue;
      total.set(id, (total.get(id) ?? 0) + 1);
      if (g.owner && g.owner !== '0') worn.set(id, (worn.get(id) ?? 0) + 1);
    }
    return { total, worn };
  }

  function recipeOwned(index, recipe) {
    const seen = new Set();
    const byQ = new Map();
    let total = 0, worn = 0;
    for (const w of recipe?.rewards ?? []) {
      if (seen.has(w.Id)) continue;
      seen.add(w.Id);
      const count = index?.total?.get(w.Id) ?? 0;
      const inUse = index?.worn?.get(w.Id) ?? 0;
      const quality = w.quality ?? -1;
      total += count;
      worn += inUse;
      if (!byQ.has(quality)) byQ.set(quality, { quality, count: 0, worn: 0 });
      const slot = byQ.get(quality);
      slot.count += count;
      slot.worn += inUse;
    }
    return { total, worn, byQuality: [...byQ.values()].sort((a, b) => a.quality - b.quality) };
  }

  const api = { plan, codex, codexPlan, customPlan, customPlanJson, dismantleLevelsFor, ownedIndex, recipeOwned, CODEX_CAP, expectedDraws, quantileDraws, recipesOf, compareMaterials, baseName, BASIS, SLOT, QUALITY, GRADE };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Craft = api;
})(globalThis);
