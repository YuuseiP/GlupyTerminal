// 珍藏集（游戏内「珍藏集」= 客户端 PictorialBook）缺口分析：供首页卡片、「珍藏集」页（ui/view-collection.js）和体检脚本使用。
// 输入是采集器 1.3.3 起快照里的 snapshot.collection（见 tools/AccountSnapshot.cs 的 Collection()）：
//   { loaded, buffs:[{stat,current,max}], categories:[{key,total,owned,ownedRaw,missing:[...]}], errors }
// 角色、服装两类按用户要求不在这里列（它们由抽取规划 / 服装练度负责），这里只看装备、收集品、食谱、炼金、天赋。
// 游戏里的百分比 = 已收录条数(ownedRaw) / 图鉴表总行数(total)，和珍藏集界面一致。
(function (root) {
  'use strict';

  const KINDS = {
    equipment: { name: '装备', order: 1 },
    item: { name: '收集品', order: 2 },
    cooking: { name: '食谱', order: 3 },
    alchemy: { name: '炼金术', order: 4 },
    talent: { name: '天赋技能', order: 5 },
  };
  const STAT = {
    AttackPercent: '攻击力%', MagicPercent: '魔法力%', HealthPercent: '生命值%',
    CriticalChancePercent: '暴击率', CriticalDamagePercent: '暴击伤害',
  };
  const SLOT = ['武器', '盔甲', '头盔', '饰品', '手部'];

  // 获取途径分类：只按途径名称里的关键词判断，仅作提示
  const ROUTES = [
    ['event', '限时活动', /活动|限时|期间|赛季|通行证|纪念/],
    ['shop', '商店 / 兑换', /商店|兑换|商城|交换|购买|礼包/],
    ['craft', '制作', /制作|锻造|合成|料理|烹饪|炼金|研究/],
    ['gacha', '抽取', /抽取|召唤|招募|卡池|扭蛋|祈愿/],
    ['quest', '剧情 / 任务', /主线|剧情|章节|任务|委托|冒险|故事/],
    ['content', '常驻玩法', /魔兽|讨伐|竞技|会战|塔|恶魔城|末日|副本|关卡|迷宫|探索|钓鱼|农场|小游戏|公会|远征|冥想/],
  ];
  const ROUTE_TIP = {
    event: '多半来自已结束的限时活动，常驻途径可能拿不到，等复刻',
    shop: '商店 / 兑换处能直接换，优先补',
    craft: '可以自己做出来，材料够就补',
    gacha: '跟着抽取走，不建议为了收录单独去抽',
    quest: '推进剧情 / 任务即可拿到',
    content: '常驻玩法掉落，日常顺手刷',
    other: '看获取途径说明',
    unknown: '游戏没给出获取途径，多半是已下架或限时内容',
  };

  const text = value => String(value ?? '').replace(/<[^>]*>/g, '').replace(/\{[^}]*\}/g, '').replace(/\s+/g, ' ').trim();

  function routeOf(entry) {
    const words = [entry.acquireText, ...(entry.sources ?? []).flatMap(s => [s.title, s.desc])].map(text).filter(Boolean).join(' ');
    if (!words) return 'unknown';
    for (const [key, , re] of ROUTES) if (re.test(words)) return key;
    return 'other';
  }
  const routeName = key => ROUTES.find(r => r[0] === key)?.[1] ?? (key === 'unknown' ? '途径不明' : '其他途径');

  // 一个缺口条目的显示用信息
  function describe(kind, entry, ctx) {
    const sources = (entry.sources ?? []).map(s => ({ title: text(s.title), desc: text(s.desc) })).filter(s => s.title || s.desc);
    const route = routeOf(entry);
    const name = text(entry.name) || `#${entry.refId ?? entry.Id}`;
    const notes = [];
    if (kind === 'equipment') {
      if (entry.slot >= 0 && entry.slot < SLOT.length) notes.push(SLOT[entry.slot]);
      if (entry.grade) notes.push(`品阶 ${entry.grade}`);
      if (entry.exclusive > 0) {
        const who = ctx.charName?.get(entry.exclusive);
        notes.push(who ? `${who}专武${ctx.ownedChars?.has(entry.exclusive) ? '' : '（未拥有该角色）'}` : '专武');
      }
      if (entry.hunt) notes.push('魔兽装备');
    }
    if (kind === 'cooking' && entry.talentLevel > 0) notes.push(`料理天赋 Lv.${entry.talentLevel}`);
    if (kind === 'item' && entry.Category > 0) notes.push('任务道具');
    return { id: entry.Id, refId: entry.refId, name, route, sources, acquireText: text(entry.acquireText), notes, raw: entry };
  }

  // 同一条主要途径归成一组；组按条数从多到少
  function groupByRoute(list) {
    const map = new Map();
    for (const entry of list) {
      const key = entry.acquireText || entry.sources[0]?.title || routeName(entry.route);
      if (!map.has(key)) map.set(key, { key, route: entry.route, desc: entry.sources[0]?.desc ?? '', items: [] });
      map.get(key).items.push(entry);
    }
    return [...map.values()].sort((a, b) => b.items.length - a.items.length || a.key.localeCompare(b.key, 'zh'));
  }

  function analyze(snapshot) {
    const c = snapshot?.collection;
    if (!c) return { available: false, reason: `当前快照（采集器 ${snapshot?.generator ?? '未知'}）没有珍藏集数据：采集器 1.3.3 起才采集，装好新插件后重开游戏即可` };
    if (!c.loaded) return { available: false, reason: `游戏里还没读到珍藏集记录${c.errors?.length ? `（${c.errors.join('；')}）` : ''}，进主界面等一分钟再看` };
    const charName = new Map();
    for (const ch of snapshot.characters ?? []) if (!charName.has(ch.UniqueCharId)) charName.set(ch.UniqueCharId, ch.name);
    for (const item of snapshot.gear ?? []) if (item.PrivateUniqueCharId > 0 && !charName.has(item.PrivateUniqueCharId)) charName.set(item.PrivateUniqueCharId, null);
    const ownedChars = new Set((snapshot.characters ?? []).map(ch => ch.UniqueCharId));
    // 没有角色名的专武：用 wiki 角色表补名字（页面里才有 globalThis.BD）
    for (const row of root.BD ?? []) if (row?.uid && !charName.get(row.uid)) charName.set(row.uid, row.name ?? row.role);
    const ctx = { charName, ownedChars };

    const buffs = (c.buffs ?? []).map(b => ({ stat: b.stat, name: STAT[b.stat] ?? b.stat, current: b.current, max: b.max, full: b.max > 0 && b.current >= b.max - 1e-9 }));
    const cats = (c.categories ?? []).filter(cat => KINDS[cat.key]).map(cat => {
      const missing = (cat.missing ?? []).map(entry => describe(cat.key, entry, ctx));
      const owned = cat.ownedRaw ?? cat.owned ?? 0;
      const routes = {};
      for (const m of missing) routes[m.route] = (routes[m.route] ?? 0) + 1;
      return { key: cat.key, name: KINDS[cat.key].name, order: KINDS[cat.key].order, total: cat.total, owned, pct: cat.total ? owned / cat.total * 100 : 0,
        missing, groups: groupByRoute(missing), routes, tabs: cat.tabs ?? [] };
    }).sort((a, b) => a.order - b.order);

    return { available: true, buffs, cats, tips: tips(buffs, cats), errors: c.errors ?? [] };
  }

  // 总体建议：先看增益还剩哪项没满，再按每类「能补的」途径排
  function tips(buffs, cats) {
    const out = [];
    const full = buffs.filter(b => b.full), open = buffs.filter(b => !b.full);
    if (buffs.length && !open.length) out.push({ level: 'good', text: `珍藏集增益（${buffs.map(b => b.name).join('、')}）已全部满了，再收集只影响收录率，不提升战力，可以慢慢补。` });
    else if (open.length) out.push({ level: 'info', text: `${full.length ? `${full.map(b => b.name).join('、')} 已满；` : ''}还能涨的是 ${open.map(b => `${b.name}（${fmt(b.current)} / ${fmt(b.max)}）`).join('、')}，继续收录只会提升这${open.length > 1 ? '几' : ''}项。` });
    for (const cat of cats) {
      if (!cat.missing.length) continue;
      const easy = ['shop', 'craft', 'content', 'quest'].reduce((n, k) => n + (cat.routes[k] ?? 0), 0);
      const hard = (cat.routes.event ?? 0) + (cat.routes.unknown ?? 0);
      const parts = [`${cat.name}还差 ${cat.missing.length} 项`];
      if (easy) parts.push(`其中 ${easy} 项走商店 / 制作 / 常驻玩法就能补`);
      if (hard) parts.push(`${hard} 项是限时或途径不明，只能等复刻`);
      if (cat.routes.gacha) parts.push(`${cat.routes.gacha} 项跟抽取走`);
      out.push({ level: easy ? 'warn' : 'info', text: parts.join('，') + '。' });
    }
    if (cats.some(c => c.key === 'equipment' && c.missing.length)) out.push({ level: 'info', text: '装备拿到一次就会登记（客户端收录记录只增不减），低品阶的补完可以直接分解。' });
    return out;
  }

  const fmt = v => Number.isFinite(v) ? String(+v.toFixed(2)) : '—';
  const pctText = v => `${(Math.floor(v * 100) / 100).toFixed(2).replace(/\.?0+$/, '')}%`;

  const api = { analyze, routeOf, routeName, ROUTE_TIP, KINDS, STAT, pctText };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Collection = api;
})(globalThis);
