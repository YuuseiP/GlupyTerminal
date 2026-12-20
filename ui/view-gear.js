// 「装备分析」页：专武词条 / 主C适配 / 魔兽双抗 / 全部装备（处理队列已拆到「养成」页，末日之书拆到「末日之书」页）
(function () {
  'use strict';
  const h = App.h;
  const { esc } = h;
  const AI = globalThis.BD2GearAI;
  const TABS = [['excl', '专武词条'], ['carry', '主C适配'], ['monster', '魔兽双抗'], ['all', '全部装备']];
  const ui = { excl: 'mismatch', exclDefault: false, q: '', slot: -1, verdict: '' };

  function tabs(active, a) {
    const count = { excl: a.counts.mismatch, carry: a.carry.length, monster: a.monster.length, all: a.counts.gear };
    return `<nav class="subtabs">${TABS.map(([key, label]) => `<a role="tab" tabindex="0" href="#gear/${key}" class="${key === active ? 'on' : ''}">${label}<span class="count">${count[key]}</span></a>`).join('')}</nav>`;
  }

  const sec = (title, hint, body) => `<section class="sec"><div class="sec-head"><h2>${title}</h2><span class="sec-hint">${hint}</span></div><div class="sec-body">${body}</div></section>`;
  const count = n => `<span class="gear-count">${n} 件</span>`;

  // ---------- 专武词条 ----------
  function exclusives(a) {
    let list = a.exclusives;
    if (!ui.exclDefault) list = list.filter(e => e.ref !== 'default');
    if (ui.excl === 'mismatch') list = list.filter(e => e.status === 'mismatch');
    else if (ui.excl === 'perfect') list = list.filter(e => e.status === 'perfect');
    else if (ui.excl === 'any') list = list.filter(e => e.status === 'any');
    return sec('专武词条', '每件专武的副词条对照毕业面板要的词条', `<div class="toolbar">
        <span class="seg">${[['mismatch', '不匹配'], ['perfect', '完美'], ['any', '不挑词条'], ['all', '全部']].map(([v, t]) => `<button data-act="excl" data-v="${v}" class="${ui.excl === v ? 'on' : ''}">${t}</button>`).join('')}</span>
        <label><input type="checkbox" data-act="excl-default" ${ui.exclDefault ? 'checked' : ''}> 含没有毕业面板和攻略样本的（按定位默认词条比对）</label>
        ${count(list.length)}</div>
      ${list.length ? `<div class="table-wrap"><table class="t"><thead><tr><th>角色</th><th>专武</th><th>现在的副词条</th><th>毕业面板要的</th><th>依据</th><th>第二主词条</th><th>状态</th></tr></thead><tbody>
        ${list.map(e => `<tr data-item="${esc(e.item.instance)}">
          <td>${h.who(e.uid, e.star5 ? '5 星' : '')}</td>
          <td><span class="who">${h.gi(e.item, 'sm')}<span><b>${esc(e.item.name)}</b><br><small>${esc(AI.SLOT[e.item.SlotType])}${e.item.Level ? ` · +${e.item.Level}` : ''}</small></span></span></td>
          <td>${h.subs(e.item, e.want.ids)}</td>
          <td>${h.want(e.want, e.item)}${e.want.shares ? `<br><small>${e.want.shares.slice(0, 4).map(s => `${esc(s.name)} ${Math.round(s.share * 100)}%`).join(' · ')}</small>` : ''}</td>
          <td>${h.source(e.want)}<br><small>${esc(e.want.source)}</small></td>
          <td>${e.main2 ? `<span class="opt ${e.main2Ok ? 'good' : 'bad'}">${esc(e.main2)}</span>${!e.main2Ok && e.main2Want ? `<br><small>${e.ref === 'grad' ? '毕业面板' : '攻略'}用 ${e.main2Want.map(esc).join(' / ')}</small>` : ''}` : '<span class="faint">—</span>'}</td>
          <td>${e.status === 'perfect' ? '<span class="tag good">完美</span>' : e.status === 'any' ? '<span class="tag">不挑</span>' : e.empty ? '<span class="tag">未洗出</span>' : `<span class="tag bad">${e.good}/3</span>`}</td></tr>`).join('')}
        </tbody></table></div>` : '<div class="empty"><b>没有符合条件的专武</b>换一个筛选，或勾上「含没有毕业面板和攻略样本的」。</div>'}`);
  }

  const exclNote = () => `<div class="note">期望词条以 <a href="https://www.gamekee.com/zsca2/cultiva-card" target="_blank">GameKee 毕业面板</a>为准：<b>加粗</b>的是毕业配比写明要刷的词条，虚框里其余的是毕业 / 顶配面板里也放了的词条，落在这些里都算对。wiki 写「有啥带啥」的角色标「不挑」，不算不匹配、也不建议洗。第二主词条按毕业面板里这件专武选的那条比对（专武第二主词条洗不掉，不对的那件留作末日支援即可）。没有毕业面板的角色才退回攻略作者面板统计 / 定位默认。毕业面板 ${esc(globalThis.BD2Panels?.fetchedAt ?? '未抓取')} 抓取，重抓用 <code>node tools/panel-crawl.mjs</code>。</div>`;

  // ---------- 主 C 适配 ----------
  function carry(a) {
    return sec('主C适配', '每个部位挑最合适的一件，✓ = 副词条全在毕业面板要的词条里', `<div class="table-wrap"><table class="t"><thead><tr><th>角色</th><th>C 服装</th><th>武器 · 盔甲 · 头盔 · 饰品 · 手部</th><th>完美</th></tr></thead><tbody>
      ${a.carry.map(c => {
        const outputs = c.profile.outputs.slice().sort((x, y) => y.level - x.level);
        const pw = c.profile.panelWant;
        const note = [c.profile.dmg ? `${esc(c.profile.dmg)}伤` : '', pw ? (pw.any ? '不挑词条' : esc(pw.ratioText)) : ''].filter(Boolean).join(' · ');
        return `<tr><td>${h.who(c.profile.uid, note)}</td>
          <td><small>${outputs.slice(0, 3).map(o => `${esc(o.costume)} +${o.level}`).join('<br>')}${outputs.length > 3 ? `<br>等 ${outputs.length} 套` : ''}</small></td>
          <td><span class="slots">${c.loadout.map(x => `<span class="slot-cell">${h.gi(x?.item, 'sm')}<span class="mark ${!x ? 'none' : x.perfect ? 'perfect' : 'part'}">${!x ? '缺' : x.perfect ? '✓' : `${x.good}/3`}</span></span>`).join('')}</span></td>
          <td class="num"><b>${c.perfect}</b><span class="faint"> / 5</span></td></tr>`;
      }).join('')}
      </tbody></table></div>`);
  }

  const carryNote = () => `<p>拥有算 C 的服装的角色，每个部位挑最合适的一件（服装练度高的先挑，专武只给本人）。哪些服装算 C 在 <a href="#outfits/c">服装 → C 设定</a> 里逐套设定（默认跟 wiki 定位）。角色名下写的是 wiki 毕业配比。</p>`;

  // ---------- 魔兽双抗 ----------
  function monster(a) {
    const prefs = globalThis.BD2GearPrefs;
    const cell = items => `<span class="slots">${items.map(item => `<span class="slot-cell">${h.gi(item, 'sm')}<span class="mark ${item ? '' : 'none'}">${item ? AI.SLOT[item.SlotType] : '缺'}</span></span>`).join('')}</span>`;
    return sec('魔兽双抗', `最近 ${prefs?.monsterArticles?.length ?? 0} 期攻略里出场最多、我也拥有的 ${a.settings.monsterCount} 名角色`, `<div class="table-wrap"><table class="t"><thead><tr><th>角色</th><th>出场</th><th>物抗套</th><th>魔抗套</th></tr></thead><tbody>
      ${a.monster.map(m => `<tr><td>${h.who(m.uid)}</td><td class="nowrap"><small>${m.articles} 期 · ${m.lineups} 个轴</small></td><td>${cell(m.sets['物抗'])}</td><td>${cell(m.sets['魔抗'])}</td></tr>`).join('')}
      </tbody></table></div>`);
  }

  const monsterNote = () => `<p>盔甲 / 头盔按主词条各备一套物抗、一套魔抗。</p>`;

  // ---------- 全部装备 ----------
  function all(a) {
    const q = ui.q.trim();
    let rows = a.rows;
    if (ui.slot >= 0) rows = rows.filter(r => r.item.SlotType === ui.slot);
    if (ui.verdict) rows = rows.filter(r => r.verdict === ui.verdict);
    if (q) rows = rows.filter(r => `${r.item.name}${h.owner(r.item)}${r.fit?.name ?? ''}${AI.tierName(r.item)}`.includes(q));
    rows = rows.slice().sort((x, y) => y.item.Grade - x.item.Grade || y.item.QualityType - x.item.QualityType || x.item.SlotType - y.item.SlotType || y.item.Level - x.item.Level);
    return sec('全部装备', '按品质、部位排序，判定来自上面几项分析', `<div class="toolbar">
        <input type="search" id="gearSearch" placeholder="搜装备名 / 角色 / 品阶" value="${esc(ui.q)}">
        <span class="seg">${[[-1, '全部'], ...AI.SLOT.map((s, i) => [i, s])].map(([v, t]) => `<button data-act="slot" data-v="${v}" class="${ui.slot === v ? 'on' : ''}">${t}</button>`).join('')}</span>
        <span class="seg">${[['', '全部判定'], ['lock', '建议锁定'], ['wash', '该洗'], ['keep', '保留'], ['dismantle', '分解']].map(([v, t]) => `<button data-act="verdict" data-v="${v}" class="${ui.verdict === v ? 'on' : ''}">${t}</button>`).join('')}</span>
        ${count(rows.length)}</div>
      <div class="table-wrap"><table class="t"><thead><tr><th>装备</th><th>部位</th><th>副词条</th><th>精炼</th><th>穿戴</th><th>判定</th><th>理由</th></tr></thead><tbody>
      ${rows.map(r => `<tr data-item="${esc(r.item.instance)}">
        <td><span class="who">${h.gi(r.item, 'sm')}<span><b>${esc(r.item.name)}</b><br><small>${esc(r.tier)}</small></span></span></td>
        <td class="nowrap">${esc(r.slot)}</td>
        <td>${h.subs(r.item, r.fit?.want?.ids)}</td>
        <td class="nowrap num"><small>${esc(globalThis.BD2Gear.rankText(r.item.rank))}</small></td>
        <td class="nowrap"><small>${esc(h.owner(r.item) || '—')}</small></td>
        <td>${h.verdict(r)}</td>
        <td><span class="chips">${r.keep.map(k => `<span class="tag">${esc(h.KEEP[k.kind] ?? k.kind)}</span>`).join('') || (r.dismantleTo != null ? `<small>${r.item.Level >= r.dismantleTo ? '直接分解' : `强化到 +${r.dismantleTo}`}</small>` : '')}</span></td></tr>`).join('')}
      </tbody></table></div>`);
  }

  const BODY = { excl: exclusives, carry, monster, all };
  const NOTE = { excl: exclNote, carry: carryNote, monster: monsterNote, all: () => '' };

  App.register('gear', {
    render(el, param) {
      const a = App.analysis;
      const tab = BODY[param] ? param : 'excl';
      const perfect = a.carry.reduce((sum, x) => sum + x.perfect, 0);
      el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>装备分析</h1>
        <p class="ph-sub">按毕业面板判断谁该穿什么、该刷哪些词条；要动手处理（强化 / 精炼 / 锁定 / 洗 / 分解）去养成。</p></div></div>
        ${tabs(tab, a)}
        <div class="answer"><div class="fig ${a.counts.mismatch ? 'bad' : 'good'}"><span>专武词条不匹配</span><b>${a.counts.mismatch}<small>件</small></b></div>
          <div class="fig"><span>主C角色</span><b>${a.carry.length}<small>名</small></b></div>
          <div class="fig"><span>部位完美适配</span><b>${perfect}<small>/ ${a.carry.length * 5}</small></b></div>
          <div class="fig"><span>本地锁定</span><b>${a.counts.locked}<small>件</small></b></div></div>
        <div class="layout single"><div class="layout-main">${BODY[tab](a)}</div></div>
        <div class="page-foot"><details><summary>判定规则与数据来源</summary><div class="foot-body">${NOTE[tab]()}<p>保留顺序：主 C › 魔兽双抗 › 末日之书全员支援。</p>${tab === 'excl' ? exclNote() : ''}</div></details></div>`;
      const search = el.querySelector('#gearSearch');
      if (search) {
        // 中文输入法拼写中（候选框开着）不重画，选完字（compositionend）再搜，免得重画把候选框打断
        const onQuery = event => {
          if (event.isComposing) return;
          ui.q = search.value;
          clearTimeout(search.timer);
          search.timer = setTimeout(() => { App.dirty.add('gear'); App.keepScroll = true; App.render(); const s = document.querySelector('#gearSearch'); if (s) { s.focus(); s.setSelectionRange(s.value.length, s.value.length); } }, 200);
        };
        search.addEventListener('input', onQuery);
        search.addEventListener('compositionend', onQuery);
        search.addEventListener('compositionstart', () => clearTimeout(search.timer));
      }
    },
    action(name, el) {
      const v = el.dataset.v;
      if (name === 'excl') ui.excl = v;
      else if (name === 'excl-default') ui.exclDefault = el.checked;
      else if (name === 'slot') ui.slot = Number(v);
      else if (name === 'verdict') ui.verdict = v;
      else return;
      App.dirty.add('gear');
      App.keepScroll = true;
      App.render();
    },
  });
})();
