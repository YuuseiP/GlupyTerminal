// 「珍藏集」页：除角色、服装外还没收录的装备 / 收集品 / 食谱（炼金、天赋满了就只显示一行），按获取途径分组并给建议。
// 数据：快照 collection 段（采集器 1.3.3 起，tools/AccountSnapshot.cs 的 Collection()）；分析在 bd2-collection.js。
(function () {
  'use strict';
  const h = App.h;
  const { esc, when } = h;
  const C = globalThis.BD2Collection;
  const ROUTE_CLS = { shop: 'good', craft: 'good', content: 'good', quest: 'good', gacha: 'info', event: 'warn', unknown: 'bad', other: '' };
  const LEVEL_CLS = { good: 'good', warn: 'warn', info: 'info' };

  App.collection = () => {
    if (!App.snapshot) return { available: false, reason: '还没有账号快照' };
    if (App._collectionFor !== App.snapshot) { App._collectionFor = App.snapshot; App._collection = C.analyze(App.snapshot); }
    return App._collection;
  };

  const bar = pct => `<div class="bar" style="margin-top:4px"><i style="width:${Math.min(100, pct)}%"></i></div>`;

  function buffLine(b) {
    return `<div class="kpi ${b.full ? 'good' : 'warn'}"><b>${b.full ? 'MAX' : `${h.fmt(b.current)}%`}</b><span>${esc(b.name)}${b.full ? '' : ` · 上限 ${h.fmt(b.max)}%`}</span>${b.max > 0 ? bar(b.current / b.max * 100) : ''}</div>`;
  }

  // 组标题已经是第一条途径，条目里只补列其余途径
  function entryRow(kind, m) {
    const icon = kind === 'equipment' ? h.gi({ Id: m.refId, name: m.name, Grade: m.raw.grade, PrivateUniqueCharId: m.raw.exclusive }, 'sm', { click: false }) : '';
    const src = m.sources.slice(m.acquireText ? 0 : 1).map(s => s.title || s.desc).filter(Boolean);
    const detail = [...m.notes, ...(src.length ? [`另可：${src.slice(0, 3).join('、')}`] : [])].join(' · ');
    return `<li>${icon}<div class="grow"><div><b>${esc(m.name)}</b></div>${detail ? `<small>${esc(detail)}</small>` : ''}</div></li>`;
  }

  function group(kind, g) {
    const tip = C.ROUTE_TIP[g.route] ?? '';
    return `<details class="cgroup" ${g.items.length <= 6 ? 'open' : ''}><summary><span class="tag ${ROUTE_CLS[g.route] ?? ''}">${esc(C.routeName(g.route))}</span> <b>${esc(g.key)}</b> <span class="faint">${g.items.length} 项</span>${tip ? `<small class="muted" style="margin-left:8px">${esc(tip)}</small>` : ''}</summary>
      ${g.desc && g.desc !== g.key ? `<div class="note" style="margin:6px 0">${esc(g.desc)}</div>` : ''}
      <ul class="list">${g.items.map(m => entryRow(kind, m)).join('')}</ul></details>`;
  }

  function catCard(cat) {
    const head = `<header><h2>${esc(cat.name)}</h2><small>${C.pctText(cat.pct)} · 已收录 ${cat.owned} / ${cat.total} · 还差 ${cat.missing.length}</small></header>${bar(cat.pct)}`;
    if (!cat.missing.length) return `<section class="card">${head}<div class="note" style="margin-top:10px">已全部收录。</div></section>`;
    const routes = Object.entries(cat.routes).sort((a, b) => b[1] - a[1]).map(([k, n]) => `<span class="tag ${ROUTE_CLS[k] ?? ''}">${esc(C.routeName(k))} ${n}</span>`).join(' ');
    return `<section class="card">${head}
      <div style="margin:10px 0 6px">${routes}</div>
      ${cat.groups.map(g => group(cat.key, g)).join('')}
    </section>`;
  }

  App.register('collection', {
    render(el) {
      const a = App.collection();
      if (!a.available) {
        el.innerHTML = `<div class="page-head"><div class="titles"><div class="eyebrow">分析 · 珍藏集</div><h1>珍藏集</h1></div></div><div class="empty-state">${esc(a.reason)}</div>`;
        return;
      }
      const main = a.cats.filter(c => ['equipment', 'item', 'cooking'].includes(c.key));
      const rest = a.cats.filter(c => !main.includes(c));
      el.innerHTML = `<div class="page-head"><div class="titles"><div class="eyebrow">分析 · 珍藏集</div><h1>珍藏集</h1></div></div><p class="lede">角色、服装之外还没收录的条目，按获取途径分组。快照 ${when(App.snapshot.capturedAt)}；途径分类按游戏给的途径名称判断，仅供参考。</p>
        <section class="card">
          <header><h2>珍藏集增益与建议</h2></header>
          ${a.buffs.length ? `<div class="kpis">${a.buffs.map(buffLine).join('')}</div>` : ''}
          <ul class="list">${a.tips.map(t => `<li><span class="tag ${LEVEL_CLS[t.level] ?? ''}">${t.level === 'good' ? '已满' : t.level === 'warn' ? '可补' : '提示'}</span><div class="grow" style="white-space:normal"><small style="font-size:13px;color:var(--text)">${esc(t.text)}</small></div></li>`).join('')}</ul>
          ${rest.length ? `<div class="note">${rest.map(c => `${esc(c.name)} ${C.pctText(c.pct)}${c.missing.length ? `（差 ${c.missing.length}）` : ''}`).join(' · ')}</div>` : ''}
          ${a.errors.length ? `<div class="note" style="margin-top:8px">采集时有部分数据没读到：${esc(a.errors.join('；'))}</div>` : ''}
        </section>
        <div class="cards" style="margin-top:16px">${main.map(catCard).join('')}${rest.filter(c => c.missing.length).map(catCard).join('')}</div>`;
    },
  });

  // 首页卡片（view-home.js 调用）
  App.collectionCard = () => {
    const a = App.collection();
    if (!a.available) return `<section class="card"><header><h2>珍藏集</h2></header><div class="note">${esc(a.reason)}</div></section>`;
    const main = a.cats.filter(c => ['equipment', 'item', 'cooking'].includes(c.key));
    const open = a.buffs.filter(b => !b.full);
    const top = main.flatMap(c => c.groups.filter(g => ['shop', 'craft', 'content', 'quest'].includes(g.route)).map(g => ({ cat: c, g }))).sort((x, y) => y.g.items.length - x.g.items.length).slice(0, 4);
    return `<section class="card">
      <header><h2>珍藏集 · 还没收录的</h2><small>${a.buffs.length ? (open.length ? `还能涨：${open.map(b => `${esc(b.name)} ${h.fmt(b.current)}/${h.fmt(b.max)}%`).join('、')}` : '增益已全满') : ''}</small><a class="more" href="#collection">全部清单 →</a></header>
      <div class="kpis">${main.map(c => `<a class="kpi ${c.missing.length ? 'warn' : 'good'}" href="#collection"><b>${C.pctText(c.pct)}</b><span>${esc(c.name)} · 差 ${c.missing.length}</span></a>`).join('')}</div>
      <ul class="list">${top.map(({ cat, g }) => `<li><span class="tag ${ROUTE_CLS[g.route] ?? ''}">${esc(cat.name)}</span><div class="grow"><div><b>${esc(g.key)}</b> <span class="faint">${g.items.length} 项</span></div><small>${esc(g.items.slice(0, 4).map(m => m.name).join('、'))}${g.items.length > 4 ? ' …' : ''}</small></div></li>`).join('')
        || '<li class="muted">剩下的缺口都是限时 / 途径不明 / 抽取类，暂时没有能直接补的</li>'}</ul>
    </section>`;
  };
})();
