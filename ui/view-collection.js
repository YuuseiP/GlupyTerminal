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

  const bar = pct => `<div class="progress accent"><i style="width:${Math.min(100, pct)}%"></i></div>`;

  // 组标题已经是第一条途径，条目里只补列其余途径
  function entryRow(kind, m) {
    const icon = kind === 'equipment' ? h.gi({ Id: m.refId, name: m.name, Grade: m.raw.grade, PrivateUniqueCharId: m.raw.exclusive }, 'sm', { click: false }) : '';
    const src = m.sources.slice(m.acquireText ? 0 : 1).map(s => s.title || s.desc).filter(Boolean);
    const detail = [...m.notes, ...(src.length ? [`另可：${src.slice(0, 3).join('、')}`] : [])].join(' · ');
    return `<li><div class="col-ent">${icon}<div><span class="r-title">${esc(m.name)}</span>${detail ? `<span class="r-sub">${esc(detail)}</span>` : ''}</div></div></li>`;
  }

  function group(kind, g) {
    const tip = C.ROUTE_TIP[g.route] ?? '';
    return `<details class="cgroup" ${g.items.length <= 6 ? 'open' : ''}><summary><span class="tag ${ROUTE_CLS[g.route] ?? ''}">${esc(C.routeName(g.route))}</span> <b>${esc(g.key)}</b> <span class="faint">${g.items.length} 项</span>${tip ? `<small class="muted col-sum">${esc(tip)}</small>` : ''}</summary>
      ${g.desc && g.desc !== g.key ? `<div class="note">${esc(g.desc)}</div>` : ''}
      <ul class="rows">${g.items.map(m => entryRow(kind, m)).join('')}</ul></details>`;
  }

  function catCard(cat) {
    const head = `<div class="sec-head"><h2>${esc(cat.name)}</h2><span class="sec-hint">${C.pctText(cat.pct)} · 已收录 ${cat.owned} / ${cat.total} · 还差 ${cat.missing.length}</span></div>`;
    if (!cat.missing.length) return `<section class="sec">${head}<div class="sec-body">${bar(cat.pct)}<div class="note">已全部收录。</div></div></section>`;
    const routes = Object.entries(cat.routes).sort((a, b) => b[1] - a[1]).map(([k, n]) => `<span class="tag ${ROUTE_CLS[k] ?? ''}">${esc(C.routeName(k))} ${n}</span>`).join('');
    return `<section class="sec">${head}<div class="sec-body">${bar(cat.pct)}
      <div class="col-routes">${routes}</div>
      ${cat.groups.map(g => group(cat.key, g)).join('')}
    </div></section>`;
  }

  function tipsSec(a) {
    return `<section class="sec"><div class="sec-head"><h2>增益与建议</h2><span class="sec-hint">珍藏集收录度带来的属性加成</span></div>
      <ul class="rows">${a.tips.map(t => `<li><div><span class="r-title">${esc(t.text)}</span></div><span class="tag ${LEVEL_CLS[t.level] ?? ''}">${t.level === 'good' ? '已满' : t.level === 'warn' ? '可补' : '提示'}</span></li>`).join('') || '<li class="idle"><div><span class="r-title">暂时没有建议</span></div></li>'}</ul></section>`;
  }

  App.register('collection', {
    render(el) {
      const a = App.collection();
      if (!a.available) {
        el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>珍藏集</h1><p class="ph-sub">角色、服装之外还没收录的条目，按获取途径分组。</p></div></div>
          <div class="layout single"><div class="layout-main"><section class="sec"><div class="empty"><b>没有数据</b>${esc(a.reason)}。进游戏出一次账号快照后再回来看。</div></section></div></div>`;
        return;
      }
      const main = a.cats.filter(c => ['equipment', 'item', 'cooking'].includes(c.key));
      const rest = a.cats.filter(c => !main.includes(c));
      const figs = a.buffs.slice(0, 4).map(b => `<div class="fig ${b.full ? 'good' : 'warn'}"><span>${esc(b.name)}</span><b>${b.full ? 'MAX' : `${h.fmt(b.current)}<small>% / ${h.fmt(b.max)}%</small>`}</b></div>`).join('');
      el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>珍藏集</h1><p class="ph-sub">角色、服装之外还没收录的条目，按获取途径分组。快照 ${when(App.snapshot.capturedAt)}。</p></div></div>
        ${figs ? `<div class="answer">${figs}</div>` : ''}
        ${a.errors.length ? `<div class="alert warn"><b>部分数据没读到</b><span>${esc(a.errors.join('；'))}</span></div>` : ''}
        <div class="layout">
          <div class="layout-main">${tipsSec(a)}${main.map(catCard).join('')}${rest.filter(c => c.missing.length).map(catCard).join('')}</div>
          <div class="layout-side"><section class="sec"><div class="sec-head"><h2>各分类收录度</h2></div>
            <dl class="kv">${a.cats.map(c => `<dt>${esc(c.name)}</dt><dd>${C.pctText(c.pct)}<small>${c.missing.length ? `差 ${c.missing.length}` : '已满'}</small></dd>`).join('')}</dl></section></div></div>
        <div class="page-foot"><details><summary>数据来源与途径说明</summary><div class="foot-body"><p>数据来自账号快照的 collection 段（采集器 1.3.3 起），分析在 bd2-collection.js。</p><p>途径分类按游戏给的途径名称判断，仅供参考。</p></div></details></div>`;
    },
  });

  // 首页卡片（view-home.js 调用）
  App.collectionCard = () => {
    const a = App.collection();
    if (!a.available) return `<section class="sec"><div class="sec-head"><h2>珍藏集</h2></div><div class="empty"><b>没有数据</b>${esc(a.reason)}</div></section>`;
    const main = a.cats.filter(c => ['equipment', 'item', 'cooking'].includes(c.key));
    const open = a.buffs.filter(b => !b.full);
    const top = main.flatMap(c => c.groups.filter(g => ['shop', 'craft', 'content', 'quest'].includes(g.route)).map(g => ({ cat: c, g }))).sort((x, y) => y.g.items.length - x.g.items.length).slice(0, 4);
    return `<section class="sec">
      <div class="sec-head"><h2>珍藏集 · 还没收录的</h2><span class="sec-hint">${a.buffs.length ? (open.length ? `还能涨：${open.map(b => `${esc(b.name)} ${h.fmt(b.current)}/${h.fmt(b.max)}%`).join('、')}` : '增益已全满') : ''}</span><span class="sec-tools"><a href="#collection">全部清单 →</a></span></div>
      <dl class="kv">${main.map(c => `<dt>${esc(c.name)}</dt><dd><a href="#collection">${C.pctText(c.pct)}</a><small>差 ${c.missing.length}</small></dd>`).join('')}</dl>
      <ul class="rows">${top.map(({ cat, g }) => `<li><div><span class="r-title">${esc(g.key)} <span class="faint">${g.items.length} 项</span></span><span class="r-sub">${esc(g.items.slice(0, 4).map(m => m.name).join('、'))}${g.items.length > 4 ? ' …' : ''}</span></div><span class="tag">${esc(cat.name)}</span></li>`).join('')
        || '<li class="idle"><div><span class="r-title">剩下的缺口都是限时 / 途径不明 / 抽取类，暂时没有能直接补的</span></div></li>'}</ul>
    </section>`;
  };
})();
