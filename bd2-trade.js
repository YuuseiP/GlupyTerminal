// 跑商分析：出售日历、今天卖什么（扣保留量）、料理利润、各图能拿到的料理材料。
// 数据：游戏内助手写的 captures/account/trade-data.json（插件 0.1.20 起，tools/TradeData.cs）；只读游戏表和内存，进游戏才刷新。
// 口径（客户端 2.41.13 逆向，见 docs/planner/trade-daily-plan.md §3「A 阶段结论」）：
//   出售价 = 单价 PriceCount × 倍率 / 100；出售日当天、在指定那家店，倍率 = 100 + HighPremiumRate；其余日子每家店每天随机，
//   落在 [100 − DiscountRate, 100 + PremiumRate]，要服务器当天种子 ShopRandSeed（开过一次商店才有）才能算。
//   日期以游戏服务器时钟 Now().Day 为准（data.serverDay），不按本机日期。
(function (root) {
  'use strict';

  const CAT = { dish: '料理', ingredient: '食材', slime: '史莱姆', contract: '招募契约书', 'gear-mat': '装备材料', crystal: '魔晶', resource: '其他材料', 'food-other': '其他食物', other: '其他' };
  // 默认只卖料理和食材；史莱姆、契约书、装备材料等是账号资源，玩家在页面上打开才卖
  const DEFAULT_SELL = { dish: true, ingredient: true, slime: false, contract: false, 'gear-mat': false, crystal: false, resource: false, 'food-other': false, other: false };
  const ACQUIRE = ['普通宝箱', '隐藏宝箱', '特殊宝箱', '普通调查物', '特殊调查物', '可破坏物', '战斗奖励', '偷窃'];
  // 契约书三档，10 本低档合 1 本高一档，1 本最高档招募 1 个 5 星（对方 asset_keep.py 的规则，未在客户端核实）
  const CONTRACT_TOP = 100, CONTRACT_MID = 10;

  const key = (type, id) => `${type}:${id}`;
  const num = v => (Number.isFinite(+v) ? +v : 0);

  function index(data) {
    const shops = new Map((data?.shops ?? []).map(s => [s.id, s]));
    const packs = new Map((data?.packs ?? []).map(p => [p.id, p]));
    const sellByItem = new Map();
    for (const s of data?.sell ?? []) if (s.listed) sellByItem.set(key(s.type, s.itemId), s);
    return { shops, packs, sellByItem };
  }

  function shopLabel(ix, id) {
    const s = ix.shops.get(id);
    if (!s) return `商店 ${id}`;
    const pack = ix.packs.get(s.packId);
    const where = pack?.tag || s.pack || `卡带 ${s.packId}`;
    return s.npc ? `${where} · ${s.npc}` : where;
  }

  const highPrice = s => Math.floor(num(s.price) * (100 + num(s.highRate)) / 100);

  // 本月出售日历：按出售日分组（1～31，没有出售日的不列）
  function calendar(data) {
    const ix = index(data);
    const days = new Map();
    for (const s of data?.sell ?? []) {
      if (!s.listed || !(s.highDay > 0)) continue;
      if (!days.has(s.highDay)) days.set(s.highDay, []);
      days.get(s.highDay).push({ ...s, shopName: shopLabel(ix, s.highShop), high: highPrice(s), catName: CAT[s.category] ?? s.category });
    }
    return [...days.entries()].sort((a, b) => a[0] - b[0]).map(([day, items]) => ({ day, items: items.sort((a, b) => b.high * b.owned - a.high * a.owned || a.id - b.id) }));
  }

  // 月历网格（周一开头）：dateStr = 服务器日期 yyyy-MM-dd（插件按游戏服务器时钟写，北京时间 23:00 换天）。
  // 返回 { year, month, days（当月天数）, today, weeks: [[{ day } | null ×7], …] }
  function monthGrid(dateStr) {
    const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(String(dateStr ?? ''));
    const now = new Date();
    const year = m ? +m[1] : now.getFullYear(), month = m ? +m[2] : now.getMonth() + 1, today = m ? +m[3] : now.getDate();
    const days = new Date(Date.UTC(year, month, 0)).getUTCDate();
    const lead = (new Date(Date.UTC(year, month - 1, 1)).getUTCDay() + 6) % 7;   // 周一 = 0
    const cells = [...Array(lead).fill(null), ...Array.from({ length: days }, (_, i) => ({ day: i + 1 }))];
    while (cells.length % 7) cells.push(null);
    const weeks = [];
    for (let i = 0; i < cells.length; i += 7) weeks.push(cells.slice(i, i + 7));
    return { year, month, days, today, weeks };
  }

  // 出售设置里这件会不会卖：{ sell, why }。原材料开关关着时只卖料理成品；手上没有 / 保留量全留也标出来
  function sellVerdict(item, settings = {}) {
    const cats = sellCatsOf(settings);
    const raw = !!num(settings?.sellRaw);
    if (item.category !== 'dish' && !raw) return { sell: false, why: '原材料不卖' };
    if (!cats[item.category]) return { sell: false, why: '分类没开' };
    const keep = num(settings?.keep?.[key(item.type, item.itemId)]);
    if (num(item.owned) <= 0) return { sell: false, why: '没有' };
    if (keep >= num(item.owned)) return { sell: false, why: `全留（保留 ${keep}）` };
    return { sell: true, why: keep > 0 ? `会卖（留 ${keep}）` : '会卖' };
  }

  // 契约书：按单价从高到低分三档（档位按表里全部契约书定，手上没有高档时中档不会被当成高档），留够招募 recruits 个 5 星，先留高档；凑不够 = 一本都不卖
  function contractKeep(rows, recruits) {
    const tiers = [...new Set(rows.map(r => num(r.price)))].sort((a, b) => b - a);
    const worthOf = r => [CONTRACT_TOP, CONTRACT_MID, 1][Math.min(2, tiers.indexOf(num(r.price)))];
    const total = rows.reduce((s, r) => s + num(r.owned) * worthOf(r), 0);
    let need = Math.max(0, Math.floor(num(recruits))) * CONTRACT_TOP;
    const keep = new Map();
    if (total <= need) { for (const r of rows) keep.set(r.id, num(r.owned)); return { keep, short: need > total }; }
    for (const r of [...rows].sort((a, b) => worthOf(b) - worthOf(a))) {
      const w = worthOf(r);
      const n = Math.min(num(r.owned), Math.ceil(need / w));
      keep.set(r.id, n);
      need = Math.max(0, need - n * w);
    }
    return { keep, short: false };
  }

  // 料理分配：做满（主人 12-19 经主控：「做料理用的都是对应吸收的或者购买的素材, 也算是免费的, 因为卖掉成品菜赚的更多」；插件 TradeRunner.TradeCookAlloc 同一套）
  // ① 候选：学会了（料理天赋最高等级 ≥ 配方等级；没体检数据时当学会了）、成品在出售表里且那一类开着出售（cook.list 写了就只看清单）；
  // ② 每份利润 = 成品出售日价 × 产出数 − 素材出售日价 × 用量；≤ 0 不做；天赋神药存货够的份数按免费（主人：天赋神药算免费资源），
  //    超出存货、要拿金币补买药的份数，每份利润还要再减 CatalystValue × 药价，不赚就停在存货够的份数；
  // ③ 按每份利润从高到低分素材：先用背包的；cook.on 且 cook.buy 时把商人今天还能买的量（限购剩余，不限购算无限）算进可得量，
  //    补买部分按商人最贵可能价算、补买后每份还赚才补；④ 份数 = 最紧缺素材卡住的份数，cook.max > 0 时封顶，素材全能无限买时按单次上限封顶。
  // 终端不知道哪些商人地图上去得了（插件 TradeShopReachable），这里按全部金币店算，可能比插件多算一点能买的量
  function cookAlloc(data, settings = {}) {
    const out = [];
    const cook = settings.cook ?? {};
    const sellCats = sellCatsOf(settings);
    const ix = index(data);
    const t = talents(data);
    const cookRow = t.known ? t.rows.find(r => num(r.classType) === 7) : null;
    const mine = (cookRow?.holders ?? []).filter(h => h.owned).sort((a, b) => num(b.level) - num(a.level));
    const level = !t.known ? Infinity : (mine.length ? num(mine[0].level) : 0);
    if (level <= 0) return out;
    const catalyst = mine.length ? num(mine[0].catalyst) : 0;
    const once = mine.length ? num(mine[0].values?.[1]) : 0;
    const potions = (data?.products ?? []).filter(p => num(p.type) === 12 && num(p.priceType) === 4 && num(p.price) > 0).map(p => num(p.price) / Math.max(1, num(p.unit)));
    const potion = (potions.length ? Math.min(...potions) : 0) * catalyst;
    // 天赋神药存货（trade-data.crystal，插件 0.1.26 起）够的份数按免费算，超出要拿金币买的按金币价；没有这个字段当够用
    const floor = Math.max(0, num(settings.crystalFloor ?? PLAN_DEFAULT.crystalFloor));
    let stock = !(catalyst > 0) || data?.crystal == null || num(data.crystal) < 0 ? Infinity : Math.floor(Math.max(0, num(data.crystal) - floor) / catalyst);
    const listed = new Map((Array.isArray(cook.list) ? cook.list : []).map(x => [num(x.id), Math.max(1, num(x.count ?? 1))]));
    const cap = Math.max(0, num(cook.max ?? PLAN_DEFAULT.cook.max));
    const buyOn = !!cook.on && (cook.buy ?? PLAN_DEFAULT.cook.buy) !== 0 && cook.buy !== false;
    const UNL = 2 ** 40;
    const unitHigh = id => { const s = ix.sellByItem.get(key(5, id)); return s ? highPrice(s) / Math.max(1, num(s.unit)) : 0; };
    const shopBuy = new Map(), left = new Map();
    if (buyOn) for (const p of data?.products ?? []) {
      if (num(p.type) !== 5 || num(p.priceType) !== 4 || !(num(p.price) > 0)) continue;
      const u = Math.ceil(num(p.price) * (100 + num(p.premium)) / 100 / Math.max(1, num(p.unit)));
      if (!shopBuy.has(p.itemId) || u < shopBuy.get(p.itemId)) shopBuy.set(p.itemId, u);
      const n = num(p.buyMax) > 0 ? Math.max(0, num(p.buyMax) - Math.max(0, num(p.bought))) * Math.max(1, num(p.unit)) : UNL;
      left.set(p.itemId, Math.min(UNL, (left.get(p.itemId) ?? 0) + n));
    }
    const bag = new Map();
    for (const r of data?.recipes ?? []) for (const m of r.materials ?? []) if (!bag.has(m.id)) bag.set(m.id, Math.max(0, num(m.owned)));
    const own = id => bag.get(id) ?? 0;
    const cands = [];
    for (const r of data?.recipes ?? []) {
      if (num(r.talentLevel) > level || !(r.materials ?? []).length) continue;
      if (listed.size && !listed.has(num(r.id))) continue;
      const dish = ix.sellByItem.get(key(5, r.resultId));
      if (!dish || !sellCats[dish.category]) continue;
      const value = unitHigh(r.resultId) * Math.max(1, num(r.resultCount));
      const mat = r.materials.reduce((a, m) => a + unitHigh(m.id) * num(m.count), 0);
      const profit = value - mat;
      if (profit > 0) cands.push({ r, dish, value, profit });
    }
    // 每份利润（取整）相同的，先给用的素材里背包存量最多的那道（同插件）
    const stockMax = c => Math.max(0, ...c.r.materials.map(m => own(m.id)));
    cands.sort((a, b) => Math.round(b.profit) - Math.round(a.profit) || stockMax(b) - stockMax(a) || num(a.r.id) - num(b.r.id));
    for (const c of cands) {
      const mats = c.r.materials.map(m => ({ id: m.id, name: m.name, cnt: Math.max(1, num(m.count)) }));
      let kOwn = Infinity, kAll = Infinity, limOwn = '', limAll = '';
      for (const m of mats) {
        const b = shopBuy.has(m.id) ? (left.get(m.id) ?? 0) : 0;
        const ko = Math.floor(own(m.id) / m.cnt), ka = Math.floor(Math.min(UNL, own(m.id) + b) / m.cnt);
        if (ko < kOwn) { kOwn = ko; limOwn = m.name; }
        if (ka < kAll) { kAll = ka; limAll = m.name; }
      }
      // 份数封顶先套上，再拿封顶后的份数判断补买划不划算；超出天赋神药存货的份数按补买后的每份利润减药钱（同插件）
      const capped = (kk, lim) => {
        if (kk >= UNL / 2) { kk = once > 0 ? once : 10000; lim = '单次上限（素材都能无限买）'; }
        if (listed.size && kk > listed.get(num(c.r.id))) { kk = listed.get(num(c.r.id)); lim = '料理清单的份数'; }
        if (cap > 0 && kk > cap) { kk = cap; lim = '份数上限 cook.max'; }
        return [kk, lim];
      };
      let [k, limit] = capped(kOwn, limOwn);
      let unitProfit = c.profit, margin = -1;
      const [kTry, limTry] = capped(kAll, limAll);
      if (kTry > k) {
        let cost = 0;
        for (const m of mats) {
          const enough = own(m.id) >= kTry * m.cnt;
          cost += m.cnt * (enough || !shopBuy.has(m.id) ? unitHigh(m.id) : Math.max(unitHigh(m.id), shopBuy.get(m.id)));
        }
        if (c.value - cost > 0) { k = kTry; limit = limTry; unitProfit = margin = c.value - cost; }
      }
      if (k > stock && unitProfit - potion <= 0) { k = stock; limit = '天赋神药存货（再做要拿金币买药，就不赚了）'; }
      // 吸收推荐用：卡住份数的素材差多少才追上第二紧的素材（第二紧的没有就按再做一倍算）
      let gap = null;
      if (mats.some(m => m.name === limit)) {
        const pm = mats.map(m => ({ m, p: Math.floor(Math.min(UNL, own(m.id) + (shopBuy.has(m.id) && k > kOwn ? (left.get(m.id) ?? 0) : 0)) / m.cnt) })).sort((x, y) => x.p - y.p);
        const lo = pm[0], next = pm[1];
        const more = next && next.p < UNL / 2 ? next.p - lo.p : Math.max(10, lo.p);
        if (more > 0) gap = { id: lo.m.id, name: lo.m.name, owned: own(lo.m.id), short: more * lo.m.cnt };
      }
      if (!(k > 0)) { if (gap) out.push({ recipe: c.r, id: num(c.r.id), name: c.r.result || c.r.name || `料理 ${c.r.id}`, sellDay: num(c.dish.highDay), portions: 0, limit, profit: c.profit, value: c.value, fromBag: new Map(), fromBuy: new Map(), gap }); continue; }
      if (stock !== Infinity) stock = Math.max(0, stock - k);
      const fromBag = new Map(), fromBuy = new Map();
      for (const m of mats) {
        const use = k * m.cnt, fb = Math.min(own(m.id), use);
        bag.set(m.id, own(m.id) - fb);
        fromBag.set(m.id, (fromBag.get(m.id) ?? 0) + fb);
        if (use > fb) { fromBuy.set(m.id, (fromBuy.get(m.id) ?? 0) + use - fb); if (left.has(m.id) && left.get(m.id) < UNL) left.set(m.id, Math.max(0, left.get(m.id) - (use - fb))); }
      }
      // 每个素材最多肯花多少（保本价）：最便宜那家的最贵可能价 + 剩下的利润摊到要补买的素材上（同插件 Caps）
      const boughtPer = mats.reduce((s, m) => s + (fromBuy.has(m.id) ? m.cnt : 0), 0);
      const caps = new Map([...fromBuy.keys()].filter(id => shopBuy.has(id)).map(id => [id, shopBuy.get(id) + (margin > 0 && boughtPer > 0 ? Math.floor(margin / boughtPer) : 0)]));
      out.push({ caps, recipe: c.r, id: num(c.r.id), name: c.r.result || c.r.name || `料理 ${c.r.id}`, sellDay: num(c.dish.highDay), portions: k, limit, profit: c.profit, value: c.value, fromBag, fromBuy, gap });
    }
    return out;
  }

  // 出售前给料理留素材 = 分配里用背包的那部分；cook.reserve = 0 关掉（料理开关不影响）
  function cookReserve(data, settings = {}) {
    const out = new Map();
    const cook = settings.cook ?? {};
    if (cook.reserve === 0 || cook.reserve === false) return out;
    // 天赋神药一时不够不影响留料（药会再有，素材卖掉就没了；同插件 forReserve）
    for (const a of cookAlloc({ ...data, crystal: null }, settings)) for (const [id, n] of a.fromBag) {
      if (!(n > 0)) continue;
      const k = key(5, id);
      if (!out.has(k)) out.set(k, { count: 0, dishes: [] });
      const x = out.get(k);
      x.count += n;
      x.dishes.push(`${a.name} ${a.portions} 份（${a.sellDay} 号卖，卡在${a.limit}）`);
    }
    return out;
  }

  // 今天：出售日正好是今天（服务器日期）的物品，扣保留量后能卖多少、卖到哪家、进账多少
  // 实际出售的分类：「允许出售多余原材料」（sellRaw，默认关）关着时只卖料理成品，其余一律不卖（同插件 TradeSellCat）
  function sellCatsOf(settings = {}) {
    const cats = { ...DEFAULT_SELL, ...(settings?.sellCats ?? {}) };
    if (!num(settings?.sellRaw)) for (const k of Object.keys(cats)) if (k !== 'dish') cats[k] = false;
    return cats;
  }

  function today(data, settings = {}) {
    const day = num(data?.serverDay);
    const sellCats = sellCatsOf(settings);
    const keepOf = settings.keep ?? {};
    const ix = index(data);
    const rows = (data?.sell ?? []).filter(s => s.listed);
    const contracts = contractKeep(rows.filter(s => s.category === 'contract'), settings.contractRecruits ?? 0);
    const reserve = cookReserve(data, settings);
    const raw = !!num(settings?.sellRaw);
    // 「允许出售多余原材料」关着：候选里只有料理成品，原材料整行不列（不卖、也不算收入）
    const items = rows.filter(s => s.highDay === day && (raw || s.category === 'dish')).map(s => {
      const enabled = !!sellCats[s.category];
      let keep = num(keepOf[key(s.type, s.itemId)]);
      let note = '';
      if (s.category === 'contract') { keep = Math.max(keep, contracts.keep.get(s.id) ?? 0); if (contracts.short) note = '契约书凑不够要留的 5 星数，一本都不卖'; }
      else if (s.category === 'slime' && keepOf[key(s.type, s.itemId)] == null) { keep = s.owned; note = '史莱姆没设保留量，不卖'; }
      const res = s.category === 'contract' ? null : reserve.get(key(s.type, s.itemId));
      if (res && res.count > keep) keep = res.count;
      const keepFor = res ? res.dishes.join('、') : '';
      const unit = Math.max(1, num(s.unit));
      if (unit > 1) note = `整包出售（一包 ${unit} 个）的数量规则没核实，不自动卖`;
      const sell = enabled && unit === 1 ? Math.max(0, Math.floor((num(s.owned) - keep) / unit) * unit) : 0;
      const high = highPrice(s);
      return { ...s, catName: CAT[s.category] ?? s.category, shopName: shopLabel(ix, s.highShop), enabled, keep, keepFor, sell, high, income: Math.floor(sell / unit) * high, note: enabled ? note : `「${CAT[s.category] ?? s.category}」没打开出售` };
    }).sort((a, b) => b.income - a.income || a.id - b.id);
    const byShop = new Map();
    for (const it of items) if (it.sell > 0) { if (!byShop.has(it.highShop)) byShop.set(it.highShop, { shop: it.highShop, name: it.shopName, items: [], income: 0 }); const g = byShop.get(it.highShop); g.items.push(it); g.income += it.income; }
    // 不是出售日、但今天随机价也不错的（要种子）：有库存、今天最高倍率 ≥ 110%
    const good = data?.seedKnown ? rows.filter(s => s.highDay !== day && s.owned > 0 && s.today && s.today.rate >= 110 && sellCats[s.category])
      .map(s => ({ ...s, catName: CAT[s.category] ?? s.category, shopName: shopLabel(ix, s.today.best) })).sort((a, b) => b.today.rate - a.today.rate || b.today.price - a.today.price).slice(0, 30) : [];
    return { day, items, shops: [...byShop.values()].sort((a, b) => b.income - a.income), income: items.reduce((s, x) => s + x.income, 0), good, seedKnown: !!data?.seedKnown };
  }

  // 材料从哪来：商人卖（最低基础价）、地图可获得（卡带 / 图 / 获取方式）
  function sources(data) {
    const ix = index(data);
    const buy = new Map(), maps = new Map();
    for (const p of data?.products ?? []) {
      if (num(p.priceType) !== 4 && num(p.priceType) !== 0) continue; // 只算金币买的（PriceType 4 = 金币）
      const k = key(p.type, p.itemId);
      const unitCost = num(p.price) / Math.max(1, num(p.unit));
      const cur = buy.get(k);
      if (!cur || unitCost < cur.unitCost) buy.set(k, { unitCost, shop: p.shop, shopName: shopLabel(ix, p.shop), buyMax: p.buyMax, bought: p.bought, product: p });
    }
    for (const r of data?.mapRewards ?? []) for (const it of r.items ?? []) {
      const k = key(it.type, it.id);
      if (!maps.has(k)) maps.set(k, []);
      maps.get(k).push({ packId: r.packId, pack: ix.packs.get(r.packId)?.tag || r.pack, map: r.map, mapId: r.mapId, acquire: (r.acquire ?? []).map(a => ACQUIRE[a] ?? `方式${a}`), ratio: it.ratio });
    }
    return { buy, maps };
  }

  // 料理利润：成品在出售日的价 − 材料（能从商人买的按最低基础价，买不到的算 0 并标出来）
  function recipes(data) {
    const ix = index(data);
    const src = sources(data);
    return (data?.recipes ?? []).map(r => {
      const sell = ix.sellByItem.get(key(5, r.resultId));
      const unit = Math.max(1, num(sell?.unit));
      const each = sell ? highPrice(sell) / unit : 0;
      const base = sell ? num(sell.price) / unit : 0;
      let cost = 0, free = [];
      const mats = (r.materials ?? []).map(m => {
        const b = src.buy.get(key(m.type, m.id));
        if (b) cost += b.unitCost * num(m.count); else free.push(m.name);
        return { ...m, buy: b ?? null, maps: src.maps.get(key(m.type, m.id)) ?? [] };
      });
      const makeable = mats.length ? Math.min(...mats.map(m => Math.floor(num(m.owned) / Math.max(1, num(m.count))))) : 0;
      const income = each * Math.max(1, num(r.resultCount));
      return { ...r, sell: sell ?? null, sellDay: sell?.highDay ?? 0, sellShop: sell ? shopLabel(ix, sell.highShop) : '', income, baseIncome: base * Math.max(1, num(r.resultCount)), cost, profit: income - cost, free, mats, makeable };
    }).sort((a, b) => b.profit - a.profit || a.id - b.id);
  }

  // 各卡带各图能拿到的料理材料（只列配方里用得到的；其余食物 / 材料折叠计数）
  function mapMaterials(data) {
    const used = new Set();
    for (const r of data?.recipes ?? []) for (const m of r.materials ?? []) used.add(key(m.type, m.id));
    const ix = index(data);
    const packs = new Map();
    const rowsAll = [...(data?.mapRewards ?? []), ...(data?.absorbRewards ?? []).map(a => ({ packId: a.packId, pack: '', mapId: a.mapId, map: a.map, acquire: ['absorb'], items: a.items }))];
    for (const r of rowsAll) {
      const items = (r.items ?? []).filter(it => used.has(key(it.type, it.id)));
      if (!items.length) continue;
      const pk = r.packId;
      if (!packs.has(pk)) packs.set(pk, { packId: pk, name: ix.packs.get(pk)?.tag || r.pack || `卡带 ${pk}`, full: r.pack, maps: new Map() });
      const p = packs.get(pk);
      const mk = r.mapId;
      if (!p.maps.has(mk)) p.maps.set(mk, { mapId: mk, name: r.map || `地图 ${mk}`, items: new Map() });
      const m = p.maps.get(mk);
      for (const it of items) {
        const k = key(it.type, it.id);
        const prev = m.items.get(k);
        const acq = (r.acquire ?? []).map(a => (a === 'absorb' ? '吸收' : ACQUIRE[a] ?? `方式${a}`));
        if (prev) prev.acquire = [...new Set([...prev.acquire, ...acq])];
        else m.items.set(k, { ...it, acquire: acq });
      }
    }
    return [...packs.values()].sort((a, b) => a.packId - b.packId).map(p => ({ ...p, maps: [...p.maps.values()].map(m => ({ ...m, items: [...m.items.values()] })) }));
  }

  // 吸收（插件 0.1.21 起 data.absorbRewards：野外奖励物件里吸收天赋收的普通 / 隐藏宝箱，按图列能出的食物 / 材料）
  // 缺口：赚钱（profit > 0）的料理按 batch 份算要多少材料，减去背包里的，缺的材料哪些图的宝箱能出，按「能补的缺口种数、宝箱数」给卡带排序
  // batch 是数字：旧口径（赚钱的菜各按 batch 份算缺口）；是设置对象：做满口径（cookAlloc 里每道卡住份数的素材，差多少追上第二紧的素材）
  function absorbSuggest(data, batch = 10) {
    const ix = index(data);
    const need = new Map();
    if (typeof batch === 'object' && batch) {
      for (const a of cookAlloc(data, batch)) if (a.gap) {
        const k = key(5, a.gap.id);
        const prev = need.get(k) ?? { type: 5, id: a.gap.id, name: a.gap.name, owned: num(a.gap.owned), need: num(a.gap.owned), dishes: [] };
        prev.need += a.gap.short;
        prev.dishes.push(a.name);
        need.set(k, prev);
      }
    } else for (const r of recipes(data)) {
      if (!(r.profit > 0)) continue;
      for (const m of r.mats) {
        const k = key(m.type, m.id);
        const prev = need.get(k) ?? { type: m.type, id: m.id, name: m.name, owned: num(m.owned), need: 0 };
        prev.need += num(m.count) * batch;
        need.set(k, prev);
      }
    }
    const gaps = new Map([...need].filter(([, v]) => v.need > v.owned).map(([k, v]) => [k, { ...v, short: v.need - v.owned }]));
    const packs = new Map();
    for (const a of data?.absorbRewards ?? []) {
      const hits = (a.items ?? []).filter(it => gaps.has(key(it.type, it.id)));
      if (!packs.has(a.packId)) packs.set(a.packId, { packId: a.packId, name: ix.packs.get(a.packId)?.tag || ix.packs.get(a.packId)?.name || `卡带 ${a.packId}`, boxes: 0, value: 0, covers: new Map(), maps: [] });
      const p = packs.get(a.packId);
      p.boxes += num(a.normal) + num(a.hidden);
      if (a.mapId > 0) p.value += (a.items ?? []).reduce((s, it) => { const r = ix.sellByItem.get(key(it.type, it.id)); return s + (r ? num(it.exp) * highPrice(r) / Math.max(1, num(r.unit)) : 0); }, 0);
      p.maps.push({ mapId: a.mapId, name: a.map || `地图 ${a.mapId}`, normal: num(a.normal), hidden: num(a.hidden), hits: hits.map(it => it.name) });
      for (const it of hits) p.covers.set(key(it.type, it.id), gaps.get(key(it.type, it.id)));
    }
    const list = [...packs.values()].map(p => ({ ...p, covers: [...p.covers.values()] }))
      .sort((a, b) => Math.round(b.value) - Math.round(a.value) || b.covers.length - a.covers.length || b.boxes - a.boxes || a.packId - b.packId);
    return { gaps: [...gaps.values()], packs: list, known: Array.isArray(data?.absorbRewards) };
  }

  // 跑图的顺序（插件 MapRun.cs MapOrder 同一套，改一边要改另一边）：本周拿完的（left = 0）不跑；按价值从高到低（m.value：插件算的
  // 「没开的宝箱值多少金币」，出料理缺口素材的已经 ×1.5），再按料理缺口、本周剩得多的（没读到过的 left < 0 当剩很多）。
  // 吸收每天只有几次：最前面是最值钱的 uses 张（今天剩的吸收次数），后面是其余的；两段里各自按卡带归拢（卡带的先后 = 它最靠前那张图的先后）
  // 今天跑几张（插件 MapQuotaOf 同一套）：有宝箱的图 left 张，今天能吸收 uses 次、每天 daily 次、重置前后面还有 days 天。
  // 吸得完的排进今天和后面几天的吸收；排不下的只能走过去开，平摊到今天和后面每天
  function mapQuota({ left, uses, daily, days, walk = 1 }) {
    const d = Math.max(0, num(days)), n = Math.max(0, num(left)), absorb = Math.min(n, Math.max(0, num(uses)));
    const rest = n - absorb, future = Math.min(rest, d * Math.max(0, num(daily))), w = walk ? Math.ceil((rest - future) / (d + 1)) : 0;
    return { left: n, absorb, future, walk: w, later: rest - w, daily: Math.max(0, num(daily)), days: d };
  }
  // uses 传数字 = 只把最值钱的几张排前；传 mapQuota 的结果 = 今天吸收的 → 今天走过去开的和没宝箱的 → 留到后面几天的
  function mapOrder(maps, uses = 0) {
    const big = Number.MAX_SAFE_INTEGER;
    const sorted = (maps ?? []).filter(m => num(m.left) !== 0 && m.open !== false)
      .sort((a, b) => num(b.value) - num(a.value) || (b.gap ? 1 : 0) - (a.gap ? 1 : 0) || (num(b.left) < 0 ? big : num(b.left)) - (num(a.left) < 0 ? big : num(a.left)) || num(a.pack) - num(b.pack) || num(a.map) - num(b.map));
    const byPack = list => {
      const first = new Map();
      list.forEach((m, i) => { if (!first.has(m.pack)) first.set(m.pack, i); });
      return [...list].sort((a, b) => first.get(a.pack) - first.get(b.pack));
    };
    const valued = sorted.filter(m => num(m.value) > 0).length;
    if (uses && typeof uses === 'object') {
      const { absorb, future, walk } = uses, skip = absorb + future;
      const today = [...sorted.slice(skip, skip + walk), ...sorted.slice(valued)], later = [...sorted.slice(absorb, skip), ...sorted.slice(skip + walk, valued)];
      return [...byPack(sorted.slice(0, absorb)), ...byPack(today), ...byPack(later)];
    }
    const top = Math.min(Math.max(0, num(uses)), valued);
    return [...byPack(sorted.slice(0, top)), ...byPack(sorted.slice(top))];
  }

  // 跑商设置 trade-plan.json（插件读）：页面存的 App.store.trade 补上默认值，整份写给助手
  // ---- 采购单（插件 TradeRunner.cs TradeProcure() 是同一套，改一边要改另一边）----
  // 一包的价格：pct = 0 不砍价 = 表价 × 当天倍率；pct > 0 砍过价 = 表价 × (100 − pct)%，替换当天倍率（ShopUI.cs:1132-1137，float 取整同游戏）
  const f32 = Math.fround;
  function packPrice(o, pct) {
    if (pct > 0) return Math.trunc(f32(f32(num(o.price)) * f32((100 - pct) / 100)));
    return Math.trunc(f32(f32(num(o.price) * num(o.rate || 100)) / 100));
  }
  // needs: [{ item, name, cook, cookCap, sellUnit }]；offers: [{ shop, product, itemId, unit, price, rate, left, unlimited, noBargain }]
  // 每种按今天每个单价从低到高挑店：先补料理缺的（单价 ≤ cookCap），再补今天直接高价卖的（单价 < sellUnit）；每家最多买到限购剩余，
  // 不够换下一家；能整家买光的走收藏（whole），料理只差几个的买一部分；最后按金币预算从净收益高的往下留
  function procure(needs, offers, pct = 0, budget = Infinity) {
    const lots = [];
    for (const need of needs) {
      const cands = offers.filter(o => o.itemId === need.item && num(o.left) > 0 && (pct === 0 || num(o.noBargain) !== 1))
        .map(o => ({ o, unit: Math.max(1, num(o.unit)), pack: packPrice(o, pct) }))
        .sort((a, b) => a.pack / a.unit - b.pack / b.unit || a.o.shop - b.o.shop || a.o.product - b.o.product);
      let cook = num(need.cook), rank = 0;
      for (const c of cands) {
        const each = c.pack / c.unit;
        const cookOk = cook > 0 && each <= num(need.cookCap);
        const sellOk = num(need.sellUnit) > 0 && each < num(need.sellUnit) && !c.o.unlimited;
        if (!cookOk && !sellOk) { if (c.o.unlimited) continue; break; }
        const packs = sellOk ? num(c.o.left) : Math.min(num(c.o.left), Math.ceil(cook / c.unit));
        if (packs <= 0) continue;
        const units = packs * c.unit, cookUnits = Math.min(units, Math.max(0, cook));
        const benefit = cookUnits * num(need.cookCap) + (units - cookUnits) * (sellOk ? num(need.sellUnit) : 0);
        const why = [rank === 0 ? '今天最低价' : `前 ${rank} 家限购买满了，换下一家`, cookUnits > 0 ? `料理缺 ${cookUnits}` : '', units > cookUnits ? (sellOk ? `今天卖 ${need.sellUnit}/个` : `整包多出 ${units - cookUnits}`) : ''].filter(Boolean).join('；');
        lots.push({ item: need.item, name: need.name, shop: c.o.shop, product: c.o.product, packs, units, each, packPrice: c.pack, cost: c.pack * packs, benefit, whole: packs === num(c.o.left) && !c.o.unlimited, rank, why });
        cook -= units; rank++;
        if (!sellOk && cook <= 0) break;
      }
    }
    let left = budget; const chosen = [];
    for (const l of [...lots].sort((a, b) => (b.benefit - b.cost) - (a.benefit - a.cost) || a.rank - b.rank)) {
      if (l.cost > left) continue;
      left -= l.cost; chosen.push(l);
    }
    chosen.sort((a, b) => String(a.name).localeCompare(String(b.name), 'zh') || a.rank - b.rank);
    return { pct, lots: chosen, cost: chosen.reduce((s, l) => s + l.cost, 0), score: chosen.reduce((s, l) => s + l.benefit - l.cost, 0) };
  }
  // 终端预估：从 trade-data.json 拼 needs / offers（料理按做满分配里今天出售日那几道要补买的素材）
  function buySheet(data, settings = {}, pct = 0) {
    const day = num(data?.serverDay);
    const sellCats = sellCatsOf(settings);
    const keepOf = settings.keep ?? {};
    const needs = new Map();
    const get = (id, name) => { if (!needs.has(id)) needs.set(id, { item: id, name, cook: 0, cookCap: 0, sellUnit: 0 }); return needs.get(id); };
    // 料理：做满分配（cookAlloc）里成品今天是出售日的那几道要补买的素材；每个的买价上限同插件 TradeMatShops 的 UnitMax
    if (settings.cook?.on && settings.sell !== false) {   // 出售关着时插件不做菜（TradeCookPlan），也就不买素材
      const capOf = new Map();
      for (const p of data?.products ?? []) if (num(p.type) === 5 && num(p.priceType) === 4 && num(p.price) > 0) {
        const u = Math.ceil(num(p.price) * (100 + num(p.premium)) / 100 / Math.max(1, num(p.unit)));
        if (!capOf.has(p.itemId) || u < capOf.get(p.itemId)) capOf.set(p.itemId, u);
      }
      const names = new Map();
      for (const r of data?.recipes ?? []) for (const m of r.materials ?? []) names.set(m.id, m.name);
      for (const a of cookAlloc(data, settings)) if (a.sellDay === day)
        for (const [id, n] of a.fromBuy) { const x = get(id, names.get(id) ?? `素材 ${id}`); const cap = a.caps?.get(id) ?? capOf.get(id) ?? 0; x.cookCap = x.cook > 0 ? Math.min(x.cookCap, cap) : cap; x.cook += n; }
    }
    for (const s of data?.sell ?? []) if (s.listed && s.type === 5 && s.highDay === day && sellCats[s.category] && keepOf[key(s.type, s.itemId)] == null)
      get(s.itemId, s.name).sellUnit = Math.floor(highPrice(s) / Math.max(1, num(s.unit)));
    const offers = (data?.products ?? []).filter(p => num(p.type) === 5 && num(p.priceType) === 4 && num(p.price) > 0).map(p => ({
      shop: p.shop, product: p.id, itemId: p.itemId, unit: p.unit, price: p.price, rate: num(p.rate) || 100, noBargain: p.noBargain,
      unlimited: !(num(p.buyMax) > 0), left: num(p.buyMax) > 0 ? num(p.buyMax) - Math.max(0, num(p.bought)) : 9999 }));
    const sheet = procure([...needs.values()].filter(n => n.cook > 0 || n.sellUnit > 0), offers, pct, Infinity);
    const ix = index(data);
    sheet.lots.forEach(l => { l.shopName = shopLabel(ix, l.shop); });
    return sheet;
  }

  // ---- 天赋体检（插件 0.1.23 起写 trade-data.json 的 talents，TradeTalent.cs）----
  // 返回 { known, rows, advice }：rows 按跑商 / 跑图用途排；advice 是「最该先练哪个」，先是经验已满等升级的（助手开跑时自动升，材料不够的要补），再是没有的，再是砍价往上练
  const GUIDE_DISCOUNT = '攻略数字：砍价从达人升到传说，商店收益约 3 万 → 约 13 万（主控转述的攻略说法，原始出处未核实）';
  function talents(data) {
    const list = Array.isArray(data?.talents) ? data.talents : null;
    if (!list) return { known: false, rows: [], advice: [] };
    const rows = list.filter(t => t.relevant).map(t => {
      const best = (t.holders ?? []).find(h => h.charId === t.best) ?? null;
      const mine = (t.holders ?? []).filter(h => h.owned);
      const levels = t.levels ?? [];
      const top = levels[levels.length - 1] ?? null;
      const next = best ? levels.find(l => l.level === best.level + 1) ?? null : null;
      return { ...t, bestHolder: best, mine, top, next, missing: (t.holders ?? []).filter(h => !h.owned).map(h => h.name) };
    });
    const advice = [];
    for (const t of rows) for (const h of t.mine) if (h.expFull) advice.push({ rank: 0, text: `${h.name} 的「${t.name || t.key}」熟练度已满，${h.matsOk ? '下一轮开跑时自动升级' : '升级材料还不够，补齐后自动升级'}` });
    for (const t of rows) if (!t.usable) advice.push({ rank: 1, text: `${t.purpose}用不了：${t.mine.length ? `${t.mine.map(h => h.name).join(' / ')} 体力为 0` : `没有 ${t.missing.slice(0, 3).join(' / ') || '带这个天赋的角色'}`}` });
    const d = rows.find(t => t.classType === 16);
    if (d?.bestHolder && d.top && d.bestHolder.level < d.top.level) {
      const cur = d.bestHolder.values?.[1], max = d.top.values?.[1];
      advice.push({ rank: 2, text: `砍价（${d.bestHolder.name}）${d.bestHolder.levelName} → ${d.top.levelName}：折扣 ${cur ?? '?'}% → ${max ?? '?'}%（天赋表）。${GUIDE_DISCOUNT}` });
    }
    for (const t of rows) if (t.classType !== 16 && t.bestHolder && t.next && t.bestHolder.level < t.bestHolder.maxLevel && [4, 20, 3].includes(t.classType))
      advice.push({ rank: 3, text: `${t.name || t.key}（${t.bestHolder.name}）升到 ${t.next.levelName}：${t.bestHolder.effect} → ${t.next.effect}` });
    advice.sort((a, b) => a.rank - b.rank);
    return { known: true, rows, advice };
  }

  const PLAN_DEFAULT = { sell: true, cook: { on: false, max: 0, buy: 1, reserve: 1 }, absorb: { on: false, packs: [] }, steal: { on: false, max: 50, packs: [] }, buy: { on: false, discount: 0, takeover: 1, potion: 1 }, loop: { on: false, shop: 0, count: 0 }, map: { on: false, packs: [], talents: 1, collect: 1, walk: 1, way: 1, speed: 1, hide: 1, spread: 1, max: 0 }, talentUp: 1, crystalFloor: 0, goldFloor: 0 };   // 主人 12-18：只有钻石和抽卡算付费，天赋神药 / 粉尘 / 金币默认不设下限
  function plan(settings = {}) {
    const s = settings ?? {};
    const pick = (k) => ({ ...PLAN_DEFAULT[k], ...(s[k] ?? {}) });
    return { kind: 'trade-plan', at: new Date().toISOString(), sellCats: { ...(s.sellCats ?? {}) }, keep: { ...(s.keep ?? {}) }, contractRecruits: Math.max(0, Math.floor(num(s.contractRecruits))),
      sellRaw: num(s.sellRaw) ? 1 : 0, sellRawAt: s.sellRawAt ?? '',
      sell: s.sell ?? PLAN_DEFAULT.sell, cook: pick('cook'), absorb: pick('absorb'), steal: pick('steal'), buy: pick('buy'), loop: pick('loop'), map: pick('map'), mapAt: s.mapAt ?? '',
      talentUp: num(s.talentUp ?? PLAN_DEFAULT.talentUp) ? 1 : 0,
      crystalFloor: Math.max(0, Math.floor(num(s.crystalFloor ?? PLAN_DEFAULT.crystalFloor))), goldFloor: Math.max(0, Math.floor(num(s.goldFloor ?? PLAN_DEFAULT.goldFloor))) };
  }

  const api = { calendar, monthGrid, sellVerdict, today, sellCatsOf, mapOrder, mapQuota, cookAlloc, cookReserve, recipes, sources, talents, GUIDE_DISCOUNT, procure, buySheet, packPrice, mapMaterials, absorbSuggest, plan, PLAN_DEFAULT, contractKeep, shopLabel: (data, id) => shopLabel(index(data), id), CAT, DEFAULT_SELL, ACQUIRE, key };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Trade = api;
})(globalThis);
