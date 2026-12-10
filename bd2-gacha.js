// 抽卡记录分析：供「抽卡记录」页（ui/view-gacha.js）和体检脚本使用。
// 输入是游戏内助手 0.5.5 起写的 captures/account/gacha-log.json（tools/GachaLog.cs）：
//   { kind:'gacha-log', at, assistant, now, mileage, active:[{group,start,end,stepUp}], pools:{ [group]: 卡池 }, totals:[…], logs:[记录，新的在前] }
//   卡池：{ id, name, type(0 联合 / 1 服装 / 2 装备), pickup, pickupName, pickupChar, rates:{c5,c4,c3,e54,…}, rateUp, pityMax, pityNow, points, exchange, ticket, one, ten }
//   记录：{ t(毫秒，旧样例是秒), group, count(抽数), buy(0 免费 / 1 普通 / 2 付费 / 3 付费券), seq(同一秒里的先后，越小越早；助手 0.0.3 起), cost:[{name,count}], items:[{type(11 服装 / 10 装备), id, name, char, grade, egrade, pickup, fixed, new, exchange}] }
// 「出金」（页面上叫「彩」）= 服装池 5★ 服装（c5）、装备池 5★ 角色的 UR 装备（e54）；概率是游戏奖励表算出来的官方概率（与游戏「概率」页同一算法）。
// 每个彩「隔了几抽」按保底计数的口径数：保底计数是同一张保底表（卡池的 fixedId）下同类卡池共用的，每日免费抽也算，
// 所以把这些卡池的每一抽按真实先后连起来数（chains），各卡池自己的时间线只是从里面挑出本池的彩；没有保底表的卡池（券池）各数各的。
// 欧非：只算「自然抽」——保底强制给的那一抽（记录里 fixed）不算抽数也不算出货，其余每一抽都是独立的官方概率，
// 于是出金个数服从泊松二项分布；运气 = P(比你少) + ½·P(和你一样)，即「同样抽数下，你比百分之几的玩家出得多」。
(function (root) {
  'use strict';

  const POOL_TYPE = { 0: '联合', 1: '服装', 2: '装备' };
  const BUY = { 0: '免费', 1: '普通', 2: '付费', 3: '付费券' };
  const LOG_TYPE = { 0: '服装 UP 池', 1: '服装常驻池', 2: '装备 UP 池', 3: '装备常驻池' };
  const FIXED = { c4: '4★服装保底', c5: '5★服装保底', eSR: 'SR 装备保底', eUR: 'UR 装备保底' };

  const toMs = t => !t ? null : t > 1e12 ? t : t * 1000;
  const isResult = item => item && (item.type === 10 || item.type === 11);
  const isCostume = item => item?.type === 11;

  // 卡池类型：记录里有 gachaType 兜底（卡池表查不到时）
  const poolType = (pool, log) => Number.isInteger(pool?.type) ? pool.type : Number.isInteger(log?.gachaType) ? log.gachaType : 1;
  const topKeys = type => type === 2 ? ['e54'] : type === 0 ? ['c5', 'e54'] : ['c5'];
  function isTop(item, type) {
    if (!isResult(item) || item.grade !== 5) return false;
    if (item.type === 11) return type !== 2;
    return type !== 1 && item.egrade === 4;
  }
  // 卡池的官方出金概率（单抽）；没有概率数据返回 null
  function topRate(pool) {
    if (!pool?.rates) return null;
    const p = topKeys(poolType(pool)).reduce((s, k) => s + (Number(pool.rates[k]) || 0), 0);
    return p > 0 && p < 1 ? p : null;
  }
  const upRate = pool => pool?.pickup > 0 && pool.rateUp > 0 && pool.rateUp < 1 ? pool.rateUp : null;

  // ---------- 概率：泊松二项分布（同概率的抽合成一组二项分布），只算到观测值 k 为止 ----------
  // groups: [{ n 抽数, p 每抽概率 }]，k: 实际出的个数。返回 { below: P(X<k), at: P(X=k), luck: below + at/2 }
  function luckOf(groups, k) {
    k = Math.max(0, Math.floor(k));
    let pmf = new Float64Array(k + 1);
    pmf[0] = 1;
    const merged = new Map();
    for (const g of groups) if (g.n > 0 && g.p > 0 && g.p < 1) merged.set(g.p, (merged.get(g.p) ?? 0) + g.n);
    for (const [p, n] of merged) {
      const m = Math.min(n, k);
      const b = new Float64Array(m + 1);
      const lq = Math.log1p(-p), lp = Math.log(p);
      let lb = n * lq;
      b[0] = Math.exp(lb);
      for (let j = 1; j <= m; j++) { lb += Math.log((n - j + 1) / j) + lp - lq; b[j] = Math.exp(lb); }
      const next = new Float64Array(k + 1);
      for (let i = 0; i <= k; i++) {
        if (!pmf[i]) continue;
        for (let j = 0; j <= m && i + j <= k; j++) next[i + j] += pmf[i] * b[j];
      }
      pmf = next;
    }
    let below = 0;
    for (let i = 0; i < k; i++) below += pmf[i];
    const at = pmf[k];
    return { below: Math.min(1, below), at, luck: Math.min(1, below + at / 2) };
  }

  const VERDICTS = [
    [0.95, '超级欧皇', 'good'], [0.8, '欧皇', 'good'], [0.6, '小欧', 'good'], [0.4, '正常', ''],
    [0.2, '小非', 'warn'], [0.05, '非酋', 'bad'], [-1, '大非酋', 'bad'],
  ];
  function verdictOf(s) {
    if (!s || s.n <= 0) return { text: '还没抽', cls: '', note: '' };
    if (s.expected == null) return { text: '缺概率', cls: '', note: '这个卡池没有概率数据' };
    if (s.k === 0 && s.expected < 1) return { text: '样本太少', cls: '', few: true, note: `期望 ${fmt(s.expected)} 个，还不到 1 个，没出也正常` };
    const [, text, cls] = VERDICTS.find(([min]) => s.luck >= min);
    return { text, cls, note: `同样抽数下比 ${pct(s.luck)} 的玩家出得多` };
  }

  // trials: [{ n, p, k }] → 汇总 + 运气
  function summarize(trials) {
    const usable = trials.filter(t => t.p != null && t.n > 0);
    const n = usable.reduce((s, t) => s + t.n, 0);
    const k = usable.reduce((s, t) => s + t.k, 0);
    const expected = usable.length ? usable.reduce((s, t) => s + t.n * t.p, 0) : null;
    const sd = usable.length ? Math.sqrt(usable.reduce((s, t) => s + t.n * t.p * (1 - t.p), 0)) : null;
    const r = n > 0 && expected != null ? luckOf(usable.map(t => ({ n: t.n, p: t.p })), k) : null;
    const out = {
      n, k, expected, sd, luck: r?.luck ?? null, below: r?.below ?? null, at: r?.at ?? null,
      perTop: k > 0 ? n / k : null,                               // 实际：平均几抽出一个
      perTopOfficial: expected > 0 ? n / expected : null,        // 官方：平均几抽出一个
      skipped: trials.filter(t => t.p == null).reduce((s, t) => s + t.n, 0),
    };
    out.verdict = verdictOf(out);
    return out;
  }

  // ---------- 出金时间线：以每次出金为节点 ----------
  // 同一卡池的记录按时间顺推，每抽按物品顺序（sort）计数；出金时记下「距上一金几抽」（含出金那一抽），
  // 同一次十连出了几金归成一组「十连 N 金」。保底强制给的金只标「保底」，不评欧非。
  // 单个节点的运气 = P(别人要更多抽才出) + ½·P(正好这么多抽) = (1−p)^n + ½·p·(1−p)^(n−1)，档位同 VERDICTS。
  const CN_NUM = ['零', '一', '二', '三', '四', '五', '六', '七', '八', '九', '十'];
  function gapLuck(n, p) {
    if (!(p > 0 && p < 1) || !(n > 0)) return null;
    return Math.min(1, Math.pow(1 - p, n) + p * Math.pow(1 - p, n - 1) / 2);
  }
  function gapVerdict(luck) {
    if (luck == null) return { text: '缺概率', cls: '' };
    const [, text, cls] = VERDICTS.find(([min]) => luck >= min);
    return { text, cls };
  }
  function timelineOf(rows) {
    // rows 是新的在前、同一时刻保持原顺序；倒过来再按时间稳定排序就是从旧到新
    const asc = [...rows].reverse().sort((a, b) => (a.ms ?? 0) - (b.ms ?? 0));
    const nodes = [];
    let since = 0, rate = null;
    for (const r of asc) {
      const p = topRate(r.pool);
      if (p != null) rate = p;
      const items = r.results.map((it, i) => ({ it, i })).sort((a, b) => (a.it.sort ?? a.i) - (b.it.sort ?? b.i)).map(x => x.it);
      const golds = [];
      for (const it of items) {
        since++;
        if (!isTop(it, r.type)) continue;
        const forced = !!it.fixed, luck = forced ? null : gapLuck(since, p);
        golds.push({
          item: it, n: since, p, luck, verdict: forced ? { text: '保底', cls: '' } : gapVerdict(luck), forced,
          up: !!it.pickup, off: r.pool?.pickup > 0 && !it.pickup && !forced, isNew: !!it.new, ms: r.ms, pulls: r.pulls, group: r.group, poolName: r.pool?.name ?? '',
        });
        since = 0;
      }
      since += Math.max(0, r.pulls - items.length);
      golds.forEach(g => { g.inRow = golds.length; });
      nodes.push(...golds);
    }
    nodes.reverse();                                            // 新的在前
    const pendingLuck = rate != null && since > 0 ? Math.pow(1 - rate, since) : null;   // 这么多抽还没出金的概率
    const scale = Math.max(rate ? Math.round(3 / rate) : 100, since, ...nodes.map(nd => nd.n));
    return { nodes, blocks: blocksOf(nodes), pending: since, pendingLuck, rate, scale };
  }
  // 同一次招募出了不止一金的连在一起成组（nodes 新的在前）
  function blocksOf(nodes) {
    const blocks = [];
    for (const nd of nodes) {
      const last = blocks[blocks.length - 1];
      if (nd.inRow > 1 && last?.multi && last.ms === nd.ms && last.group === nd.group && last.nodes.length < nd.inRow) { last.nodes.push(nd); continue; }
      blocks.push(nd.inRow > 1
        ? { multi: true, ms: nd.ms, group: nd.group, nodes: [nd], label: `${nd.pulls === 10 ? '十连' : `${nd.pulls} 连`}${CN_NUM[nd.inRow] ?? nd.inRow}彩` }
        : { multi: false, ms: nd.ms, group: nd.group, nodes: [nd] });
    }
    return blocks;
  }

  // ---------- 同一时刻的先后 ----------
  // 每日免费招募（游戏「每日结算」和助手一键日常都是）是一个请求里把所有卡池各抽一次：先服装后装备，各按招募日程的顺序。
  // 服务器把它们记成同一秒，给回来的先后是乱的；保底计数又是同类卡池共用的，先后排错，每个彩隔了几抽、现在垫了几抽就跟着错
  // （12-10 实测：按文件顺序推装备已垫 4 抽，游戏计数是 3；按请求里的先后排，四种保底计数和 19 次 4★ 保底触发全部对上）。
  // 真正的先后：① 记录里的 seq（助手 0.0.3 起同步时写；旧记录可用 tools/gacha-reorder.mjs 按一键日常日志补），一批里每条都有才用；
  // ② 没有就按当期卡池 active 的顺序推（那就是招募日程的顺序）；已经下架的卡池，从有 seq 的批次里找它前面紧挨着的同类卡池，排在那个后面；
  //    还是推不出的排在这一批最前，这一批里要是出过彩，就记成「先后不确定」（unsure），页面会注明间隔可能差一两抽。
  // logs: readLog 的结果（文件顺序，新的在前），原地排成「新的在前、同一时刻里也是新的在前」；返回统计。
  function orderLogs(logs, active) {
    const slot = new Map();
    (active ?? []).forEach((a, i) => { if (!slot.has(a.group)) slot.set(a.group, i); });
    const batches = new Map();
    logs.forEach((r, i) => {
      r.ord = -i;                                               // 默认：文件里靠后的更旧
      const k = r.ms ?? 0;
      if (!batches.has(k)) batches.set(k, []);
      batches.get(k).push(r);
    });
    const exact = list => list.length > 1 && list.every(r => Number.isFinite(r.seq));
    // 有 seq 的批次里，每个卡池前面紧挨着的同类卡池（新的批次优先）
    const before = new Map();
    for (const list of batches.values()) {
      if (!exact(list)) continue;
      const seq = [...list].sort((a, b) => a.seq - b.seq);
      seq.forEach((r, i) => { const prev = seq[i - 1]; if (!before.has(r.group)) before.set(r.group, prev && prev.type === r.type ? prev.group : null); });
    }
    const slotOf = (group, depth = 0) => {
      if (slot.has(group)) return slot.get(group);
      if (!before.has(group) || depth > 30) return null;
      const prev = before.get(group);
      if (prev == null) return -0.5;                            // 它本来就排在同类第一个
      const s = slotOf(prev, depth + 1);
      return s == null ? null : s + 0.001 * (depth + 1);
    };
    const info = { batches: 0, exact: 0, inferred: 0, unsure: 0, unsureAt: [] };
    for (const [ms, list] of batches) {
      if (list.length < 2) continue;
      if (exact(list)) { for (const r of list) r.ord = r.seq; info.batches++; info.exact++; continue; }
      if (!list.every(r => r.buy === 0)) continue;              // 不是每日免费招募那种批次：保持文件顺序
      info.batches++;
      let unknown = 0;
      for (const r of list) {
        const s = slotOf(r.group);
        if (s == null) { unknown++; r.ord = -1e7 + r.ord; }     // 推不出位置：排在这一批最前（最旧），彼此保持文件顺序
        else r.ord = (r.type === 2 ? 1e4 : 0) + s;
      }
      if (unknown && list.some(r => r.tops.length)) { info.unsure++; info.unsureAt.push(ms); }
      else info.inferred++;
    }
    logs.sort((a, b) => (b.ms ?? 0) - (a.ms ?? 0) || b.ord - a.ord);
    return info;
  }
  // 保底计数按「保底表 + 卡池类型」共用；没有保底表（券池）或查不到卡池信息的各数各的
  const chainKey = (pool, type, group) => pool?.fixedId > 0 ? `f${pool.fixedId}:${type}` : `g${group}`;

  // ---------- 单条记录 ----------
  function readLog(log, pool) {
    const type = poolType(pool, log);
    const results = (log.items ?? []).filter(isResult);
    const tops = results.filter(it => isTop(it, type));
    const forced = results.filter(it => it.fixed);
    const pulls = Math.max(Number(log.count) || 0, 0) || results.length;
    const natural = Math.max(0, pulls - forced.length);
    const naturalTops = Math.min(natural, tops.filter(it => !it.fixed).length);
    const naturalUps = Math.min(naturalTops, tops.filter(it => !it.fixed && it.pickup).length);
    return {
      ...log, ms: toMs(log.t), type, pool, results, tops, forced, pulls, natural, naturalTops, naturalUps,
      ups: tops.filter(it => it.pickup), offRate: pool?.pickup > 0 ? tops.filter(it => !it.pickup && !it.fixed).length : 0,
    };
  }

  // 一组记录（同一卡池 / 同一类）→ 统计
  function statsOf(rows, extra = {}) {
    const pulls = rows.reduce((s, r) => s + r.pulls, 0);
    const free = rows.filter(r => r.buy === 0).reduce((s, r) => s + r.pulls, 0);
    const tops = rows.flatMap(r => r.tops.map(it => ({ ...it, t: r.t, ms: r.ms, group: r.group })));
    const cost = new Map();
    for (const r of rows) for (const c of r.cost ?? []) {
      if (!(Number(c.count) > 0)) continue;                     // 服务器记录里花费常是空占位（type 0、数量 0）
      const key = c.name || `道具 ${c.type}-${c.id}`;
      cost.set(key, (cost.get(key) ?? 0) + (Number(c.count) || 0));
    }
    const top = summarize(rows.map(r => ({ n: r.natural, k: r.naturalTops, p: topRate(r.pool) })));
    const upRows = rows.filter(r => upRate(r.pool) != null);
    const up = upRows.length ? summarize(upRows.map(r => ({ n: r.natural, k: r.naturalUps, p: upRate(r.pool) }))) : null;
    const first = rows.length ? Math.min(...rows.map(r => r.ms ?? Infinity)) : null;
    const last = rows.length ? Math.max(...rows.map(r => r.ms ?? 0)) : null;
    return {
      pulls, free, paid: pulls - free, entries: rows.length, tops, topCount: tops.length,
      upCount: tops.filter(it => it.pickup).length, forcedTops: tops.filter(it => it.fixed).length,
      offRate: rows.reduce((s, r) => s + r.offRate, 0),
      cost: [...cost].map(([name, count]) => ({ name, count })).sort((a, b) => b.count - a.count),
      top, up, first: Number.isFinite(first) ? first : null, last: last || null, ...extra,
    };
  }

  const fallbackPool = (id, log) => ({ id, name: `卡池 #${id}`, type: log?.gachaType, missing: true });

  function analyze(data, opts = {}) {
    if (!data || data.kind !== 'gacha-log' || !Array.isArray(data.logs)) return { available: false, reason: '还没有招募记录' };
    // 时间统一按毫秒比：游戏 LogTime / 日程 StartTime、EndTime 是毫秒，旧样例是秒，toMs 两种都认
    const nowMs = toMs(opts.now) ?? Date.now();
    const pools = data.pools ?? {};
    const poolOf = (id, log) => pools[id] ?? pools[String(id)] ?? fallbackPool(id, log);
    const logs = data.logs.map(log => readLog(log, poolOf(log.group, log)));
    const order = orderLogs(logs, data.active);                 // 新的在前；同一秒的免费抽按请求里的先后

    // 保底链：同一张保底表下同类卡池的每一抽连起来数（含每日免费抽），每个彩隔了几抽、现在垫了几抽都以它为准
    const chains = new Map();
    for (const r of logs) {
      r.chain = chainKey(r.pool, r.type, r.group);
      if (!chains.has(r.chain)) chains.set(r.chain, { key: r.chain, shared: r.chain[0] === 'f', type: r.type, rows: [] });
      chains.get(r.chain).rows.push(r);
    }
    for (const c of chains.values()) { c.timeline = timelineOf(c.rows); c.groups = new Set(c.rows.map(r => r.group)); }
    // 某个卡池自己的时间线：从所在的链里挑出本池的彩（间隔是链上的间隔）；共用的链「已垫」不属于哪一个卡池，这里不给
    const poolTimeline = (group, pick = () => true) => {
      const c = [...chains.values()].find(x => x.groups.has(group));
      if (!c) return { nodes: [], blocks: [], pending: 0, pendingLuck: null, rate: null, scale: 100, shared: false };
      const nodes = c.timeline.nodes.filter(nd => nd.group === group && pick(nd));
      const own = !c.shared;
      return { nodes, blocks: blocksOf(nodes), pending: own ? c.timeline.pending : 0, pendingLuck: own ? c.timeline.pendingLuck : null, rate: c.timeline.rate, scale: c.timeline.scale, shared: c.shared };
    };

    // 按卡池汇总（同一卡池编号复刻也合在一起）
    const byGroup = new Map();
    for (const r of logs) { if (!byGroup.has(r.group)) byGroup.set(r.group, []); byGroup.get(r.group).push(r); }
    const poolStats = [...byGroup].map(([group, rows]) => {
      const pool = poolOf(group, rows[0]);
      return { group, pool, type: poolType(pool, rows[0]), rate: topRate(pool), rateUp: upRate(pool), ...statsOf(rows), timeline: poolTimeline(group) };
    }).sort((a, b) => (b.last ?? 0) - (a.last ?? 0));

    // 当期卡池：同步时游戏里开着的；按开始 / 结束时间截出这一期的记录
    const seen = new Set();
    const active = (data.active ?? []).filter(a => {
      if (seen.has(a.group)) return false;
      seen.add(a.group);
      if (/不使用/.test(poolOf(a.group).name ?? '')) return false;          // 表里标「（不使用）」的日程，游戏界面也不显示
      const startMs = toMs(a.start), endMs = toMs(a.end);
      return !(endMs && endMs < nowMs) && !(startMs && startMs > nowMs);
    }).map(a => {
      const pool = poolOf(a.group), type = poolType(pool);
      const startMs = toMs(a.start), endMs = toMs(a.end);
      const rows = logs.filter(r => r.group === a.group && (!startMs || r.ms >= startMs) && (!endMs || r.ms <= endMs));
      const pityMax = pool.pityMax ?? {}, pityNow = pool.pityNow ?? {};
      const tenCount = pool.ten?.count || 10;
      // 与游戏 GachaFixedInfoButton 一样：保底抽数大于一次十连时才算「保底进度」
      // 保底计数是几个卡池共用的：服装池只看服装保底，装备池只看装备保底
      const own = k => (type !== 1 || k[0] === 'c') && (type !== 2 || k[0] === 'e');
      const pity = Object.keys(FIXED).filter(k => pityMax[k] > tenCount && own(k)).map(k => ({ key: k, name: FIXED[k], max: pityMax[k], now: pityNow[k] ?? 0 }));
      return {
        ...a, pool, type, rate: topRate(pool), rateUp: upRate(pool), pity, chain: chainKey(pool, type, a.group),
        startMs, endMs, leftDays: endMs ? (endMs - nowMs) / 86400000 : null,
        exchangeLeft: pool.exchange > 0 && Number.isFinite(pool.points) ? Math.max(0, pool.exchange - pool.points) : null,
        ...statsOf(rows), timeline: poolTimeline(a.group, nd => (!startMs || nd.ms >= startMs) && (!endMs || nd.ms <= endMs)),
        allRows: logs.filter(r => r.group === a.group).length,
      };
    }).sort((a, b) => (b.pool.pickup > 0) - (a.pool.pickup > 0) || (a.type === 1 ? 0 : 1) - (b.type === 1 ? 0 : 1) || (a.endMs ?? Infinity) - (b.endMs ?? Infinity));

    // 页面「出彩记录」两页各看哪条链：当期 UP 池所在的那条（保底表共用的）；没有当期 UP 池就取这一类里抽数最多的
    const mainChain = type => {
      const key = active.find(x => x.type === type && x.pool.pickup > 0 && chains.has(x.chain))?.chain
        ?? active.find(x => x.type === type && x.pool.fixedId > 0 && chains.has(x.chain))?.chain
        ?? [...chains.values()].filter(c => c.type === type).sort((x, y) => y.rows.length - x.rows.length)[0]?.key;
      const c = key ? chains.get(key) : null;
      if (!c) return null;
      // 游戏自己的保底计数（当期卡池里同一条链的任意一个都一样）：和记录里数出来的「已垫」对一下，差几抽就是漏了几抽没同步到
      const pity = active.filter(x => x.chain === key).flatMap(x => x.pity).find(k => k.key === (type === 2 ? 'eUR' : 'c5')) ?? null;
      return { key, shared: c.shared, type, rows: c.rows, timeline: c.timeline, pity, ...statsOf(c.rows) };
    };

    // 总评：服装池 / 装备池分开
    const costumeRows = logs.filter(r => r.type === 1), equipRows = logs.filter(r => r.type === 2);
    const overall = {
      costume: statsOf(costumeRows, { label: '服装池' }),
      equip: statsOf(equipRows, { label: '装备池' }),
      all: statsOf(logs, { label: '全部' }),
    };

    // 生涯统计：服务器累计的每类抽数（含保底给的，和游戏「招募记录 → 概率」页同源）
    const lifetime = (data.totals ?? []).map(t => {
      const costume = t.logType <= 1, pickup = t.logType % 2 === 0;
      const counts = costume ? [t.c5p, t.c5, t.c4, t.c3] : [t.e54p, t.e54, t.e53, t.e44, t.e43, t.e42, t.e34, t.e33, t.e32];
      const n = counts.reduce((s, v) => s + (Number(v) || 0), 0);
      const top = costume ? (t.c5p || 0) + (t.c5 || 0) : (t.e54p || 0) + (t.e54 || 0);
      const up = costume ? t.c5p || 0 : t.e54p || 0;
      const same = Object.values(pools).filter(p => poolType(p) === (costume ? 1 : 2) && (p.pickup > 0) === pickup && !p.ticket);
      const rate = median(same.map(topRate).filter(v => v != null));
      const rUp = pickup ? median(same.map(upRate).filter(v => v != null)) : null;
      const s = summarize([{ n, k: top, p: rate }]);
      return { logType: t.logType, name: LOG_TYPE[t.logType] ?? `类型 ${t.logType}`, costume, pickup, n, top, up, rate, rateUp: rUp, actual: n > 0 ? top / n : null, ...s, raw: t };
    }).filter(x => x.n > 0);

    const earliest = logs.length ? logs[logs.length - 1].ms : null;
    return {
      available: true, at: data.at, assistant: data.assistant, firstAt: data.firstAt, serverLogs: data.serverLogs ?? null,
      mileage: data.mileage, equipMileage: data.equipMileage, logs, pools: poolStats, active, overall, lifetime, earliest,
      pullCount: logs.reduce((s, r) => s + r.pulls, 0),
      order, chains: { costume: mainChain(1), equip: mainChain(2) },
    };
  }

  function median(list) {
    if (!list.length) return null;
    const s = [...list].sort((a, b) => a - b);
    return s.length % 2 ? s[(s.length - 1) / 2] : (s[s.length / 2 - 1] + s[s.length / 2]) / 2;
  }
  const fmt = (v, d = 2) => Number.isFinite(v) ? String(+v.toFixed(d)) : '—';
  const pct = (v, d = 1) => Number.isFinite(v) ? `${fmt(v * 100, d)}%` : '—';
  // 显示用：服装「角色·服装名」，装备「装备名」
  const itemLabel = it => it ? (it.type === 11 && it.char && it.name && !it.name.includes(it.char) ? `${it.char}·${it.name}` : it.name || `${it.type === 10 ? '装备' : '服装'} #${it.id}`) : '';
  // 星级档：服装 5/4/3；装备按品级 UR 4 / SR 3 / R 2 映射到同一套颜色
  const tierOf = it => !it ? 0 : it.type === 10 ? ({ 4: 5, 3: 4, 2: 3 }[it.egrade] ?? 0) : (it.grade ?? 0);
  const gradeText = it => !it ? '' : it.type === 10 ? `${it.grade ? `${it.grade}★角色 ` : ''}${{ 4: 'UR', 3: 'SR', 2: 'R' }[it.egrade] ?? ''}` : it.grade ? `${it.grade}★` : '';

  // ---------- 这期抽不抽（只看当期卡池；攻略没写下期卡池的开放时间，不猜下期） ----------
  // 依据四样：① 攻略库最新的「抽卡规划」文章（GameKee，如 YUI《3.5周年版本抽卡规划》）里每件服装的建议「抽到+3」「+1够用」「不抽或+3」「必开图鉴」；
  // ② wiki 抽取标签与投入建议（data/part*.js 第 10、11 列）；③ 近期轴：本期魔兽 / 会战 / 挑战攻略的轴缺这件（bd2-axis.js），
  // 近期魔兽攻略的阵容在用这件（captures/guides/gear-prefs.js 的 monster）；④ 资源：账号快照的钻石、这个卡池能用的招募券（助手写的 tickets）、兑换点数。
  const textOf = node => {
    const out = [];
    const walk = n => {
      if (!n || typeof n !== 'object') return;
      if (Array.isArray(n)) { n.forEach(walk); return; }
      if (typeof n.text === 'string') out.push(n.text);
      for (const v of Object.values(n)) if (v && typeof v === 'object') walk(v);
    };
    walk(node);
    return out.join('').replace(/﻿/g, '').trim();
  };

  // 「抽到+3」→ 最低 +3；「+1，+4」→ 先 +1、目标 +4；「必开图鉴」「抽一只」→ +0（有一件就行）；「不抽或+3」→ 可不抽，抽就到 +3
  function planTarget(text) {
    const t = String(text ?? '').replace(/\s/g, '');
    const nums = [...t.matchAll(/\+(\d)/g)].map(m => +m[1]);
    const collect = /图鉴|一只|一件/.test(t);
    const min = nums.length ? Math.min(...nums) : collect ? 0 : null;
    return { min, goal: nums.length ? Math.max(...nums) : min, optional: /不抽|可不抽|随意|看需求|看喜好/.test(t), strong: /必|抽到|至少|最好/.test(t) };
  }

  // 攻略文章（captures/guides/lib/a-<id>.json）→ 第一个带服装链接的「抽卡规划」块。服装链接形如 gamekee.com/zsca2/626508?tab=fzpc&style=style2 → wiki 编号 626508-2
  const PLAN_LINK = /\/(\d+)\?[^#]*?style=style(\d+)/;
  function parsePlan(article) {
    const nodes = article?.contentNodes;
    if (!Array.isArray(nodes)) return null;
    let heading = '', found = null;
    const visit = n => {
      if (found || !n || typeof n !== 'object') return;
      if (Array.isArray(n)) { for (const x of n) visit(x); return; }
      if (/^header\d$/.test(n.type ?? '') && !heading) heading = textOf(n.children);
      if (n.type === 'relation-info' && /抽卡|抽取/.test(n.data?.title ?? '')
        && (n.data.list ?? []).some(l => (l.content ?? []).some(c => PLAN_LINK.test(c.jumpHref ?? '')))) { found = n.data; return; }
      for (const v of Object.values(n)) if (v && typeof v === 'object') visit(v);
    };
    visit(nodes);
    if (!found) return null;
    const items = [];
    for (const l of found.list ?? []) {
      const group = textOf(l.title);
      for (const c of l.content ?? []) {
        const m = String(c.jumpHref ?? '').match(PLAN_LINK);
        const advice = String(c.name ?? '').trim();
        if (!m || !advice) continue;
        items.push({ code: `${m[1]}-${Number(m[2])}`, cid: m[1], style: Number(m[2]), advice, group, ...planTarget(advice) });
      }
    }
    const note = (found.list ?? []).flatMap(l => l.other ?? []).map(textOf).join(' ').trim();
    return { id: article.id, title: article.title ?? '', author: article.author ?? '', updatedAt: article.updatedAt ?? null, heading, items, note, byCode: new Map(items.map(x => [x.code, x])) };
  }
  // 攻略库目录（lib/index.json 的 articles）里最新的抽卡规划文章
  const pickPlanArticle = articles => (articles ?? []).filter(a => /抽卡规划|抽卡推荐|抽取规划/.test(`${a.title ?? ''} ${a.category ?? ''}`) && !/新手|萌新|开荒/.test(a.title ?? ''))
    .sort((a, b) => (b.updatedAt ?? 0) - (a.updatedAt ?? 0))[0] ?? null;

  const norm = s => String(s ?? '').replace(/[\s·・\-—「」『』《》()（）!！?？,，.。:：~～]/g, '').replace(/娅/g, '亚').toLowerCase();
  const subseq = (short, long) => { let i = 0; for (const ch of long) if (ch === short[i]) i++; return short.length >= 2 && i === short.length; };
  // 名字相近：相同、互相包含、或等长只差一个字（「卢班希亚」/「卢班西亚」这类译名差异）
  const near = (a, b) => !!a && !!b && (a === b || a.includes(b) || b.includes(a) || (a.length === b.length && a.length >= 3 && [...a].filter((ch, i) => ch !== b[i]).length <= 1));
  const TAG_WEIGHT = t => /必抽/.test(t) && !/必抽\+0/.test(t) ? 5 : /建议抽/.test(t) ? 4 : /可抽|开图鉴|必抽\+0|限定/.test(t) ? 3 : /看需求/.test(t) ? 2 : /慎抽|PVP|糕手|联动/.test(t) ? 1 : 0;
  const MODE_NAME = { fiend: '魔兽', guild: '会战', challenge: '挑战' };

  function walletOf(snapshot) {
    const b = snapshot?.resources?.balances ?? {};
    const stacks = new Map(), names = new Map();
    for (const s of snapshot?.resources?.stacks ?? []) {
      const k = `${s.Type}:${s.Id}`;
      stacks.set(k, (stacks.get(k) ?? 0) + (Number(s.Count) || 0));
      if (s.name && !names.has(k)) names.set(k, s.name);
    }
    const free = Number(b['免费钻石']) || 0, paid = Number(b['付费钻石']) || 0;
    return { ok: !!snapshot, free, paid, diamonds: free + paid, stacks, names, at: snapshot?.capturedAt ?? null };
  }

  // 这个卡池现在能抽几抽：能用的招募券（每张 1 抽）+ 钻石 ÷ 每抽价格（十连价 ÷ 10）。PriceType 3 = 免费钻石（不够再扣付费），2 = 付费钻石
  function budgetOf(pool, wallet) {
    const ids = [...new Set([...(pool.one?.tickets ?? []), ...(pool.ten?.tickets ?? [])])];
    const tickets = ids.map(id => ({ id, count: wallet.stacks.get(`8:${id}`) ?? 0, name: wallet.names.get(`8:${id}`) ?? `招募券 #${id}` }));
    const ticketPulls = tickets.reduce((s, t) => s + t.count, 0);
    const tier = pool.ten?.price > 0 ? pool.ten : pool.one?.price > 0 ? pool.one : null;
    const out = { tickets, ticketPulls, ticketsKnown: !!(pool.one?.tickets || pool.ten?.tickets), perPull: null, currency: null, currencyName: '', currencyPulls: 0, diamond: false };
    if (tier) {
      out.perPull = tier.price / (tier.count || 1);
      const type = tier.priceType;
      out.diamond = type === 2 || type === 3;
      out.currency = type === 3 ? wallet.diamonds : type === 2 ? wallet.paid : wallet.stacks.get(`${type}:${tier.priceId}`) ?? 0;
      out.currencyName = type === 3 ? '钻石' : type === 2 ? '付费钻石' : wallet.names.get(`${type}:${tier.priceId}`) ?? `道具 ${type}-${tier.priceId}`;
      out.currencyPulls = out.perPull > 0 ? Math.floor(out.currency / out.perPull) : 0;
    }
    out.total = out.ticketPulls + out.currencyPulls;
    return out;
  }

  // 每抽攒几点：从这个卡池的记录里算（实测每日免费抽也给点，12-10 的记录里免费单抽都是 1 点），没有记录时用卡池表的 PointCount，再不行按 1
  function pointsPerPull(pool, rows) {
    const paid = (rows ?? []).filter(r => Number(r.point) > 0 && r.pulls > 0);
    const n = paid.reduce((s, r) => s + r.pulls, 0);
    if (n > 0) return paid.reduce((s, r) => s + Number(r.point), 0) / n;
    return pool.pointCount > 0 ? pool.pointCount : 1;
  }

  // 用 n 抽凑够 need 件 UP 的概率：自然出的 ~ 二项(n, p)，加上兑换（现有 pts 点，每抽 pp 点，每 cost 点换 1 件）
  function reachProb(need, n, p, pts, cost, pp) {
    if (need <= 0) return 1;
    const sparks = cost > 0 ? Math.floor(((pts || 0) + n * pp) / cost) : 0;
    const k = need - sparks;
    if (k <= 0) return 1;
    if (!(p > 0) || n <= 0) return 0;
    return Math.max(0, Math.min(1, 1 - luckOf([{ n, p }], k).below));
  }
  // 凑够 need 件：保底要几抽（全靠兑换），一半把握要几抽
  function pullsFor(need, p, pts, cost, pp) {
    if (need <= 0) return { sure: 0, half: 0 };
    const sure = cost > 0 ? Math.max(0, Math.ceil((need * cost - (pts || 0)) / pp)) : null;
    let lo = 0, hi = sure ?? 5000;
    if (reachProb(need, hi, p, pts, cost, pp) < 0.5) return { sure, half: null };
    while (lo < hi) { const mid = (lo + hi) >> 1; if (reachProb(need, mid, p, pts, cost, pp) >= 0.5) hi = mid; else lo = mid + 1; }
    return { sure, half: lo };
  }

  // 建议用到的上下文：账号快照、wiki 表、攻略规划、近期魔兽阵容、本期选轴结果
  // axisPicks: [{ mode, guide:{title}, results:[bd2-axis.js check 结果] }]；outfitMatch: bd2-outfit.js matchSnapshot 结果（code → 快照服装）
  function adviceContext({ snapshot, rows, plan, prefs, axisPicks, outfitMatch, cidNames } = {}) {
    const owned = new Map((snapshot?.costumes ?? []).map(c => [Number(c.Id), Math.max(0, Math.min(5, Number(c.Level) || 0))]));
    const ownedGear = new Map();
    for (const g of snapshot?.gear ?? []) ownedGear.set(Number(g.Id), (ownedGear.get(Number(g.Id)) ?? 0) + 1);
    const chars = new Map((snapshot?.characters ?? []).map(c => [norm(c.name), c]));
    const byCode = new Map(), byRole = new Map();
    for (const r of rows ?? []) {
      byCode.set(`${r[15]}-${r[16]}`, r);
      const k = norm(r[0]);
      if (!byRole.has(k)) byRole.set(k, []);
      byRole.get(k).push(r);
    }
    const codeById = new Map();
    for (const [code, o] of Object.entries(outfitMatch?.outfits ?? {})) if (o?.Id != null) codeById.set(Number(o.Id), code);
    function codeOf(pool) {
      if (!(pool?.pickup > 0) || poolType(pool) === 2) return null;
      const known = codeById.get(Number(pool.pickup));
      if (known) return { code: known, row: byCode.get(known) ?? null };
      const role = norm(pool.pickupChar), name = norm(pool.pickupName);
      let list = byRole.get(role);
      if (!list && role) for (const [k, l] of byRole) if (near(k, role)) { list = l; break; }
      list = list ?? [];
      const hit = name ? (list.find(r => norm(r[4]) === name)
        ?? list.find(r => { const s = norm(r[4]); return s.includes(name) || name.includes(s); })
        ?? list.find(r => { const s = norm(r[4]); return name.length < s.length ? subseq(name, s) : subseq(s, name); })) : null;
      if (hit) return { code: `${hit[15]}-${hit[16]}`, row: hit };
      // wiki 表没收录（新服装）：角色编号 + 服装序号（游戏服装 Id = 角色号 × 100 + 序号，与 GameKee 序号多数一致）
      const cid = list[0] ? String(list[0][15]) : Object.entries(cidNames ?? {}).find(([, n]) => near(norm(n), role))?.[0];
      return cid ? { code: `${cid}-${Number(pool.pickup) % 100}`, row: null, guess: true } : null;
    }
    // 本期轴里缺这件 / 缺这名角色
    function axisNeeds(code) {
      if (!code) return [];
      const cid = code.split('-')[0], out = [];
      for (const p of axisPicks ?? []) for (const r of p.results ?? []) {
        if (r.status !== 'blocked') continue;
        const hit = r.blockers.find(b => (b.kind === 'costume' && b.code === code) || (b.kind === 'char' && b.cid === cid));
        if (!hit) continue;
        const only = r.blockers.length === 1;
        const what = hit.kind === 'char' ? (hit.code === code ? `缺角色 ${hit.name}，这件正是轴里用的` : `缺角色 ${hit.name}（轴里用的是另一套服装）`) : '缺这件';
        out.push({ strong: only && (hit.kind === 'costume' || hit.code === code), text: `${MODE_NAME[p.mode] ?? p.mode}《${String(p.guide?.title ?? '').slice(0, 24)}》「${String(r.title ?? '').replace(/\s+/g, ' ').slice(0, 20)}」${what}${only ? '，只差这一样' : `，还缺另外 ${r.blockers.length - 1} 样`}` });
      }
      return out.sort((a, b) => b.strong - a.strong);
    }
    // 近期魔兽攻略的阵容里用这件（游戏服装 Id 直接对）
    function monsterUse(costumeId) {
      const entry = prefs?.monster?.[String(Math.floor(Number(costumeId) / 100))];
      const c = entry?.costumes?.[String(costumeId)];
      return c ? { n: c.n, level: c.level, name: c.name, articles: entry.articles, lineups: entry.lineups } : null;
    }
    return { snapshot, wallet: walletOf(snapshot), plan, owned, ownedGear, chars, byCode, codeOf, axisNeeds, monsterUse, prefs };
  }

  const ADVICE = { pull: ['抽', 'good'], try: ['量力抽', 'warn'], maybe: ['可抽可不抽', ''], done: ['不用再抽', 'good'], skip: ['不抽', ''], save: ['先存着', 'warn'], ticket: ['用券', 'good'], none: ['不花钻石', ''] };
  const advice = (kind, text, extra = {}) => ({ kind, label: ADVICE[kind][0], cls: ADVICE[kind][1], text, reasons: [], ...extra });
  const lv = l => l < 0 ? '未拥有' : `+${l}`;
  // 有 level 级时还要几件才到 target：没有时要 target + 1 件（第一件是 +0）
  const copiesTo = (level, target) => target == null ? 0 : Math.max(0, level < 0 ? target + 1 : target - level);

  // 没有 UP 的卡池：券池看手上有没有对应的券；其余不花钻石（每天免费一抽只有 UP 池有）
  function noUpAdvice(pool, budget) {
    if (pool.ticket) {
      const have = budget.tickets.filter(t => t.count > 0);
      return have.length
        ? advice('ticket', `券池：手上有 ${have.map(t => `${t.name} ${t.count} 张`).join('、')}，可以去抽`, { budget })
        : advice('none', '券池：只能用对应的招募券抽，你现在没有这种券', { budget });
    }
    return advice('none', `没有 UP：不花钻石${pool.one?.freeDay > 0 ? '（每天的免费一抽照用）' : ''}`, { budget });
  }

  function adviseCostume(a, ctx) {
    const pool = a.pool;
    const budget = budgetOf(pool, ctx.wallet);
    if (!(pool.pickup > 0)) return noUpAdvice(pool, budget);
    const level = ctx.owned.has(Number(pool.pickup)) ? ctx.owned.get(Number(pool.pickup)) : -1;
    const m = ctx.codeOf(pool);
    const item = m ? ctx.plan?.byCode?.get(m.code) : null;
    const row = m?.row ?? (m ? ctx.byCode.get(m.code) : null);
    const tag = row?.[10] ?? '', tw = TAG_WEIGHT(tag), wiki = row ? planTarget(row[11]) : null;
    const axis = ctx.axisNeeds(m?.code), mon = ctx.monsterUse(pool.pickup);
    const reasons = [];
    if (item) reasons.push(`攻略《${ctx.plan.title}》${ctx.plan.author ? `（${ctx.plan.author}）` : ''}：「${item.advice}」`);
    if (row) reasons.push(`wiki：${tag || '没有抽取标签'}${row[5] ? ` · 综合 ${row[5]}` : ''}${row[7] && row[7] !== '-' ? ` · BOSS ${row[7]}` : ''}${row[11] ? ` · 投入「${row[11]}」` : ''}`);
    else if (m?.guess || !m) reasons.push('wiki 表没收录这件（新服装），只看攻略和近期轴');
    for (const x of axis.slice(0, 3)) reasons.push(`本期轴：${x.text}`);
    if (axis.length > 3) reasons.push(`另有 ${axis.length - 3} 条本期轴也缺`);
    if (mon) reasons.push(`近期魔兽攻略 ${mon.n} 个阵容用这件（作者 +${mon.level}）`);
    reasons.push(`你现在：${lv(level)}`);

    // 目标：攻略规划优先，其次 wiki 投入建议；只有轴在用时至少要有一件
    let target = null, goal = null, from = '';
    if (item && item.min != null) { target = item.min; goal = item.goal; from = '攻略'; }
    else if (wiki?.min != null && tw >= 2) { target = wiki.min; goal = wiki.goal; from = 'wiki'; }
    const strongAxis = axis.some(x => x.strong) || (mon?.n ?? 0) >= 2;
    if (target == null && (axis.length || mon)) { target = 0; goal = 0; from = '近期轴'; }
    let want = item ? (item.optional ? 'maybe' : 'want') : tw >= 4 ? 'want' : strongAxis ? 'want' : (tw >= 2 || axis.length || mon) ? 'maybe' : 'no';
    if (want === 'maybe' && strongAxis && level < 0) want = 'want';
    const base = { budget, level, target, goal, from, code: m?.code ?? null, reasons };
    if (want === 'no') return advice('skip', '攻略、wiki、本期轴都没提到这件：不抽，钻石留给要用的', base);
    if (target == null) { target = 0; goal = goal ?? 0; }
    if (goal == null || goal < target) goal = target;
    base.target = target; base.goal = goal;
    if (level >= goal) return advice('done', `已有 ${lv(level)}，到了${from}建议的${goal === 0 ? '「有一件就行」' : ` +${goal}`}`, base);

    const p = upRate(pool) ?? 0, cost = pool.exchange > 0 ? pool.exchange : 0, pts = Number(pool.points) || 0;
    const pp = pointsPerPull(pool, a.rows);
    const n = budget.total;
    const needMin = copiesTo(level, target), needGoal = copiesTo(level, goal);
    const toMin = pullsFor(needMin, p, pts, cost, pp), toGoal = pullsFor(needGoal, p, pts, cost, pp);
    const probMin = reachProb(needMin, n, p, pts, cost, pp), probGoal = reachProb(needGoal, n, p, pts, cost, pp);
    Object.assign(base, { needMin, needGoal, toMin, toGoal, probMin, probGoal, pp, p, cost, pts });
    const sureText = (t, need, lvTo) => t.sure != null ? `到 +${lvTo} 保底要 ${t.sure} 抽${t.half != null && t.half < t.sure ? `、一半把握 ${t.half} 抽` : ''}` : `到 +${lvTo} 还要 ${need} 件，没有兑换保底${t.half != null ? `，一半把握要 ${t.half} 抽` : ''}`;
    const goalText = needGoal > needMin ? `；想到 +${goal}：${sureText(toGoal, needGoal, goal)}${toGoal.sure != null && n >= toGoal.sure ? '，资源也够' : `，现有资源把握 ${pct(probGoal, 0)}`}` : '';

    if (needMin === 0) {
      return advice('maybe', `已有 ${lv(level)}，到了最低线 +${target}${goalText}`, base);
    }
    if (want === 'maybe') {
      const enough = toMin.sure != null && n >= toMin.sure;
      return advice('maybe', `${item ? `攻略写「${item.advice}」` : '不是刚需'}：${enough ? `资源够保底（${sureText(toMin, needMin, target)}，你有 ${n} 抽），想要就抽` : `${sureText(toMin, needMin, target)}，你有 ${n} 抽，把握 ${pct(probMin, 0)}`}`, base);
    }
    if (n <= 0) return advice('save', `想抽，但钻石和能用的招募券都不够一抽（${sureText(toMin, needMin, target)}）`, base);
    if (toMin.sure != null && n >= toMin.sure) return advice('pull', `抽：${sureText(toMin, needMin, target)}，你有 ${n} 抽，够保底${goalText}`, base);
    if (probMin >= 0.5) return advice('try', `量力抽：你有 ${n} 抽，到 +${target} 的把握 ${pct(probMin, 0)}（${sureText(toMin, needMin, target)}）；出了就停`, base);
    return advice('try', `资源只够 ${n} 抽，到 +${target} 的把握只有 ${pct(probMin, 0)}（${sureText(toMin, needMin, target)}）：抽到出 UP 就停，或者等攒够再抽`, base);
  }

  function adviseEquip(a, ctx) {
    const pool = a.pool;
    const budget = budgetOf(pool, ctx.wallet);
    if (!(pool.pickup > 0)) return noUpAdvice(pool, budget);
    const reasons = [];
    const base = { budget, reasons };
    const have = ctx.ownedGear.get(Number(pool.pickup)) ?? 0;
    if (have > 0) return advice('done', `已有这件专武（${have} 件）`, base);
    const ch = pool.pickupChar ? ctx.chars.get(norm(pool.pickupChar)) ?? [...ctx.chars.values()].find(c => near(norm(c.name), norm(pool.pickupChar))) : null;
    if (pool.pickupChar && !ch) return advice('skip', `没有角色 ${pool.pickupChar}，专武用不上：不抽`, base);
    const note = ctx.plan?.note ?? '';
    const named = !!pool.pickupChar && /专武/.test(note) && note.split(/[，,、。；;：:\s]+/).some(s => /专武/.test(s) && near(norm(s.replace(/专武|值得|抽取|的是|是/g, '')), norm(pool.pickupChar)));
    if (named) reasons.push(`攻略《${ctx.plan.title}》点名值得抽这名角色的专武`);
    if (/10%/.test(note)) reasons.push('攻略：专武比 UR4 通用装备伤害高约 10%，不影响吃低保，酌情抽');
    const entry = ch ? ctx.prefs?.monster?.[String(ch.UniqueCharId)] : null;
    if (entry) reasons.push(`近期魔兽攻略 ${entry.articles} 篇、${entry.lineups} 个阵容用到 ${ch.name}`);
    const p = upRate(pool) ?? 0, cost = pool.exchange > 0 ? pool.exchange : 0, pts = Number(pool.points) || 0, pp = pointsPerPull(pool, a.rows);
    const to = pullsFor(1, p, pts, cost, pp), n = budget.total, prob = reachProb(1, n, p, pts, cost, pp);
    Object.assign(base, { toMin: to, probMin: prob, needMin: 1, pp, p, cost, pts });
    const line = `${to.sure != null ? `保底要 ${to.sure} 抽` : '没有兑换保底'}，你有 ${n} 抽${to.sure != null && n >= to.sure ? '，够' : `，把握 ${pct(prob, 0)}`}`;
    if (named) return advice('maybe', `攻略点名的专武：${line}`, base);
    if ((entry?.lineups ?? 0) >= 2) return advice('maybe', `角色近期常用，但专武不影响低保：资源宽裕再抽（${line}）`, base);
    return advice('skip', '攻略没点名、近期轴也少用这名角色：不抽', base);
  }

  // 当期卡池逐个给建议；同用钻石的「抽」加起来要是超过钻石，提示先抽哪个
  function advise(analysis, ctx) {
    if (!analysis?.available) return null;
    const items = analysis.active.filter(a => !a.stepUp).map(a => {
      const rows = analysis.logs.filter(r => r.group === a.group);
      const x = { ...a, rows };
      return { active: a, ...(a.type === 2 ? adviseEquip(x, ctx) : adviseCostume(x, ctx)) };
    });
    const want = items.filter(x => x.kind === 'pull' && x.budget?.diamond && x.budget.perPull > 0 && x.toMin?.sure > 0);
    const needDiamonds = want.reduce((s, x) => s + Math.max(0, x.toMin.sure - x.budget.ticketPulls) * x.budget.perPull, 0);
    const conflict = want.length > 1 && needDiamonds > ctx.wallet.diamonds ? { needDiamonds, have: ctx.wallet.diamonds, order: want.map(x => x.active.pool.name) } : null;
    return { items, wallet: ctx.wallet, plan: ctx.plan, conflict };
  }

  const api = {
    analyze, luckOf, summarize, verdictOf, gapLuck, timelineOf, orderLogs, chainKey, topRate, upRate, isTop, itemLabel, tierOf, gradeText, toMs, fmt, pct, POOL_TYPE, BUY, LOG_TYPE, FIXED,
    planTarget, parsePlan, pickPlanArticle, walletOf, budgetOf, reachProb, pullsFor, adviceContext, advise, ADVICE,
  };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Gacha = api;
})(globalThis);
