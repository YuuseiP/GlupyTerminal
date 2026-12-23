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

  // ---------- 补装备图鉴（#collection/craft）：图鉴缺的装备里能锻造的，从便宜的开始做，集齐就停；计算在 bd2-craft.js 的 codex() ----------
  const Craft = globalThis.BD2Craft;
  const { big } = h;
  const GRADES = [[1, 'N'], [2, 'R'], [3, 'SR'], [4, 'UR']];
  const LEVELS = ['', '初级', '进阶', '高手', '达人', '传说'];
  const codexCfg = () => (App.store.codex ??= { grades: [1, 2, 3, 4], basis: 'p90', off: [] });
  let cstat = null, cstatAt = 0;
  async function loadCraft() {
    cstatAt = Date.now();
    let next = null;
    try { const r = await fetch(`/captures/account/craft-status.json?at=${Date.now()}`, { cache: 'no-store' }); if (r.ok) next = await r.json(); } catch { return false; }
    const changed = JSON.stringify(next) !== JSON.stringify(cstat);
    cstat = next;
    return changed;
  }
  App.watch(['craft-status.json'], async () => { if (App.view === 'collection' && App.param === 'craft' && await loadCraft()) App.softRender('collection'); });
  const codexNow = () => Craft.codex(App.snapshot, codexCfg());
  const tabsBar = active => {
    let n = '';
    try { n = codexNow().rows.length || ''; } catch { }
    return `<nav class="subtabs"><a role="tab" tabindex="0" href="#collection" class="${active ? '' : 'on'}">还没收录</a><a role="tab" tabindex="0" href="#collection/craft" class="${active ? 'on' : ''}">补装备图鉴<span class="count">${n}</span></a></nav>`;
  };
  const pctOf = p => `${p >= .1 ? Math.round(p * 100) : +(p * 100).toFixed(1)}%`;
  const QCLS = ['', 'info', 'accent', 'warn'];

  function craftProgress() {
    const s = cstat;
    if (!s || s.kind !== 'craft-status' || s.mode !== 'codex') return '';
    const pushed = App.store.craftPushed;
    const old = s.planCreatedAt && pushed && s.planCreatedAt !== pushed;
    const state = s.running ? '<span class="tag info">进行中</span>' : `<span class="tag ${s.level === 2 ? 'bad' : s.level === 1 ? 'warn' : ''}">${s.message ? '已停' : '还没开始'}</span>`;
    return `<section class="sec"><div class="sec-head"><h2>制作进度</h2><span class="sec-hint">F10 助手更新于 ${when(s.at)}</span></div>
      <div class="sec-body">${old ? '<div class="note">游戏里还是上一次同步的计划，几秒后会换成新的。</div>' : ''}<p>${state} ${esc(s.message ?? '')}</p></div>
      <ul class="rows">${(s.items ?? []).map(i => `<li><div><span class="r-title">${esc(i.name)}</span><span class="r-sub">${esc(i.note || ((i.left ?? []).length ? `还缺 ${i.left.join('、')}` : '集齐了'))}</span></div><span class="col-n">${fmtN(i.made)}<small> / 最多 ${fmtN(i.want)}</small></span></li>`).join('')}</ul></section>`;
  }
  const fmtN = n => (Number.isFinite(+n) ? (+n).toLocaleString('zh-CN') : '—');

  function craftPage(el) {
    const c = codexCfg();
    const p = App.snapshot ? codexNow() : null;
    const t = p?.totals;
    const pushed = App.store.craftPushed && App.store.craftMode === 'codex' ? App.store.craftPushed : '';
    const sub = pushed ? `已于 ${when(pushed)}同步；进游戏按 F10 →「养成」页点「开始制作」。` : '图鉴缺的装备里能锻造的，从便宜的开始做，几种品质集齐就停、换下一件。';
    const head = `<div class="ph"><div class="ph-titles"><h1>珍藏集</h1><p class="ph-sub">${sub}</p></div>
      <div class="ph-actions"><button class="btn primary" data-act="codex-push" ${t?.recipes ? '' : 'disabled title="没有勾选能做的装备"'}>${pushed ? '重新同步给 F10 助手制作' : '同步给 F10 助手制作'}</button></div></div>${tabsBar(true)}`;
    if (!p || !p.rows.length) {
      const why = !p ? '还没有账号快照，进游戏出一次快照后再看。' : p.reason ? `${p.reason}。` : !p.full && p.unknown.length ? '这份快照没有完整的锻造配方，进一次游戏让助手重新采集。' : p.uncraftable.length ? `图鉴还缺 ${p.uncraftable.length} 件，都不是锻造能出的，获取途径见「还没收录」。` : '装备图鉴已经收齐。';
      el.innerHTML = `${head}<div class="layout single"><div class="layout-main"><section class="sec"><div class="empty"><b>没有能锻造补上的装备。</b>${esc(why)}</div></section>${craftProgress()}</div></div>`;
      return;
    }
    const fig = (label, value, unit, note = '', cls = '') => `<div class="fig ${cls}"><span>${label}</span><b>${value}<small>${unit}</small></b><small class="fig-note">${note}</small></div>`;
    const poor = t.potionHave != null && t.potion > t.potionHave;
    const answer = `<div class="answer figs-only">${fig('这次补', t.pickItems, '件', `能锻造的共 ${t.items} 件，${t.recipes} 个配方`)}
      ${fig('最多做', fmtN(t.want), '次', `平均约 ${fmtN(Math.round(t.mean))} 次就能集齐`)}
      ${fig('天赋神药', t.potion ? fmtN(t.potion) : '—', '个', t.potion ? `按最多次数算，现有 ${t.potionHave == null ? '？' : fmtN(t.potionHave)}` : '进一次游戏后才知道每次花多少', poor ? 'warn' : '')}
      ${t.slots == null ? '' : fig('背包空格', fmtN(t.slots), '格', t.slots < t.want ? '可能装满，满了会停下' : '够用', t.slots < t.want ? 'warn' : '')}</div>`;
    const seg = (act, list, on) => `<span class="col-seg">${list.map(([v, label]) => `<button class="btn sm" data-act="${act}" data-v="${v}" aria-pressed="${on(v)}">${label}</button>`).join('')}</span>`;
    const icon = r => { const w = r.items[0]; return h.gi({ Id: w.refId, name: w.name, Grade: r.grade, QualityType: Math.max(0, w.quality ?? 0), PrivateUniqueCharId: w.exclusive ?? 0 }, 'sm', { click: false }); };
    const row = r => `<tr class="${r.on ? '' : 'col-off'}"><td><input type="checkbox" data-codex="${r.recipe.id}" aria-label="做${esc(r.name)}" ${r.on ? 'checked' : ''} ${r.locked || !c.grades.includes(r.grade) ? 'disabled' : ''}></td>
      <td><div class="col-ent">${icon(r)}<div><b>${esc(r.name)}</b><small>${esc(Craft.GRADE[r.grade] ?? '?')} · ${esc(Craft.SLOT[r.slot] ?? '?')}${r.locked ? ` · 要${LEVELS[r.recipe.talentLevel] ?? ''}锻造天赋` : ''}</small></div></div></td>
      <td><span class="opts">${r.items.map(i => `<span class="opt"><span class="tag ${QCLS[i.quality] ?? ''}">${esc(Craft.QUALITY[i.quality] ?? '?')}</span> ${pctOf(i.prob)}</span>`).join('')}</span></td>
      <td class="num">${fmtN(Math.round(r.meanExact))}</td><td class="num"><b>${fmtN(r.want)}</b></td>
      <td><small>${r.recipe.costs.map(x => `${esc(x.name)}×${x.Count}`).join('、')}</small></td>
      <td class="num">${!r.on ? '<span class="faint">—</span>' : r.can < 1 ? `<span class="tag bad" title="${esc(r.lack.map(x => `缺${x.name}`).join('、'))}">做不了</span>` : `<span class="tag ${r.can < r.want ? 'warn' : 'good'}">${r.can > 9999 ? '9,999+' : fmtN(r.can)} 次</span>`}</td></tr>`;
    const short = p.materials.filter(m => m.short > 0);
    el.innerHTML = `${head}${answer}
      ${p.talent ? '' : '<div class="alert info"><b>还不知道锻造天赋等级</b><span>进一次游戏、助手重新出快照后，这里会标出做不了的配方和天赋神药花费。</span></div>'}
      <div class="layout"><div class="layout-main">
        <section class="sec"><div class="sec-head"><h2>做哪些</h2><span class="sec-hint">按这个顺序做，材料先给前面的用</span></div>
          <div class="col-scroll"><table class="t"><thead><tr><th></th><th>装备</th><th>缺的品质 · 出率</th><th class="num">平均几次</th><th class="num">最多几次</th><th>一次的材料</th><th class="num">库存够做</th></tr></thead><tbody>${p.rows.map(row).join('')}</tbody></table></div></section>
        <section class="sec"><div class="sec-head"><h2>材料</h2><span class="sec-hint">按最多次数算，${short.length ? `${short.length} 种可能不够` : '全部够用'}</span></div>
          <div class="col-scroll"><table class="t"><thead><tr><th>材料</th><th class="num">最多要</th><th class="num">库存</th><th class="num">可能缺</th></tr></thead><tbody>${p.materials.map(m => `<tr><td>${esc(m.name)}</td><td class="num">${fmtN(m.need)}</td><td class="num">${fmtN(m.have)}</td><td class="num">${m.short ? `<span class="tag warn">${fmtN(m.short)}</span>${m.alchemy?.made ? ` <small>可炼 ${fmtN(m.alchemy.made)}</small>` : ''}` : '<span class="faint">0</span>'}</td></tr>`).join('')}</tbody></table></div></section>
      </div><div class="layout-side">
        <section class="sec"><div class="sec-head"><h2>设置</h2></div><div class="sec-body">
          <div class="frow"><div class="f-label">做哪些品阶</div><div class="f-ctl">${seg('codex-grade', GRADES, v => c.grades.includes(v))}</div></div>
          <div class="frow"><div class="f-label">每件最多做到</div><div class="f-ctl">${seg('codex-basis', Object.entries(Craft.BASIS), v => p.basis === v)}</div></div></div></section>
        ${craftProgress()}</div></div>
      <div class="page-foot"><details><summary>说明</summary><div class="foot-body"><p>F10 助手点游戏制作界面自己的「制作」：每做一小批就查一次图鉴，缺的几种都收录了就停。到了「最多几次」还没集齐也停，免得运气差把材料做光。</p><p>材料不够或锻造天赋等级不够的跳过，做下一件；天赋神药不够或背包满了就整个停下。不花钻石，不会自动分解，重复的装备留给你自己处理。「可炼」是用现有原料炼金能补上的数量，助手不会自动炼，要先自己炼好。</p><p>和「末日之书 → 锻造清单」共用一份计划，后同步的会盖掉先同步的。</p></div></details></div>`;
  }

  async function pushCodex() {
    if (await App.staleBlock('同步补图鉴的计划')) return;
    const body = Craft.codexPlan(codexNow(), new Date().toISOString());
    if (!body.items.length) return App.toast('没有勾选能做的装备');
    try {
      const reply = await fetch('/api/craft-plan', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json());
      if (!reply.ok) throw new Error(reply.error);
      App.store.craftPushed = body.createdAt; App.store.craftMode = 'codex';
      App.saveStore();
      App.toast('已同步：进游戏按 F10，在「养成」页点「开始制作」');
      App.dirty.add('collection'); App.keepScroll = true; App.render();
    } catch (error) { App.toast(`同步失败：${error.message}（终端可能要更新）`); }
  }
  const redraw = () => { App.saveStore(); App.dirty.add('collection'); App.keepScroll = true; App.render(); };
  document.addEventListener('change', event => {
    const id = Number(event.target?.dataset?.codex);
    if (!id || App.view !== 'collection') return;
    const c = codexCfg();
    c.off = event.target.checked ? c.off.filter(x => x !== id) : [...new Set([...c.off, id])];
    redraw();
  });

  App.register('collection', {
    action(name, el) {
      const c = codexCfg();
      if (name === 'codex-push') return void pushCodex();
      if (name === 'codex-basis') c.basis = el.dataset.v;
      else if (name === 'codex-grade') { const g = Number(el.dataset.v); c.grades = c.grades.includes(g) ? c.grades.filter(x => x !== g) : [...c.grades, g].sort(); }
      else return;
      redraw();
    },
    render(el, param) {
      if (param === 'craft') { if (Date.now() - cstatAt > 4000) loadCraft().then(x => { if (x) App.softRender('collection'); }); craftPage(el); return; }
      const a = App.collection();
      if (!a.available) {
        el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>珍藏集</h1><p class="ph-sub">角色、服装之外还没收录的条目，按获取途径分组。</p></div></div>
          <div class="layout single"><div class="layout-main"><section class="sec"><div class="empty"><b>没有数据</b>${esc(a.reason)}。进游戏出一次账号快照后再回来看。</div></section></div></div>`;
        return;
      }
      const main = a.cats.filter(c => ['equipment', 'item', 'cooking'].includes(c.key));
      const rest = a.cats.filter(c => !main.includes(c));
      const figs = a.buffs.slice(0, 4).map(b => `<div class="fig ${b.full ? 'good' : 'warn'}"><span>${esc(b.name)}</span><b>${b.full ? 'MAX' : `${h.fmt(b.current)}<small>% / ${h.fmt(b.max)}%</small>`}</b></div>`).join('');
      el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>珍藏集</h1><p class="ph-sub">角色、服装之外还没收录的条目，按获取途径分组。快照 ${when(App.snapshot.capturedAt)}。</p></div></div>${tabsBar(false)}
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
