// 「跑商」页：本月出售日历、今天卖什么（去哪家、卖多少、扣保留量）、料理利润、各图能拿到的料理材料。
// 数据：游戏内助手（插件 0.1.20 起）写的 captures/account/trade-data.json，只读游戏表和内存、不发请求；要进游戏（登录后）才会刷新。
// 计算在 bd2-trade.js；保留量、出售分类存在 App.store.trade。#trade/sample 用样例数据预览（captures/test/trade-data.sample.json）。
// 「自动跑商」（插件 0.1.21 起）：设置改了就整份写 trade-plan.json（/api/trade-plan，助手 3 秒内读到），开始 / 停止写 trade-run.json（/api/trade-run，nonce 区分）；
// 状态读助手写的 captures/account/trade-status.json（页面开着时 3 秒一次，内容变了才重画、正在输入时不重画）。
(function () {
  'use strict';
  if (!App.TRADE_ENABLED) return;
  const h = App.h;
  const { esc, when } = h;
  const T = globalThis.BD2Trade;
  let data = null, readAt = 0, loading = false, error = '', sample = false;
  let tab = 'run';
  let status = null, statusKey = '', pending = '', sheet = null, book = null;
  const curHash = () => globalThis.location?.hash ?? '';

  const cfg = () => {
    const c = (App.store.trade ??= { sellCats: {}, keep: {} });
    // 0.1.25 以前存的 cook.max = 10 是当时的默认值（那时没有 cook.reserve）：迁移成「不限」，下次保存写回 trade-plan.json
    if (c.cook && c.cook.max === 10 && c.cook.reserve === undefined) { delete c.cook.max; c.cook.reserve = 1; }
    return c;
  };
  const nonce = () => `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`;
  async function post(path, body) {
    try {
      const r = await fetch(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(x => x.json());
      if (!r.ok) App.toast(r.error || '保存失败');
      return r.ok;
    } catch { App.toast('本地服务没有响应'); return false; }
  }
  const savePlan = () => post('/api/trade-plan', T.plan(cfg()));
  async function loadStatus() {
    try {
      const r = await fetch('/captures/account/trade-status.json?at=' + Date.now(), { cache: 'no-store' });
      if (!r.ok) return false;
      const s = await r.json();
      const { at, ...rest } = s;   // 金币 / 天赋神药变了也重画
      const k = JSON.stringify(rest);
      const changed = k !== statusKey || !status;
      status = s; statusKey = k;
      // F10 拨了「允许出售多余原材料」：状态里的 sellRawAt 比页面存的新，就跟着改（两边同步）
      const c = cfg();
      if (s.sellRawAt && s.sellRawAt > (c.sellRawAt ?? '') && !!s.sellRaw !== !!c.sellRaw) { c.sellRaw = s.sellRaw ? 1 : 0; c.sellRawAt = s.sellRawAt; App.saveStore(); App.dirty.add('trade'); }
      if (s.mapAt && s.mapAt > (c.mapAt ?? '') && !!s.mapOn !== !!get(c, 'map.on')) { setPath(c, 'map.on', !!s.mapOn); c.mapAt = s.mapAt; App.saveStore(); App.dirty.add('trade'); }
      let sheetChanged = false;
      try {
        const q = await fetch('/captures/account/trade-buy-sheet.json?at=' + Date.now(), { cache: 'no-store' });
        const next = q.ok ? await q.json() : null;
        sheetChanged = JSON.stringify(next) !== JSON.stringify(sheet);
        sheet = next;
      } catch { /* 没有采购单就算了 */ }
      try {
        const q = await fetch('/captures/account/trade-income.json?at=' + Date.now(), { cache: 'no-store' });
        const next = q.ok ? await q.json() : null;
        sheetChanged = JSON.stringify(next) !== JSON.stringify(book) || sheetChanged;
        book = next;
      } catch { /* 还没记过进账 */ }
      return changed || sheetChanged;
    } catch { return false; }
  }
  // 自动刷新（App.watch，宿主 /api/files 每 3 秒查修改时间）：助手重写 trade-data.json（进商店拿到种子、背包变、卡带扫完一张）
  // 或 trade-status.json / trade-buy-sheet.json / trade-income.json（跑商 / 跑图进度、采购单、进账）几秒内重读，并不打断地重画（保留子页、日历选中日、展开状态、滚动、输入）
  let freshAt = 0;
  App.watch(['trade-data.json', 'trade-status.json', 'trade-buy-sheet.json', 'trade-income.json'], async changed => {
    if (sample) return;
    let redraw = false;
    if (changed.includes('trade-data.json')) { const before = data?.at; await load(true); redraw = data?.at !== before; }
    if (changed.some(n => n !== 'trade-data.json')) redraw = (await loadStatus()) || redraw;
    if (!redraw) return;
    freshAt = Date.now();
    App.softRender('trade');
  });
  const fmt = n => (Number.isFinite(+n) ? Math.round(+n).toLocaleString('zh-CN') : '—');

  // 卡带材料：扫描中 = 一条进度条；扫完 = 一行小字；扫失败的才列出（可折叠）
  function packScanLine(p) {
    if (!p) return '';
    const failed = p.failed ?? [];
    const done = Math.max(0, (p.unlocked ?? 0) - (p.waiting ?? 0));
    const pct = p.unlocked > 0 ? Math.round(done * 100 / p.unlocked) : 100;
    const fail = failed.length ? `<details class="cgroup"><summary><span class="tag bad">${failed.length} 张卡带扫描失败</span> <small class="muted">点开看原因；下次进游戏自动重试</small></summary>
      <ul class="list">${failed.map(f => `<li><div class="grow"><b>${esc(f.pack)}</b> ${esc(f.name ?? '')}<br><small class="muted">${esc(f.why)}</small></div></li>`).join('')}</ul></details>` : '';
    if (p.waiting > 0) return `<div title="助手在大厅每秒扫一张卡带的设计数据；页面每 3 秒自动刷新"><div class="progress-line"><span>卡带材料扫描中</span><b>${done} / ${p.unlocked}</b></div>
      <div class="progress info"><i style="width:${pct}%"></i></div></div>${fail}`;
    return `<div>卡带材料：已解锁 ${p.unlocked}、已缓存 ${p.ready}、无材料 ${p.empty ?? 0}、未解锁 ${p.locked}</div>${fail}`;
  }

  async function load(force) {
    if (loading) return;
    const wantSample = curHash().startsWith('#trade/sample');
    if (!force && wantSample === sample && Date.now() - readAt < 30000) return;
    loading = true;
    try {
      const url = wantSample ? '/captures/test/trade-data.sample.json' : '/captures/account/trade-data.json';
      const r = await fetch(url + '?at=' + Date.now(), { cache: 'no-store' });
      if (r.ok) { data = await r.json(); error = ''; } else { data = null; error = r.status === 404 ? 'missing' : `读取失败（HTTP ${r.status}）`; }
      sample = wantSample;
    } catch { error = '本地服务没有响应'; }
    loading = false;
    readAt = Date.now();
  }

  const TABS = [['run', '自动跑商'], ['income', '今天收益'], ['today', '今天卖什么'], ['calendar', '出售日历'], ['recipes', '料理利润'], ['book', '食谱'], ['maps', '各图材料'], ['mapRun', '跑图'], ['settings', '出售设置']];
  const tabName = () => TABS.find(([k]) => k === tab)?.[1] ?? '';
  const SOURCE_NOTE = '数据由游戏内助手（0.1.20 起）直接读游戏的出售表、商品表、料理表和地图奖励表，写在 <code>captures/account/trade-data.json</code>；<b>要开着游戏、登录后才刷新</b>（背包或收藏变了约 5 秒内重写）。日期按游戏服务器时钟。';
  const pluginOn = () => App.status?.plugin?.state === 'on';
  // 现在不能开始的原因（按钮置灰、悬停显示）；'' = 能开始
  const startBlock = () => (!pluginOn() ? '游戏内助手没在运行' : status && status.canRead === false ? '游戏还没登录，或正在加载：进到能走动的地图再开始' : '');
  // 「已通知助手…」这行提示最多留 15 秒，到时间自己消失（原来只清了变量没重画，会一直挂着）
  let pendingTimer = 0;
  function clearPending() {
    clearTimeout(pendingTimer);
    if (pending) pendingTimer = setTimeout(() => { pending = ''; if (App.view === 'trade') App.softRender('trade'); }, 15000);
  }
  const openSteps = new Set();   // 展开的步骤 / 折叠块（只在本页内存里，不写进计划、不发请求）

  // 页头（所有子页相同）：标题 + 一句话；右：重新读取（次）、开始跑商 / 停止（主，最右）
  function pageHead(sub, withRun = true) {
    const running = !!status?.running;
    const main = !withRun ? '' : running ? '<button class="btn primary" data-act="trade-stop">停止跑商</button>'
      : `<button class="btn primary" data-act="trade-start" ${startBlock() ? `disabled title="${esc(startBlock())}"` : ''}>开始跑商</button>`;
    return `<div class="ph"><div class="ph-titles"><h1>跑商 <span class="tag warn" title="跑商和跑图还在测试：第一次请在旁边看着跑完一轮，不对就点停止，再到「问题反馈」告诉作者">测试中</span></h1><p class="ph-sub">${sub}</p></div>
      <div class="ph-actions"><button class="btn" data-act="trade-reload">重新读取</button>${main}</div></div>`;
  }
  const subTabs = () => `<nav class="subtabs">${TABS.map(([k, n]) => `<a role="tab" tabindex="0" class="${tab === k ? 'on' : ''}" data-act="trade-tab" data-v="${k}">${n}</a>`).join('')}</nav>`;

  // 关键数字：今天已进账、今天还能卖多少、金币、天赋神药；正在跑时加当前步骤
  function answerBar(d) {
    const t = T.today(d, cfg());
    const running = !!status?.running;
    const gold = status?.gold ?? d.gold, crystal = status?.crystal ?? d.crystal;
    // 只放关键数字（主人 12-19：不用一句话复述数字）；数字以外的信息（去哪几家店 / 为什么没得卖）收成数字下的小字
    const note = t.shops.length ? `去 ${t.shops.length} 家店：${esc(t.shops.map(g => g.name).join('、'))}` : '今天没有出售日的物品，或扣完保留量不剩';
    const inc = T.incomeToday(book);
    const incNote = inc.parts.length || inc.spent > 0 ? [...inc.parts.map(p => `${esc(p.name)} ${fmt(p.gold)}`), inc.spent > 0 ? `另花掉 ${fmt(inc.spent)}` : ''].filter(Boolean).join(' · ') : '今天还没跑过';
    return `<div class="answer figs-only">
      <div class="fig"><span>今天已进账</span><b>${fmt(inc.total)}<small>金币</small></b><small class="fig-note" title="跑商、跑图时金币的实际变化；拿到的素材和料理没卖掉前不算">${incNote}</small></div>
      <div class="fig"><span>今天还能卖</span><b>${fmt(t.income)}<small>金币</small></b><small class="fig-note">${note}</small></div>
      <div class="fig"><span>金币</span><b>${fmt(gold)}</b></div>
      <div class="fig"><span>天赋神药</span><b>${fmt(crystal)}</b></div>
      ${running ? `<div class="fig good"><span>当前步骤</span><b class="fig-step">${esc(status.step || '…')}</b></div>` : ''}</div>
      ${pending ? `<div class="alert info"><b>已发送</b><span>${esc(pending)}</span></div>` : ''}`;
  }

  function subLine(d) {
    const t = T.today(d, cfg());
    if (status?.running) return `正在跑：${esc(status.step || '…')}`;
    if (!pluginOn()) return '游戏内助手没在运行：开着游戏、登录后才能开始';
    if (startBlock()) return startBlock();
    return status?.result ? `空闲 · 上一轮：${esc(status.result)}` : `空闲 · 今天 ${t.day} 号`;
  }

  function statusLine(d) {
    const hms = d.at ? new Date(d.at).toLocaleTimeString('zh-CN', { hour12: false }) : '?';
    const parts = [`数据 ${hms} 更新${Date.now() - freshAt < 4000 ? ' <span class="fresh-dot">已自动刷新</span>' : ''}`, `服务器时间 ${esc(d.serverNow?.replace('T', ' ') ?? '?')}（今天 ${d.serverDay} 号）`, `助手 ${esc(d.generator ?? '?')}`];
    parts.push(d.seedKnown ? `<span class="tag good" title="种子来源：${esc(d.seedSource || '商店')}">今日随机价已算</span>` : '<span class="tag warn" title="随机价种子只有服务器在开商店时下发，助手不发请求；开过一次后当天重开游戏也沿用">今日随机价未知：今天开一次任意商店后自动补上</span>');
    if (d.formulaCheck) parts.push(d.formulaCheck.same === d.formulaCheck.total ? `<span class="tag good">倍率公式与游戏一致 ${d.formulaCheck.same}/${d.formulaCheck.total}</span>` : `<span class="tag bad">倍率公式抽查不一致 ${d.formulaCheck.same}/${d.formulaCheck.total}</span>`);
    if (sample) parts.unshift('<span class="tag bad">样例数据，仅供预览</span>');
    return parts.join(' · ');
  }

  // 页底（所有子页相同）：数据状态、来源、卡带扫描进度、各种说明；扫描中默认展开
  function pageFoot(d, extra = '') {
    const p = d.packDbs;
    const scanning = data?.packDbs?.waiting > 0;
    const hint = p ? ` · 卡带 ${data.packDbs.unlocked} 张已解锁` : '';
    return `<footer class="page-foot"><details ${scanning ? 'open' : ''}><summary>数据状态与来源${hint}</summary><div class="foot-body">
      <div>${statusLine(d)}</div>
      ${(d.errors ?? []).length ? `<div>采集时有部分数据没读到：${esc(d.errors.join('；'))}</div>` : ''}
      ${packScanLine(data.packDbs)}
      ${Object.keys(d.tableDupes ?? {}).length ? `<div>游戏表里有重复的键（同键只按第一行算，要全部行的地方已按整表读）：${esc(Object.entries(d.tableDupes).map(([k, v]) => `${k} ${v} 行`).join('；'))}</div>` : ''}
      <div>${SOURCE_NOTE}</div>
      <div>F10 助手「跑商」页同样能开始 / 停止；一键日常里也有「跑商」一项（默认关）。只调游戏界面自己的按钮；路上弹出确认窗就按「取消」、跳过那一样接着跑，绝不替你付钱。</div>
      ${extra}</div></details></footer>`;
  }

  // 没有数据 / 读取中
  const bare = (sub, body) => `${pageHead(sub, false)}${body}<footer class="page-foot"><div class="foot-body"><div>${SOURCE_NOTE}</div></div></footer>`;

  // ---------- 小件 ----------
  const hint = t => `<span class="sec-hint" title="${esc(t)}">${esc(t)}</span>`;
  const hp = t => (t ? `<span class="help" title="${esc(t)}">?</span>` : '<span></span>');
  const frow = (label, ctl, help = '', cls = '') => `<div class="frow${cls ? ' ' + cls : ''}"><div class="f-label">${label}</div><div class="f-ctl">${ctl}</div>${hp(help)}</div>`;
  const lab = (name, small) => `${name}${small ? `<small>${small}</small>` : ''}`;
  const tabBtn = (v, text) => `<button class="btn sm ghost" data-act="trade-tab" data-v="${v}">${text}</button>`;
  const wrapTable = (title, hintText, inner, tools = '') => `<section class="sec"><div class="sec-head"><h2>${title}</h2>${hintText ? hint(hintText) : ''}${tools ? `<span class="sec-tools">${tools}</span>` : ''}</div><div class="sec-body flush">${inner}</div></section>`;

  function keepInput(it) {
    const k = T.key(it.type, it.itemId);
    const v = cfg().keep[k];
    return `<input class="w7" type="number" min="0" step="1" data-trade-keep="${esc(k)}" value="${v == null ? '' : esc(v)}" placeholder="${it.category === 'slime' ? '不卖' : '0'}" title="卖完至少留这么多">`;
  }

  // ---------- 今天收益 ----------
  // 账本 trade-income.json 的动作汇总（T.incomeReport）：左边 钱从哪来 / 卖了什么 / 跑了哪些图 / 素材 / 偷了谁 / 其他，右边时间线
  const hm = t => new Date(t).toLocaleTimeString('zh-CN', { hour12: false, hour: '2-digit', minute: '2-digit' });
  const lootText = (list, most = 3) => list.length ? `<span title="${esc(list.map(g => `${g.name} ×${fmt(g.n)}`).join('、'))}">${list.slice(0, most).map(g => `${esc(g.name)} ×${fmt(g.n)}`).join('、')}${list.length > most ? ` 等 ${list.length} 种` : ''}</span>` : '';
  const LINE_NAMES = { map: g => (g.n ? `跑图 ${g.n} 张` : '跑图路上'), steal: g => `偷窃 ${g.n} 次`, sell: () => '卖出', cook: () => '做料理', buy: () => '买东西', up: g => `天赋升星 ${g.n} 次`, bargain: g => `砍价 ${g.n} 次，成 ${g.ok} 次` };
  function incomePage(d) {
    const r = T.incomeReport(book, d);
    if (!r.acts.length && !r.total && !r.spent) return `<div class="layout single"><div class="layout-main"><section class="sec"><div class="empty"><b>今天还没跑过。</b>跑商、跑图每做完一步就记到这里：卖了什么、跑了哪些图、各进账多少。${tabBtn('run', '去自动跑商')}</div></section></div></div>`;
    const top = Math.max(1, r.spent, ...r.sources.map(s => s.gold));
    const bar = (name, count, gold, cls = '') => `<li class="${cls}"><span class="inc-name">${name}</span><span class="inc-bar"><i style="width:${(gold * 100 / top).toFixed(1)}%"></i></span><span class="inc-count">${count}</span><b class="num">${cls === 'out' ? '−' : ''}${fmt(gold)}</b></li>`;
    const from = `<section class="sec"><div class="sec-head"><h2>钱从哪来</h2>${hint('金币，按实际到手算')}</div><ul class="inc-bars">
      ${r.sources.map(s => bar(esc(s.name), esc(s.count), s.gold)).join('')}${r.spent > 0 ? bar('花掉', '买东西、升星', r.spent, 'out') : ''}
      <li class="sum"><span class="inc-name">净赚</span><span></span><span></span><b class="num">${fmt(r.net)}</b></li></ul></section>`;

    const soldRows = (list, name, none) => {
      const sum = list.reduce((s, x) => s + x.gold, 0);
      return `<tr class="grp"><td colspan="4">${name}</td><td class="num">${fmt(sum)}</td></tr>${list.length
        ? list.map(x => `<tr><td>${esc(x.name)}</td><td class="num">${fmt(x.n)}</td><td class="num">${x.rate ? x.rate + '%' : '—'}</td><td class="num">${x.n > 0 ? fmt(x.gold / x.n) : '—'}</td><td class="num"><b>${fmt(x.gold)}</b></td></tr>`).join('')
        : `<tr class="faint"><td colspan="5">${none}</td></tr>`}`;
    };
    const sold = wrapTable('卖了什么', '', `<table class="t"><thead><tr><th>物品</th><th class="num">数量</th><th class="num">倍率</th><th class="num">单价</th><th class="num">进账</th></tr></thead><tbody>
      ${soldRows(r.sold.filter(x => x.dish), '料理', '今天没卖料理')}${soldRows(r.sold.filter(x => !x.dish), '素材', cfg().sellRaw ? '今天没卖素材' : '没卖：「允许出售多余原材料」关着，素材留着做菜')}</tbody></table>`);

    const did = m => [m.absorb ? '吸收' : '', m.summon ? '召集' : '', m.overwhelm ? '压制' : '', m.picked ? `捡 ${m.picked} 个` : ''].filter(Boolean).join(' · ');
    const noLog = '<span class="faint">没记</span>';
    const maps = !r.maps.length && !r.mapLoose ? '' : wrapTable(`跑了哪些图 · ${r.maps.length} 张`, r.lootValue > 0 ? '素材按出售日价估，不算进账' : '', `<table class="t"><thead><tr><th>地图</th><th>做了什么</th><th>拿到的素材</th><th class="num">素材约值</th><th class="num">金币</th></tr></thead><tbody>
      ${r.maps.map(m => `<tr><td>${esc(m.name)} <small class="muted">${esc(m.pack)}</small></td><td>${did(m)}</td><td>${lootText(m.loot) || (m.log ? noLog : '—')}</td><td class="num">${m.value > 0 ? fmt(m.value) : '—'}</td><td class="num">${m.gold > 0 ? `<b>${fmt(m.gold)}</b>` : m.log ? noLog : '—'}</td></tr>`).join('')}
      ${r.mapLoose > 0 ? `<tr class="grp"><td colspan="4">没逐张记的合计</td><td class="num">${fmt(r.mapLoose)}</td></tr>` : ''}</tbody></table>`);

    const loot = !r.loot.length ? '' : wrapTable(`拿到的素材 · 约值 ${fmt(r.lootValue)}`, '按出售日价估；做成料理再卖通常更多', `<table class="t"><thead><tr><th>素材</th><th class="num">数量</th><th class="num">约值金币</th></tr></thead><tbody>
      ${r.loot.map(g => `<tr><td>${esc(g.name)}</td><td class="num">${fmt(g.n)}</td><td class="num">${fmt(g.value)}</td></tr>`).join('')}</tbody></table>`);

    const stolen = !r.stolen.length ? '' : wrapTable(`偷了谁 · ${r.stolen.length} 人`, '', `<table class="t"><thead><tr><th>NPC</th><th class="num">次数</th><th>拿到的素材</th><th class="num">金币</th></tr></thead><tbody>
      ${r.stolen.map(s => `<tr><td>${esc(s.name)}${s.pack ? ` <small class="muted">${esc(s.pack)}</small>` : ''}</td><td class="num">${s.n}</td><td>${lootText(s.loot) || (s.log ? noLog : '—')}</td><td class="num">${s.gold > 0 ? `<b>${fmt(s.gold)}</b>` : s.log ? noLog : '—'}</td></tr>`).join('')}
      ${r.stealLoose > 0 ? `<tr class="grp"><td colspan="3">没逐次记的合计</td><td class="num">${fmt(r.stealLoose)}</td></tr>` : ''}</tbody></table>`);

    const potion = n => (n > 0 ? `天赋神药 ${fmt(n)}` : '—');
    const others = [
      ...r.cooked.map(c => ['做料理', `${esc(c.name)} ×${fmt(c.n)}`, potion(c.potion)]),
      ...r.bought.map(b => ['买东西', b.what.map(x => `${esc(x.name)}${x.n ? ` ×${fmt(x.n)}` : ''}`).join('、'), `金币 ${fmt(b.cost)}`]),
      ...r.ups.map(u => ['天赋升星', `${esc(u.name)} ${esc(u.from)} → ${esc(u.to)}`, `金币 ${fmt(u.cost)}`]),
      ...(r.cuts.n ? [['砍价', `${r.cuts.n} 次，成 ${r.cuts.ok} 次`, potion(r.cuts.potion)]] : []),
    ];
    const other = !others.length ? '' : wrapTable('做菜、买东西、升星', r.potion > 0 ? `今天共花天赋神药 ${fmt(r.potion)}` : '', `<table class="t"><thead><tr><th>动作</th><th>内容</th><th class="num">花费</th></tr></thead><tbody>${others.map(([a, b, c]) => `<tr><td>${a}</td><td>${b}</td><td class="num">${c}</td></tr>`).join('')}</tbody></table>`);

    const line = [...r.line].reverse().map(g => {
      const money = g.gold - g.cost;
      const span = hm(g.from) === hm(g.to) ? hm(g.from) : `${hm(g.from)}–${hm(g.to)}`;
      const sub = g.k === 'bargain' ? '' : g.names.slice(0, 4).map(esc).join('、') + (g.names.length > 4 ? ` 等 ${g.names.length} 个` : '');
      return `<li><time>${span}</time><div><b>${(LINE_NAMES[g.k] ?? (() => '其他'))(g)}</b>${sub ? `<small title="${esc(g.names.join('、'))}">${sub}</small>` : ''}</div><span class="num${money < 0 ? ' out' : ''}">${money ? `${money > 0 ? '+' : '−'}${fmt(Math.abs(money))}` : ''}</span></li>`;
    }).join('');
    const side = `<section class="sec"><div class="sec-head"><h2>今天的动作</h2>${hint('新的在上')}</div><ol class="inc-line">${line || '<li><div>还没有动作</div></li>'}</ol>
      ${r.fromLog ? '<div class="note">标「没记」的是旧插件跑的：从日志补的，只有每一轮的金币合计，没有素材。</div>' : ''}</section>`;
    return `<div class="layout"><div class="layout-main">${from}${sold}${maps}${loot}${stolen}${other}</div><div class="layout-side">${side}</div></div>`;
  }

  // ---------- 今天卖什么 ----------
  function todayPage(d) {
    const t = T.today(d, cfg());
    const rows = t.items.map(it => `<tr${it.sell > 0 ? '' : ' class="faint"'}>
      <td><b>${esc(it.name)}</b><br><small class="muted">${esc(it.catName)}</small></td>
      <td>${esc(it.shopName)}</td><td class="num">${100 + it.highRate}%</td>
      <td class="num">${fmt(it.owned)}</td><td>${keepInput(it)}${it.keepFor ? `<br><small class="muted">实留 ${fmt(it.keep)}</small>` : ''}</td><td><small>${esc(it.keepFor || '—')}</small></td>
      <td class="num"><b>${fmt(it.sell)}</b></td><td class="num">${fmt(it.high)}</td><td class="num"><b>${fmt(it.income)}</b></td>
      <td><small class="muted">${esc(it.note)}</small></td></tr>`).join('');
    const shops = t.shops.map(g => `<li><div><span class="r-title">${esc(g.name)}</span><span class="r-sub">${g.items.map(x => `${esc(x.name)} ×${fmt(x.sell)}`).join('、')}</span></div><b class="num">${fmt(g.income)}</b></li>`).join('');
    const main = t.items.length
      ? `<ul class="rows">${shops}</ul><table class="t"><thead><tr><th>物品</th><th>去哪家卖</th><th class="num">倍率</th><th class="num">拥有</th><th>保留</th><th>留给哪道菜</th><th class="num">卖</th><th class="num">单价</th><th class="num">进账</th><th></th></tr></thead><tbody>${rows}</tbody></table>`
      : `<div class="empty"><b>今天没有要卖的。</b>出售日没有背包里有的东西，或扣完保留量不剩。${tabBtn('recipes', '去料理利润看做什么最赚')}</div>`;
    const good = t.good.length ? wrapTable('今天随机价也不错的', '不是出售日，倍率 ≥ 110%',
      `<table class="t"><thead><tr><th>物品</th><th>最高那家</th><th class="num">倍率</th><th class="num">单价</th><th class="num">拥有</th><th>出售日</th></tr></thead><tbody>
      ${t.good.map(s => `<tr><td>${esc(s.name)}</td><td>${esc(s.shopName)}</td><td class="num">${s.today.rate}%</td><td class="num">${fmt(s.today.price)}</td><td class="num">${fmt(s.owned)}</td><td>${s.highDay ? `${s.highDay} 号 +${s.highRate}%` : '—'}</td></tr>`).join('')}</tbody></table>`)
      : (t.seedKnown ? '' : '<section class="sec"><div class="empty"><b>今天各店的随机价还没算。</b>等种子（进游戏开一次商店）；出售日的价不靠种子，上表照算。</div></section>');
    const nd = nextDaysSide(d);
    return `<div class="layout"><div class="layout-main">
      ${wrapTable(`今天卖什么 · ${t.day} 号`, `预计进账 ${fmt(t.income)} 金币`, main)}${good}</div>
      <div class="layout-side">${nd}</div></div>`;
  }

  // 接下来 7 天出售日：料理成品，按每份净赚排
  function nextDaysSide(d) {
    if (!d.serverDate) return '';
    const g = T.monthGrid(d.serverDate);
    const rs = T.recipes(d, cfg()).filter(r => r.sell && r.sellDay > 0);
    const list = [];
    for (let i = 1; i <= 7; i++) {
      const day = ((g.today - 1 + i) % g.days) + 1;
      for (const r of rs) if (r.sellDay === day) list.push({ i, day, name: r.name || r.result, profit: r.profit });
    }
    list.sort((a, b) => b.profit - a.profit);
    const body = list.length
      ? `<ul class="rows">${list.map(x => `<li><div><span class="r-title">${esc(x.name)}</span><span class="r-sub">${x.day} 号 · ${x.i} 天后</span></div><span class="num">净赚 ${fmt(x.profit)}</span></li>`).join('')}</ul>`
      : '<div class="empty">接下来 7 天没有料理成品的出售日。</div>';
    return `<section class="sec"><div class="sec-head"><h2>接下来 7 天出售日</h2>${hint('料理成品，每份净赚')}</div>${body}</section>`;
  }

  // ---------- 自动跑商 ----------
  const get = (o, path) => path.split('.').reduce((x, k) => (x == null ? undefined : x[k]), o);
  function setPath(o, path, v) { const ks = path.split('.'); let x = o; for (const k of ks.slice(0, -1)) x = (x[k] ??= {}); x[ks.at(-1)] = v; }
  const pv = path => { const v = get(cfg(), path); return v === undefined ? get(T.PLAN_DEFAULT, path) : v; };
  const sw = path => `<input type="checkbox" class="sw" data-tp="${path}" ${pv(path) ? 'checked' : ''}>`;
  const numIn = (path, w = 5, max = '') => `<input class="w${w}" type="number" min="0" ${max ? `max="${max}"` : ''} step="1" data-tp="${path}" value="${esc(pv(path) ?? 0)}">`;
  // 一个开关选项 = 一行：标签（+ 一行小字）| 开关 | ?
  const optRow = (path, name, small, help) => frow(lab(name, small), sw(path), help);

  function step(id, onPath, name, sum, body, more) {
    const on = !!pv(onPath), open = openSteps.has(id);
    const btn = more ?? `<button class="step-more" data-act="trade-step" data-v="${id}">${open ? '收起 ▴' : '设置 ▾'}</button>`;
    return `<li class="step${on ? '' : ' off'}${open ? ' open' : ''}" data-step="${id}"><div class="step-head">${sw(onPath)}<span class="step-name">${name}</span><span class="step-sum">${on ? sum : '跳过'}</span>${btn}</div>
      <div class="step-body">${open || more ? (typeof body === 'function' ? body() : body) : ''}</div></li>`;
  }

  function stepsSec(d) {
    // 吸收：按材料缺口推荐卡带
    const absorbBody = () => {
      const ab = T.absorbSuggest(d, { ...cfg(), cook: { ...T.PLAN_DEFAULT.cook, ...(cfg().cook ?? {}) } });
      const chosen = new Set(pv('absorb.packs') ?? []);
      if (!ab.known) return frow(lab('进哪些卡带', '要用助手 0.1.21 进游戏后才有吸收物件数据'), '<small class="muted">还没有数据</small>');
      const gaps = ab.gaps.length ? `缺：${ab.gaps.slice(0, 6).map(g => `${g.name} 差 ${g.short}`).join("、")}${ab.gaps.length > 6 ? ` 等 ${ab.gaps.length} 种` : ""}` : '没有缺口（赚钱的料理做满都不缺卡住份数的材料）';
      const packs = ab.packs.filter(p => p.boxes > 0).slice(0, 12).map(p => `<label><input type="checkbox" data-tp-pack="${p.packId}" ${chosen.has(p.packId) ? 'checked' : ''}> ${esc(p.name)}<small class="muted">（宝箱 ${p.boxes}${p.value > 0 ? `，约 ${fmt(p.value)} 金币` : ''}${p.covers.length ? `，补 ${esc(p.covers.map(c => c.name).join('/'))}` : ''}）</small></label>`).join('');
      return frow(lab('进哪些卡带', esc(gaps)), packs || '<small class="muted">没有推荐的卡带</small>', '每天次数有限：从没开的宝箱最值钱的图开始，一张图吸收一次，用到今天次数满。勾了就只去勾的卡带，都不勾 = 全部已解锁的。「跑图」也开着时并到跑图里做');
    };
    const allShops = d.shops ?? [];
    const hasReach = allShops.some(s => typeof s.reach === 'boolean');
    const shops = allShops.filter(s => hasReach ? s.reach === true : (s.priceList || s.npc || s.map));
    const loopShop = Number(pv('loop.shop')) || 0;
    const picked = loopShop ? allShops.find(s => s.id === loopShop) : null;
    const shopOpts = shops.slice();
    if (picked && !shopOpts.some(s => s.id === picked.id)) shopOpts.push(picked);
    const shopSel = `<select data-tp="loop.shop"><option value="0">选商人</option>${shopOpts.map(s => `<option value="${s.id}" ${s.id === loopShop ? 'selected' : ''}>${esc(T.shopLabel(d, s.id))}${hasReach && s.reach === false ? '（暂不可达）' : ''}</option>`).join('')}</select>`;
    const buySum = [pv('buy.discount') ? '先砍价' : '不砍价', pv('buy.takeover') ? '助手接管收藏' : '只买你收藏的', pv('buy.potion') ? '天赋神药不够用金币补' : ''].filter(Boolean).join(' · ');
    const nPacks = (pv('absorb.packs') ?? []).length;
    const cookMax = +pv('cook.max') || 0;
    const cookSum = [cookMax > 0 ? `每道最多 ${cookMax} 份` : '做满（不限份数）', pv('cook.buy') ? '素材不够先买' : ''].filter(Boolean).join(' · ');
    const loopSum = loopShop ? `${T.shopLabel(d, loopShop)} × ${+pv('loop.count') || 0} 次` : '没选商人';
    const items = [
      step('buy', 'buy.on', '砍价 + 买东西', buySum, () =>
        optRow('buy.discount', '买东西前先砍价', '砍一次对所有卡带的店都生效', '砍一次价对商店里所有卡带的店都生效，一键购买全部收藏一次买完；钻石和抽卡相关的不买') +
        optRow('buy.takeover', '助手接管收藏', '按利润挑，买完恢复你的收藏', '按利润挑：今天能高价卖、或赚钱料理缺的限购食材；买前把收藏设成这一份，买完恢复你原来的收藏；关掉 = 只买你自己收藏的') +
        optRow('buy.potion', '天赋神药不够先买', '吸收 / 偷窃 / 砍价要用，金币买', '吸收 / 偷窃 / 砍价要用的天赋神药不够时，在商店用金币补买')),
      step('absorb', 'absorb.on', '吸收', pv('map.on') ? '并到跑图里做' : nPacks ? `${nPacks} 张卡带里最值钱的图` : '最值钱的图先吸收', absorbBody),
      step('cook', 'cook.on', '料理', cookSum, () =>
        frow(lab('每道最多做几份', '成品今天是出售日就做满'), `${numIn('cook.max', 6)} <span class="unit">份（0 = 不限）</span>`, '按每份利润从高到低分素材，做到最紧缺的素材用完') +
        optRow('cook.buy', '素材不够先去商人那买', '吸收、买来的素材都按免费算', '素材不够的料理，先去商人那把素材买齐再做') +
        optRow('cook.reserve', '出售前给料理留素材', '出售日只卖多出来的', '学会了、做成菜比直接卖素材赚的配方，按做满能做的份数留素材，出售日只卖多出来的；料理没开也留，只是不算能买到的素材')),
      step('sell', 'sell', '出售', cfg().sellRaw ? '料理 + 原材料' : '只卖料理', () =>
        frow(lab('卖什么、留多少', '分类开关、保留量在这两页里改'), `${tabBtn('settings', '出售设置')} ${tabBtn('today', '今天卖什么')}`, '今天是出售日的物品才会卖')),
      step('steal', 'steal.on', '偷窃', `最多 ${+pv('steal.max') || 0} 次`, () =>
        frow(lab('这一轮最多偷几次', '每个能偷的 NPC 每周一次'), `${numIn('steal.max', 4)} <span class="unit">次</span>`, '本周偷过的跳过；排在出售后面（偷窃失败会降声望，声望不够有的东西卖不了）')),
      step('loop', 'loop.on', '循环砍价', loopSum, () =>
        frow(lab('找哪个商人', '刷砍价天赋经验'), shopSel, '找商人 → 砍价 → 关店，刷砍价天赋经验') +
        frow(lab('砍几次'), `${numIn('loop.count', 4, 200)} <span class="unit">次（最多 200）</span>`)),
      step('map', 'map.on', '跑图', '在「跑图」子页设置', '', '<button class="step-more" data-act="trade-tab" data-v="mapRun">去设置 ›</button>'),
    ];
    return `<section class="sec"><div class="sec-head"><h2>这一轮做什么</h2>${hint('按顺序做，没开的跳过；改了立刻写给助手')}</div>
      <ul class="steps">${items.join('')}</ul>
      <div class="sec-sub">保底</div>
      ${optRow('talentUp', '天赋熟练度满了自动升级', '只花金币和天赋技能书')}
      ${frow('天赋神药至少留', `${numIn('crystalFloor')} <span class="unit">个（0 = 不限）</span>`, '默认不限；只有钻石和抽卡相关的算付费，一律不碰')}
      ${frow('金币至少留', `${numIn('goldFloor', 8)} <span class="unit">（0 = 不限）</span>`, '默认不限；只有钻石和抽卡相关的算付费，一律不碰')}</section>`;
  }

  function lastSec() {
    const st = status;
    const running = !!st?.running;
    const lvl = st?.level >= 2 ? 'bad' : st?.level === 1 ? 'warn' : 'good';
    let body;
    if (!st) body = '<div class="empty"><b>还没有跑商状态。</b>要用游戏内助手 0.1.21 及以上，进游戏后约 5 秒写出 <code>trade-status.json</code>。</div>';
    else {
      const stepsDone = (st.steps ?? []).map(x => `<li>${esc(x)}</li>`).join('');
      const lines = (st.lines ?? []).slice(-14).map(x => `<div>${esc(T.zhLevel(x))}</div>`).join('');
      body = `<div class="sec-body"><div class="res-line">${running ? `<span class="tag info">正在跑</span> ${esc(st.step)}` : st.result ? `<span class="tag ${lvl}">上一轮</span> ${esc(st.result)}` : '<span class="tag">空闲</span>'}</div>
        <div class="res-meta">助手 ${esc(st.version ?? '?')} · 状态 ${when(st.at)}${st.source ? ` · 上次由 ${esc(st.source)} 开始` : ''}</div>
        ${stepsDone ? `<ul class="res-steps">${stepsDone}</ul>` : ''}
        ${lines ? `<details class="cgroup" ${running ? 'open' : ''}><summary>最近的日志（完整的在 captures/account/trade.log）</summary><div class="res-log">${lines}</div></details>` : ''}</div>`;
    }
    return `<section class="sec"><div class="sec-head"><h2>上一轮结果</h2>${st ? hint(`天赋神药 ${fmt(st.crystal)} · 金币 ${fmt(st.gold)}`) : ''}</div>${body}</section>`;
  }

  function previewSec() {
    const preview = status?.preview ?? [];
    const body = preview.length ? `<table class="t"><thead><tr><th>物品</th><th class="num">有</th><th class="num">留</th><th>留给哪道菜</th><th class="num">卖</th><th class="num">倍率</th><th class="num">约进账</th><th></th></tr></thead><tbody>
      ${preview.map(x => `<tr${x.sell > 0 ? '' : ' class="faint"'}><td>${esc(x.name)}</td><td class="num">${fmt(x.owned)}</td><td class="num">${fmt(x.keep)}</td><td><small>${esc(x.keepFor || '—')}</small></td><td class="num"><b>${fmt(x.sell)}</b></td><td class="num">${x.rate}%</td><td class="num">${fmt(x.income)}</td><td><small class="muted">${esc(x.note)}</small></td></tr>`).join('')}</tbody></table>`
      : '<div class="empty"><b>助手算的今日出售表是空的。</b>今天出售日没有背包里有的东西，或助手还没算。</div>';
    return wrapTable('助手算的今天出售表', preview.length ? `${status?.previewNote ?? ''}：按游戏里的实时背包和上面的设置算，跑的时候照这张表卖` : '', body);
  }

  // 天赋：跑商 / 跑图用到的天赋谁带、几级、经验、这一级效果；最该先练哪个（插件 0.1.23 起，trade-data.json 的 talents）
  function talentSide(d) {
    const tl = T.talents(d);
    const open = openSteps.has('talent');
    const tools = tl.known ? `<button class="btn sm ghost" data-act="trade-step" data-v="talent">${open ? '收起全表' : '看全表'}</button>` : '';
    const body = !tl.known ? '<div class="empty">要用游戏内助手 0.1.23 进游戏后才有天赋体检数据。</div>'
      : tl.advice.length ? `<ul class="side-list">${tl.advice.slice(0, 2).map(a => `<li>${esc(a.text)}</li>`).join('')}</ul>` : '<div class="empty">天赋都够用，没有要先练的。</div>';
    return `<section class="sec"><div class="sec-head"><h2>天赋体检</h2>${hint('最该先做的')}<span class="sec-tools">${tools}</span></div>${body}</section>`;
  }
  function talentFull(d) {
    const tl = T.talents(d);
    if (!tl.known) return '';
    const row = t => {
      const h = t.bestHolder;
      const who = h ? esc(h.name) : `<span class="faint">${t.mine.length ? esc(t.mine.map(x => x.name).join(' / ')) + '（体力 0）' : '没有：' + esc(t.missing.slice(0, 3).join(' / '))}</span>`;
      const lv = h ? `${esc(h.levelName)} <small class="muted">${h.level}/${h.maxLevel}</small>` : '—';
      const exp = h ? (h.level >= h.maxLevel ? '满级' : `${fmt(h.levelExp)} / ${fmt(h.needExp)}${h.expFull ? ' <b>可升级</b>' : ''}`) : '—';
      const today = t.dailyLimit > 0 && t.usedToday >= 0 ? `${t.usedToday}/${t.dailyLimit}` : '';
      return `<tr${t.usable ? '' : ' class="faint"'}><td>${esc(t.name || t.key)}<br><small class="muted">${esc(t.purpose)}</small></td><td>${who}</td><td>${lv}</td><td class="num">${exp}</td><td>${esc(h?.effect ?? '')}${h ? `<br><small class="muted">每次 ${h.catalyst} 天赋神药，得 ${h.getExp} 经验${today ? `；今天 ${today}` : ''}</small>` : ''}</td></tr>`;
    };
    return `<section class="sec"><details class="sec-fold" data-fold="talent" ${openSteps.has('talent') ? 'open' : ''}><summary>天赋体检全表</summary>
      ${tl.advice.length ? `<div class="note"><b>最该先做：</b>${tl.advice.slice(0, 4).map(a => esc(a.text)).join('<br>')}</div>` : ''}
      <table class="t"><thead><tr><th>天赋</th><th>谁带</th><th>档位</th><th class="num">经验</th><th>这一级效果</th></tr></thead><tbody>${tl.rows.map(row).join('')}</tbody></table>
      <div class="note">跑商一轮开始前助手先体检：没有能用的就跳过那一步（日志写原因），熟练度满了、材料够的自动升级（只花金币和天赋技能书，可在上面关掉）。数据来自游戏内助手读的角色天赋和天赋表；「能用」= 有这个角色且体力大于 0；要进游戏才刷新。</div></details></section>`;
  }

  // 今天的采购单：助手跑过就显示它实际用的那一份（trade-buy-sheet.json，当天的），没跑过显示终端按 trade-data.json 的预估
  function buySheetInfo(d, c) {
    const today = d.serverDate || String(d.serverNow || '').slice(0, 10);
    const real = sheet && (!today || sheet.day === today) ? sheet : null;
    const est = real ? null : T.buySheet(d, { sellCats: c.sellCats, keep: c.keep, cook: { ...T.PLAN_DEFAULT.cook, ...(c.cook ?? {}) }, crystalFloor: c.crystalFloor, sell: c.sell ?? T.PLAN_DEFAULT.sell, sellRaw: c.sellRaw }, 0);
    return {
      real, lots: real ? real.lots : est.lots, cost: real ? real.cost : est.cost, score: real ? real.score : est.score,
      title: real ? `助手的采购单 · ${esc(real.day)}（${real.pct > 0 ? `砍价 ${real.pct}%` : '不砍价'}）` : '今天的采购单（终端预估，按今天各店价、不砍价）',
      note: real ? '助手这一轮实际照这张单子买；「收藏一键买」= 设成游戏收藏后一键购买，买完恢复你原来的收藏。'
        : (d.seedKnown ? '按 trade-data.json 里今天的种子价算；助手跑的时候会重新读价格，再比较砍价和不砍价哪个划算。' : '还没有今天的商店种子（进游戏开一次商店才有），下面按表价估。'),
    };
  }
  function buySheetSide(d) {
    const i = buySheetInfo(d, cfg());
    const open = openSteps.has('sheet');
    return `<section class="sec"><div class="sec-head"><h2>今天的采购单</h2>${hint(i.real ? '助手实际用的' : '终端预估')}<span class="sec-tools"><button class="btn sm ghost" data-act="trade-step" data-v="sheet">${open ? '收起全表' : '看全表'}</button></span></div>
      <dl class="kv"><dt>要买几样</dt><dd>${i.lots.length}</dd><dt>花费</dt><dd>${fmt(i.cost)}<small>金币</small></dd><dt>预计净赚</dt><dd>${fmt(i.score)}<small>金币</small></dd></dl></section>`;
  }
  function buySheetFull(d) {
    const i = buySheetInfo(d, cfg());
    const blind = i.real ? 0 : new Set(i.lots.filter(l => l.unknown).map(l => l.shop)).size;
    const rows = i.lots.map(l => `<tr><td>${esc(l.name)}</td><td>${esc(i.real ? (l.pack || `商店 ${l.shop}`) : l.shopName)}</td><td class="num">${fmt(l.units)}</td><td class="num">${(+l.each).toFixed(1)}</td><td class="num">${fmt(l.cost)}</td><td>${l.whole ? '收藏一键买' : '单件买'}</td><td><small class="muted">${esc(l.why)}</small></td></tr>`).join('');
    return `<section class="sec"><details class="sec-fold" data-fold="sheet" ${openSteps.has('sheet') ? 'open' : ''}><summary>${i.title} · 共 ${fmt(i.cost)} 金币，预计净赚 ${fmt(i.score)}</summary>
      ${i.lots.length ? `<table class="t"><thead><tr><th>买什么</th><th>在哪家</th><th class="num">数量</th><th class="num">单价</th><th class="num">花费</th><th>怎么买</th><th>为什么选这家</th></tr></thead><tbody>${rows}</tbody></table>` : '<div class="empty"><b>今天没有要买的。</b>没有赚钱料理缺素材，也没有今天能高价卖、又比买价高的食材。</div>'}
      ${blind ? `<div class="note">有 ${blind} 家店还没读到今天已经买了几个（重开游戏后开一次商店就有），这里按没买过算，实际能买的可能更少。</div>` : ''}
      <div class="note">${i.note}</div></details></section>`;
  }

  function runPage(d) {
    return `<div class="layout"><div class="layout-main">${stepsSec(d)}${lastSec()}${previewSec()}${talentFull(d)}${buySheetFull(d)}</div>
      <div class="layout-side">${talentSide(d)}${buySheetSide(d)}</div></div>`;
  }

  // ---------- 跑图 ----------
  // 助手 0.1.29 起：进度和天赋次数来自助手写的 trade-status.json 的 map（30 秒算一次；按图的细数要进过那张卡带才读得到）
  function mapRunPage() {
    const st = status;
    const running = !!st?.running;
    const ms = st?.map;
    const startMap = running ? '' : `<button class="btn sm" data-act="trade-start-map" ${startBlock() ? `disabled title="${esc(startBlock())}"` : ''}>只跑图</button>`;
    // 狩猎场（宝箱 / 奖励怪 / 一次性物件总数全是 0，材料只从战斗奖励出）：花行动力扫荡，归一键日常的「狩猎」，不算跑图的图
    const isHunt = m => m.left === 0 && m.progress && !(m.progress.chestTotal > 0 || m.progress.monTotal > 0 || m.progress.onceTotal > 0);
    const hunts = (ms?.maps ?? []).filter(isHunt);
    const allMaps = (ms?.maps ?? []).filter(m => !isHunt(m));
    // 剧情没打完的卡带助手不进（进去会自动播剧情，通往别的图的门也没开）
    const unread = [...new Map(allMaps.filter(m => m.story > 0).map(m => [m.pack, m.packName])).values()];
    const maps = allMaps.filter(m => !(m.story > 0));
    const absorbT = ms?.talents?.absorb;
    const absorbLeft = absorbT?.ok && absorbT.limit > 0 ? Math.max(0, absorbT.limit - Math.max(0, absorbT.used)) : 0;
    // 助手按账号里实际有的角色算好的今天安排；旧版助手没有这一项，只按吸收次数排
    const quota = ms?.quota;
    const order = quota ? maps.filter(m => m.order >= 0).sort((a, b) => a.order - b.order) : T.mapOrder(maps, absorbLeft);
    const chosen = new Set(pv('map.packs') ?? []);
    const packs = [...new Map(maps.filter(m => m.open).map(m => [m.pack, m.packName])).entries()];
    const packChecks = packs.map(([id, name]) => `<label><input type="checkbox" data-tp-map-pack="${id}" ${chosen.has(id) ? 'checked' : ''}> ${esc(name)}</label>`).join('') || '<small class="muted">还没有数据</small>';
    const form = `<div class="fgroup"><header><h3>跑图设置</h3><small>每张图召集 → 压制 → 探查 → 吸收，再走过去拿吸收收不到的</small><span class="sec-tools">${startMap}</span></header>
      ${optRow('map.on', '自动跑图', '接在一键跑商后面跑', 'F10 同一个开关，两边同步')}
      ${optRow('map.talents', '用召集 / 压制 / 探查 / 吸收', '探查让隐藏宝箱显形，再一起吸收')}
      ${optRow('map.collect', '走过去拿吸收收不到的', '独特宝箱、遗失硬币、场景物品（含探查后才能拿的）')}
      ${optRow('map.way', '激活传送点', '路过的图上没激活的传送点')}
      ${optRow('map.speed', '赶路时自动用加速跑', '飞奔天赋，路远才用')}
      ${optRow('map.hide', '路上有守卫或压制不掉的怪时隐身', '隐身天赋；被守卫看见会被赶回起点')}
      ${optRow('map.spread', '按吸收次数分到每天跑', '关掉就一天全跑完')}
      ${optRow('map.walk', '宝箱也走过去开', '吸收次数一周都不够时，每天分几张')}
      ${frow('每轮最多几张图', `${numIn('map.max', 4)} <span class="unit">张（0 = 不限）</span>`)}
      ${frow(lab('只跑哪些卡带', '都不选 = 全部'), packChecks)}</div>`;
    const prog = m => {
      const p = m.progress;
      if (!p) return '<small class="muted">没读到（进过这张卡带后补上）</small>';
      if (p.openKnown === false) return `<small class="muted">本周还没进过：宝箱 ${p.chestTotal} 个${p.onceTotal > 0 ? ` · 一次性 ${p.onceTotal} 个` : ''}</small>`;
      const part = (a, b, label) => b > 0 ? `${label} ${a}/${b}` : '';
      return `<small>${[part(p.chestOpen, p.chestTotal, '宝箱'), part(p.monDone, p.monTotal, '怪'), part(p.onceDone, p.onceTotal, '一次性'), part(p.wayDone, p.wayTotal, '传送点')].filter(Boolean).join(' · ') || '没有可拿的'}</small>${p.note ? ` <small class="muted">${esc(p.note)}</small>` : ''}`;
    };
    const rows = order.map((m, i) => `<tr><td class="num">${m.later ? '<small class="muted">后几天</small>' : i + 1}</td><td>${esc(m.packName)}</td><td>${esc(m.name)}${m.gap ? ' <span class="tag warn">料理缺口</span>' : ''}</td><td>${prog(m)}</td><td class="num">${m.left < 0 ? '—' : m.left}</td><td class="num">${m.value > 0 ? fmt(m.value) : '—'}</td></tr>`).join('');
    const done = maps.filter(m => m.left === 0);
    const tomorrow = ms?.tomorrow ?? [];
    let progress;
    if (!ms) progress = `<section class="sec"><div class="sec-head"><h2>本周各图进度</h2></div><div class="empty"><b>还没有跑图数据。</b>要用游戏内助手 0.1.29 及以上，进游戏后约 30 秒写出。</div></section>`;
    else if (ms.error) progress = `<section class="sec"><div class="sec-head"><h2>本周各图进度</h2></div><div class="empty">${esc(ms.error)}</div></section>`;
    else progress = wrapTable('本周各图进度', quota ? `今天还能吸收 ${quota.absorb} 张${quota.walk > 0 ? `、走过去开 ${quota.walk} 张` : ''}${quota.later > 0 ? `，留到后面 ${quota.later} 张（还有 ${quota.days} 天，每天吸收 ${quota.daily} 次）` : ''}；周重置 ${ms.week || '?'}`
        : `有材料的图 ${maps.length} 张；最值钱的 ${absorbLeft} 张先跑（今天还能吸收 ${absorbLeft} 次）；周重置 ${ms.week || '?'}`,
      `${tomorrow.length ? `<div class="note">上一轮留到明天：${esc(tomorrow.join('；'))}</div>` : ''}<table class="t"><thead><tr><th class="num">顺序</th><th>卡带</th><th>地图</th><th>本周进度</th><th class="num">剩</th><th class="num" title="没开的宝箱里食物 / 材料的期望数量 × 出售日价；出料理缺口素材的按 1.5 倍">约值金币</th></tr></thead><tbody>${rows || '<tr><td colspan="6"><small class="muted">本周都跑完了</small></td></tr>'}</tbody></table>`);
    const tal = k => { const t = ms?.talents?.[k]; if (!t) return '?'; if (!t.ok) return '没有能用的角色'; return t.limit > 0 && t.used >= 0 ? `剩 ${t.limit - t.used}<small>/ ${t.limit}</small>` : '?'; };
    const side = !ms ? '' : `<section class="sec"><div class="sec-head"><h2>今天剩余次数</h2></div>
      <dl class="kv"><dt>召集</dt><dd>${tal('summon')}</dd><dt>压制</dt><dd>${tal('overwhelm')}</dd><dt>吸收</dt><dd>${tal('absorb')}</dd></dl></section>
      <section class="sec"><div class="sec-head"><h2>本周统计</h2></div>
      <dl class="kv"><dt>有材料的图</dt><dd>${maps.length}<small>张</small></dd><dt>读到进度</dt><dd>${maps.filter(m => m.left >= 0).length}<small>张</small></dd><dt>已拿完</dt><dd>${done.length}<small>张</small></dd><dt>周重置</dt><dd>${esc(ms.week || '?')}</dd></dl>
      ${unread.length ? `<div class="note">剧情没打完、助手不进的卡带 ${unread.length} 张：${esc(unread.join('、'))}</div>` : ''}
      ${hunts.length ? `<div class="note">另有 ${hunts.length} 张是狩猎场（花行动力打），归一键日常的「狩猎」。</div>` : ''}</section>`;
    return `<div class="layout"><div class="layout-main">${form}${progress}</div><div class="layout-side">${side}</div></div>`;
  }
  const mapFootExtra = () => {
    const ms = status?.map;
    return ms?.packCache ? `<div>有材料的卡带：已解锁 ${ms.packCache.unlocked} 张（结构已有 ${ms.packCache.ready}），未解锁 ${ms.packCache.locked} 张不跑；本周进度每 30 秒实时读${(ms.packCache.pending ?? []).length ? `；还没扫到：${esc(ms.packCache.pending.join('、'))}` : ''}</div>` : '';
  };

  // ---------- 出售设置 ----------
  function settingsPage() {
    const c = cfg();
    const cats = Object.keys(T.DEFAULT_SELL).map(k => {
      const on = c.sellCats[k] ?? T.DEFAULT_SELL[k];
      return `<label><input type="checkbox" data-trade-cat="${k}" ${on ? 'checked' : ''}> ${esc(T.CAT[k])}</label>`;
    }).join('');
    return `<div class="layout single"><div class="layout-main"><div class="fgroup"><header><h3>出售范围</h3><small>自动跑商出售时照这份设置（改了立刻写给助手）</small></header>
      ${frow(lab('允许出售多余原材料', '默认只卖做好的料理成品'), `<input type="checkbox" class="sw" data-trade-raw ${c.sellRaw ? 'checked' : ''}>`, '默认关：只卖做好的料理成品，料理素材、吸收 / 买来的材料都留在背包里；打开才按下面的分类、做满料理后卖剩余。F10 跑商页同一个开关，两边同步。')}
      ${frow(lab('出售哪些分类', c.sellRaw ? '' : '原材料开关关着，只有「料理」生效'), cats, '', c.sellRaw ? '' : 'off')}
      ${frow(lab('史莱姆、其他物品保留量', '在「今天卖什么」表里填'), tabBtn('today', '去今天卖什么'), '史莱姆按数量留：没填保留量的史莱姆不卖。其他物品的保留量同样在表里填，默认 0。')}</div></div></div>`;
  }

  // ---------- 出售日历 ----------
  // 左边当月月历（周一开头，按服务器日期），右边点哪天看哪天（默认今天）
  let calDay = 0, calOwned = false;
  function calendarPage(d) {
    const cal = T.calendar(d);
    const byDay = new Map(cal.map(g => [g.day, g.items]));
    const grid = T.monthGrid(d.serverDate);
    const day = calDay > 0 ? calDay : grid.today;
    const c = cfg();
    const week = ['一', '二', '三', '四', '五', '六', '日'];
    const cell = x => {
      if (!x) return '<div class="cal-cell blank"></div>';
      const n = (byDay.get(x.day) ?? []).length;
      const mine = (byDay.get(x.day) ?? []).filter(i => i.owned > 0).length;
      const cls = ['cal-cell', n ? '' : 'empty', x.day === grid.today ? 'today' : '', x.day === day ? 'sel' : '', x.day < grid.today ? 'past' : ''].filter(Boolean).join(' ');
      return `<button class="${cls}" data-act="trade-cal-day" data-v="${x.day}" title="${grid.month} 月 ${x.day} 日：${n} 件涨价${mine ? `，你有 ${mine} 件` : ''}">
        <span class="cal-d">${x.day}</span>${n ? `<span class="cal-n">${n} 件</span>` : '<span class="cal-n">—</span>'}${mine ? `<span class="cal-mine">有 ${mine}</span>` : ''}</button>`;
    };
    // 表里有、但本月没有的日子（比如 31 号遇到 30 天的月）
    const beyond = cal.filter(g => g.day > grid.days);
    const items = (byDay.get(day) ?? []).filter(i => !calOwned || i.owned > 0);
    const total = (byDay.get(day) ?? []).length;
    const rows = items.map(x => {
      const v = T.sellVerdict(x, c);
      return `<tr><td><b>${esc(x.name)}</b><br><small class="muted">${esc(x.catName)}${x.category === 'dish' ? ' · <span class="tag good">料理成品</span>' : ''}</small></td>
        <td><small>${esc(x.shopName)}</small></td>
        <td class="num"><b>${fmt(x.high)}</b><br><small class="muted">平时 ${fmt(x.price)}（+${x.highRate}%）</small></td>
        <td class="num">${x.owned > 0 ? `<b>${fmt(x.owned)}</b>` : '<span class="faint">0</span>'}</td>
        <td><span class="tag ${v.sell ? 'good' : v.why === '原材料不卖' ? 'warn' : ''}">${esc(v.why)}</span></td></tr>`;
    }).join('');
    const rel = day === grid.today ? '今天' : day < grid.today ? `${grid.today - day} 天前` : `${day - grid.today} 天后`;
    return `<section class="sec"><div class="sec-head"><h2>出售日历</h2>${hint(`${grid.year} 年 ${grid.month} 月 · 按游戏服务器日期（北京时间 23:00 换天）；每件物品每月一天在指定那家店涨价`)}</div>
      <div class="sec-body"><div class="cal-wrap">
        <div class="cal-left">
          <div class="cal-grid">${week.map(w => `<div class="cal-h">周${w}</div>`).join('')}${grid.weeks.flat().map(cell).join('')}</div>
          ${beyond.length ? `<div class="note">本月只有 ${grid.days} 天，${beyond.map(g => `${g.day} 号的 ${g.items.length} 件`).join('、')}这个月不涨价。</div>` : ''}
          ${cal.length ? '' : '<div class="note">出售表里没有出售日。</div>'}
        </div>
        <div class="cal-right">
          <div class="cal-title"><b>${grid.month} 月 ${day} 日</b> <span class="tag ${day === grid.today ? 'good' : 'info'}">${rel}</span> <small class="muted">${total} 件涨价</small>
            <label class="cal-filter"><input type="checkbox" data-trade-cal-owned ${calOwned ? 'checked' : ''}> 只看我有的</label></div>
          ${items.length ? `<table class="t"><thead><tr><th>物品</th><th>涨价的店</th><th class="num">卖价</th><th class="num">背包</th><th>出售设置</th></tr></thead><tbody>${rows}</tbody></table>`
            : `<div class="empty">${total ? '这天涨价的东西你都没有。' : '这天没有物品涨价。'}</div>`}
          ${c.sellRaw ? '' : `<div class="note">「允许出售多余原材料」关着：只卖料理成品，原材料都留着。${tabBtn('settings', '去出售设置')}</div>`}
        </div>
      </div></div></section>`;
  }

  // ---------- 料理利润 / 各图材料 ----------
  function recipesPage(d) {
    const list = T.recipes(d).filter(r => r.sell);
    const rest = (d.recipes ?? []).length - list.length;
    const state = recipeBookOf(d).state;
    const table = `<table class="t"><thead><tr><th>料理</th><th>出售日</th><th class="num">卖得</th><th class="num">材料花费</th><th class="num">利润</th><th class="num">现在能做</th><th>材料</th></tr></thead><tbody>
      ${list.map(r => `<tr><td><b>${esc(r.name || r.result)}</b>${r.resultCount > 1 ? ` ×${r.resultCount}` : ''}${state.get(r.id) === 'lack' ? ' <span class="tag warn">没食谱</span>' : ''}<br><small class="muted">天赋 ${T.TALENT_LEVEL[r.talentLevel] ?? `${r.talentLevel} 级`}</small></td>
        <td>${r.sellDay ? `${r.sellDay} 号` : '—'}<br><small class="muted">${esc(r.sellShop)}</small></td>
        <td class="num">${fmt(r.income)}</td><td class="num">${fmt(r.cost)}</td><td class="num"><b>${fmt(r.profit)}</b></td><td class="num">${fmt(r.makeable)}</td>
        <td><small>${r.mats.map(m => `${esc(m.name)}×${m.count}<span class="faint">（有 ${fmt(m.owned)}${m.buy ? `，买 ${fmt(m.buy.unitCost)}` : '，采集'}）</span>`).join('、')}</small></td></tr>`).join('')}</tbody></table>
      ${rest > 0 ? `<div class="note">另有 ${rest} 道料理不在出售表里（不能卖），没列。</div>` : ''}`;
    return `<div class="layout"><div class="layout-main">${wrapTable('料理利润', '成品按出售日价；材料能买的按最低基础价（不含砍价和声望折扣），买不到的标「采集」', table)}${buySheetFull(d)}</div>
      <div class="layout-side">${buySheetSide(d)}</div></div>`;
  }

  // ---------- 食谱：已有 / 缺少 ----------
  const recipeBookOf = d => T.recipeBook(d, globalThis.BD2Recipes, App.snapshot?.collection);
  const WAY = {
    search: r => `调查物：${r.where ? esc(r.where) : '<span class="faint">wiki 没写在哪张图</span>'}${r.note ? `<small class="muted">（${esc(r.note)}）</small>` : ''}`,
    story: () => '主线任务奖励',
    talent: r => `料理天赋升到${esc(r.where || T.TALENT_LEVEL[r.talentLevel])}`,
    start: () => '建号就有',
    meet: r => `招待「${esc(r.where)}」满 ${r.need || 10} 次${r.have >= 0 && r.state !== 'have' ? `，已 ${r.have} 次` : ''}`,
  };
  function bookPage(d) {
    const b = recipeBookOf(d);
    const way = r => WAY[r.way]?.(r) ?? (r.src.length ? esc(r.src.join('；')) : '<span class="faint">wiki 还没写</span>');
    const link = r => r.cid ? `<a href="https://www.gamekee.com/zsca2/${r.cid}.html" target="_blank" rel="noopener">${esc(r.result || r.name)}</a>` : esc(r.result || r.name);
    const rows = groups => groups.map(g => `<tr class="grp"><td colspan="5"><b>${esc(g.name)}</b>${g.tag ? ` ${esc(g.tag)}` : ''} · ${g.items.length} 张</td></tr>${g.items.map(r => `<tr><td>${link(r)}</td><td>${way(r)}</td>
      <td${r.short > 0 ? ' class="faint"' : ''}>${T.TALENT_LEVEL[r.talentLevel] ?? r.talentLevel}</td><td>${r.sell?.listed && r.sellDay ? `${r.sellDay} 号` : '—'}</td><td class="num">${r.sell?.listed ? fmt(r.income) : '—'}</td></tr>`).join('')}`).join('');
    const table = groups => `<table class="t"><thead><tr><th>食谱</th><th>获得方式</th><th>要的料理天赋</th><th>出售日</th><th class="num">每份卖</th></tr></thead><tbody>${rows(groups)}</tbody></table>`;
    if (!b.source) return `<div class="layout single"><div class="layout-main"><section class="sec"><div class="empty"><b>还不知道您学会了哪些。</b>进游戏出一次账号快照后再看；下面先列全部食谱。</div></section>${wrapTable(`全部食谱`, '', table(b.unknown))}</div></div>`;
    const main = [
      b.nLack ? wrapTable(`缺少的食谱 · ${b.nLack} 张`, '按卡带分组，卖得贵的在前', table(b.lack)) : '<section class="sec"><div class="empty"><b>能拿到的食谱都有了。</b></div></section>',
      wrapTable(`已有的食谱 · ${b.nHave} 张`, '', table(b.have)),
      b.nNone ? `<section class="sec"><div class="sec-head"><h2>没查到怎么拿的 · ${b.nNone} 张</h2></div><div class="note">游戏数据里有这些食谱，但珍藏集图鉴不收、成品不能卖，wiki 也没写怎么拿：${b.none.map(r => esc(r.result || r.name)).join('、')}。</div></section>` : '',
    ].join('');
    const total = b.nHave + b.nLack;
    const side = `<section class="sec"><div class="sec-head"><h2>收集进度</h2>${hint(`${b.nHave} / ${total}`)}</div>
      <div class="sec-body"><div class="progress accent"><i style="width:${(b.nHave * 100 / Math.max(1, total)).toFixed(1)}%"></i></div></div>
      <dl class="kv">${b.progress.map(p => `<dt>${esc(p.name)}</dt><dd>${p.have} / ${p.total}${p.have < p.total ? `<small>缺 ${p.total - p.have}</small>` : ''}</dd>`).join('')}</dl></section>
      <section class="sec"><div class="note">「调查物」要在那张图里先用搜索技能，再点「调查」。${b.level ? `您的料理天赋是「${b.levelName}」，更高级的菜学会了也要先升天赋才能做。` : ''}</div>
      <div class="note">获得方式来自 GameKee wiki（${esc(globalThis.BD2Recipes?.fetchedAt ?? '没有数据')}），点菜名看原文；${b.source === 'plugin' ? '有没有按游戏里学会的名单' : '有没有按账号快照的珍藏集图鉴'}。</div></section>`;
    return `<div class="layout"><div class="layout-main">${main}</div><div class="layout-side">${side}</div></div>`;
  }

  function mapsPage(d) {
    const packs = T.mapMaterials(d);
    const body = packs.length ? packs.map(p => `<details class="cgroup"><summary><b>${esc(p.name)}</b> <small class="muted">${esc(p.full ?? '')} · ${p.maps.length} 张图</small></summary>
        <ul class="list">${p.maps.map(m => `<li><div class="grow"><div><b>${esc(m.name)}</b></div><small>${m.items.map(it => `${esc(it.name)}<span class="faint">（${esc(it.acquire.join('/'))}）</span>`).join('、')}</small></div></li>`).join('')}</ul></details>`).join('')
      : '<div class="empty"><b>地图奖励表里没找到料理材料。</b></div>';
    return `<section class="sec"><div class="sec-head"><h2>各图能拿到的料理材料</h2>${hint('来自地图奖励表和野外奖励物件表；只列料理配方用得到的')}</div>
      <div class="sec-body">${body}</div>
      <div class="note">两份来源合在一起：地图界面的「本图奖励」（宝箱、调查物、战斗等），和吸收天赋收的野外宝箱（野外奖励物件表里的普通 / 隐藏宝箱，标「吸收」；助手 0.1.21 起才有）。</div></section>`;
  }

  App.register('trade', {
    render(el) {
      if (!readAt || (curHash().startsWith('#trade/sample') !== sample)) {
        App.setCrumb(tabName());
        el.innerHTML = bare('正在读取跑商数据…', '<div class="empty">正在读取…</div>');
        if (!loading) load(true).then(() => { if (App.view === 'trade') { App.dirty.add('trade'); App.render(); } });
        return;
      }
      load(false).then(() => { });
      if (!status && !sample) loadStatus().then(ch => { if (ch && App.view === 'trade') { App.dirty.add('trade'); App.keepScroll = true; App.render(); } });
      App.setCrumb(tabName());
      if (!data) {
        const why = error === 'missing' ? '还没有跑商数据。要用游戏内助手 0.1.20 及以上，开游戏登录后约 5 秒自动写出。' : `跑商数据读不到：${esc(error)}`;
        el.innerHTML = bare('还没有数据', `<div class="empty"><b>${why}</b></div>`);
        return;
      }
      const body = tab === 'calendar' ? calendarPage(data) : tab === 'recipes' ? recipesPage(data) : tab === 'book' ? bookPage(data) : tab === 'maps' ? mapsPage(data) : tab === 'settings' ? settingsPage() : tab === 'mapRun' ? mapRunPage() : tab === 'income' ? incomePage(data) : tab === 'run' ? runPage(data) : todayPage(data);
      el.innerHTML = pageHead(subLine(data)) + subTabs() + answerBar(data) + body + pageFoot(data, tab === 'mapRun' ? mapFootExtra() : '');
    },
    async action(name, act) {
      if (name === 'trade-tab') { tab = act.dataset.v; App.dirty.add('trade'); App.keepScroll = true; App.render(); }
      if (name === 'trade-step') {
        const v = act.dataset.v;
        const opening = !openSteps.has(v);
        if (opening) openSteps.add(v); else openSteps.delete(v);
        App.dirty.add('trade'); App.keepScroll = true; App.render();
        if (opening && (v === 'talent' || v === 'sheet')) setTimeout(() => document.querySelector(`[data-fold="${v}"]`)?.scrollIntoView({ block: 'nearest' }), 0);
      }
      if (name === 'trade-cal-day') { calDay = +act.dataset.v || 0; App.dirty.add('trade'); App.keepScroll = true; App.render(); }
      if (name === 'trade-start' || name === 'trade-start-map') {
        if (startBlock()) { App.toast(startBlock()); return; }
        if (await App.staleBlock(name === 'trade-start-map' ? '开始跑图' : '开始跑商')) return;
        act.disabled = true;
        await savePlan();
        pending = name === 'trade-start-map' ? '已通知助手开始跑图，几秒内会在游戏里动起来…' : '已通知助手开始，几秒内会在游戏里动起来…';
        if (!await post('/api/trade-run', { kind: 'trade-run', action: 'start', nonce: nonce(), at: new Date().toISOString(), ...(name === 'trade-start-map' ? { only: ['map'] } : {}) })) pending = '';
        clearPending();
        App.dirty.add('trade'); App.keepScroll = true; App.render();
      }
      if (name === 'trade-stop') {
        pending = '已通知助手停止：做完当前这一下就停，然后关界面、回奇幻广场';
        await post('/api/trade-run', { kind: 'trade-run', action: 'stop', nonce: nonce(), at: new Date().toISOString() });
        clearPending();
        App.dirty.add('trade'); App.keepScroll = true; App.render();
      }
      if (name === 'trade-reload') { await load(true); await loadStatus(); App.dirty.add('trade'); App.keepScroll = true; App.render(); App.toast(data ? '已重新读取跑商数据' : '还没有跑商数据'); }
    },
  });

  // 折叠块（天赋全表、采购单全表）的展开状态同步回 openSteps，重画时才不会收起
  document.addEventListener('toggle', event => {
    const k = event.target?.dataset?.fold;
    if (!k) return;
    if (event.target.open) openSteps.add(k); else openSteps.delete(k);
  }, true);

  document.addEventListener('change', event => {
    if (App.view !== 'trade') return;
    const t = event.target;
    if (t.dataset.tradeCalOwned != null) { calOwned = t.checked; App.dirty.add('trade'); App.keepScroll = true; App.render(); return; }
    const c = cfg();
    if (t.dataset.tradeKeep != null) {
      const v = t.value.trim();
      if (v === '') delete c.keep[t.dataset.tradeKeep]; else c.keep[t.dataset.tradeKeep] = Math.max(0, Math.floor(+v || 0));
    } else if (t.dataset.tradeCat != null) c.sellCats[t.dataset.tradeCat] = t.checked;
    else if (t.dataset.tradeRaw != null) { c.sellRaw = t.checked ? 1 : 0; c.sellRawAt = new Date().toISOString(); App.dirty.add('trade'); }
    else if (t.dataset.tp != null) {
      setPath(c, t.dataset.tp, t.type === 'checkbox' ? (['buy.discount', 'buy.takeover', 'buy.potion', 'cook.buy', 'cook.reserve', 'map.talents', 'map.collect', 'map.walk', 'map.way', 'map.speed', 'map.hide', 'map.spread', 'talentUp'].includes(t.dataset.tp) ? (t.checked ? 1 : 0) : t.checked) : Math.max(0, Math.floor(+t.value || 0)));
      if (t.dataset.tp === 'map.on') c.mapAt = new Date().toISOString();   // F10 同一个开关，按修改时间两边同步
    }
    else if (t.dataset.tpMapPack != null) {
      const id = +t.dataset.tpMapPack;
      const packs = new Set(get(c, 'map.packs') ?? []);
      if (t.checked) packs.add(id); else packs.delete(id);
      setPath(c, 'map.packs', [...packs]);
    }
    else if (t.dataset.tpPack != null) {
      const id = +t.dataset.tpPack;
      const packs = new Set(get(c, 'absorb.packs') ?? []);
      if (t.checked) packs.add(id); else packs.delete(id);
      setPath(c, 'absorb.packs', [...packs]);
    }
    else return;
    App.saveStore();
    savePlan();
    App.dirty.add('trade'); App.keepScroll = true; App.render();
  });
})();
