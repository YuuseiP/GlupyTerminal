// 「服装」页（原「服装预设」，12-14 起分三个子标签）：
//   #outfits       练度与减费：每套服装各等级的 SP / CD 和减费档（wiki），按游戏快照显示现在 +N、潜能点了没有，对照 wiki 推荐的保底 / 毕业等级
//   #outfits/pull  抽取规划：按 wiki 抽取标签 × 梯度列出还差几件（0.5.0 随旧版界面删掉的「服装练度 / 抽取规划」标签搬回新界面）
//   #outfits/c     C 设定：逐套设定哪些服装算 C（主C / 输出位），代替 wiki「定位」按角色一刀切（同一角色每套服装定位都一样）。
//     设定存 app-state 的 costumeC（App.setCostumeC，只存和 wiki 默认不同的），判定在 bd2-outfit.js isC；
//     用到它的：装备分析「主C适配」（bd2-gearai.js profiles）、末日之书 4C / 9 辅（doomCarries、bd2-axis.js doomPlan）、
//     配队按轴配装的辅助判定（bd2-team.js isSupportRow）、欲望之塔辅助抗性（bd2-axis.js supportResist）。
// 数据口径：梯度、抽取标签、投入建议、SP / CD 只来自 wiki（data/part*.js → BD2Outfit.items）；等级和潜能只来自快照（App.outfitMatch）。
(function () {
  'use strict';
  const h = App.h;
  const { esc } = h;
  const O = globalThis.BD2Outfit;
  const art = globalThis.BD2Art ?? {};
  const TABS = [['', '练度与减费'], ['pull', '抽取规划'], ['c', 'C 设定']];
  const ELS = ['火', '水', '风', '光', '暗'];

  // ---------- 公用 ----------
  function face(owned, uid) {
    const path = owned ? art.costumes?.[owned.Id] : null;
    if (!path) return uid ? h.pt(uid, 'sm') : '<span class="pt sm"></span>';
    return `<span class="pt sm ${esc(App.charByUid?.get(uid)?.element ?? '')}"><img src="/assets/gear/${esc(path)}" alt="" loading="lazy"></span>`;
  }
  const lvText = level => level < 0 ? '未拥有' : `+${level}`;

  // 每套 wiki 服装 + 快照里的等级 / 潜能（BD2Outfit.progress）
  function levelEntries() {
    const levels = App.outfitMatch?.levels ?? {}, outfits = App.outfitMatch?.outfits ?? {};
    const charByName = new Map((App.snapshot?.characters ?? []).map(c => [c.name, c]));
    return (O.items ?? []).map(item => {
      const owned = outfits[item.key] ?? null;
      const level = item.key in levels ? levels[item.key] : -1;
      return { item, owned, uid: owned?.UseUniqueCharId ?? charByName.get(item.role)?.UniqueCharId ?? null, p: O.progress(item, level, owned) };
    });
  }

  // 输入框改了就重画，光标留在原处；中文输入法拼写中（候选框开着）不重画，选完字（compositionend）再搜，免得重画把候选框打断
  function bindSearch(el, id, set) {
    const input = el.querySelector(`#${id}`);
    if (!input) return;
    const onQuery = event => {
      if (event.isComposing) return;
      set(input.value);
      clearTimeout(input.timer);
      input.timer = setTimeout(() => { App.dirty.add('outfits'); App.keepScroll = true; App.render(); const s = document.querySelector(`#${id}`); if (s) { s.focus(); s.setSelectionRange(s.value.length, s.value.length); } }, 200);
    };
    input.addEventListener('input', onQuery);
    input.addEventListener('compositionend', onQuery);
    input.addEventListener('compositionstart', () => clearTimeout(input.timer));   // 刚打完英文又切到拼音：等着的那次重画取消
  }

  function tabs(active, counts) {
    return `<nav class="subtabs">${TABS.map(([key, label]) => `<a role="tab" tabindex="0" href="#outfits${key ? `/${key}` : ''}" class="${key === active ? 'on' : ''}">${label}<span class="count">${counts[key] || ''}</span></a>`).join('')}</nav>`;
  }

  // 一个分区：h2 + 一行小字 + 右侧工具；flush = 内容是贴边的表格 / 清单
  function sec(title, hint, tools, body, flush) {
    return `<section class="sec"><div class="sec-head"><h2>${title}</h2>${hint ? `<span class="sec-hint">${hint}</span>` : ''}${tools ? `<div class="sec-tools">${tools}</div>` : ''}</div>${flush ? body : `<div class="sec-body">${body}</div>`}</section>`;
  }

  // ---------- 练度与减费 ----------
  const lv = { scope: 'owned', show: 'all', sort: 'role', tierBy: '', q: '', els: new Set() };
  // 按 T 度分组：wiki 服装表的五列梯度（综合梯度 = wiki 综合各场景的总评），组内再按上面选的方式排序
  const LV_TIER = [['', '不分组'], ['tier', '综合'], ['pve', '推图'], ['boss', 'BOSS'], ['brawl', '末日'], ['pvp', 'PVP']];
  const TIER_ORDER = ['T0', 'T0.5', 'T1', 'T1.5', 'T2', 'T3', ''];
  // 排序：按角色分组（默认），或平铺按「还差几件」从少到多：离毕业 / 离下一个减费（含减 CD）档 / 离推荐（只写一档）或保底；已经到了、没有下一档的排最后，件数相同按梯度分高的在前
  const LV_SORT = [['role', '按角色'], ['goal', '离毕业最近'], ['cut', '离减费最近'], ['rec', '离推荐最近']];
  const lvDist = {
    goal: e => e.item.lined && e.p.state !== 'done' ? e.p.needGoal : Infinity,
    cut: e => { const next = [e.p.nextCut, e.p.nextCd].filter(x => x !== null); return next.length ? Math.min(...next) - e.p.level : Infinity; },
    rec: e => e.item.lined && e.p.needMin > 0 ? e.p.needMin : Infinity,
  };
  const LV_SHOW = [['all', '全部'], ['gap', '没毕业'], ['cut', '还有减费档'], ['pot', '潜能减费没点'], ['done', '已毕业 / 到推荐']];
  const lvMatch = {
    all: () => true,
    gap: e => ['none', 'low', 'min'].includes(e.p.state) && e.item.lined,
    cut: e => e.p.nextCut !== null || e.p.nextCd !== null,
    pot: e => e.p.potLeft,
    done: e => e.p.state === 'done',
  };

  // 7 档（+0…+5、潜）× SP / CD，最后一行标 wiki 的保底 / 毕业线
  function grid(item, p) {
    const cell = (cls, text, title = '') => `<div${cls ? ` class="${cls}"` : ''}${title ? ` title="${esc(title)}"` : ''}>${text}</div>`;
    const potOk = !!p.pot && !p.potLeft && (p.pot.sp || p.pot.cd);
    let html = cell('lh', '');
    ['+0', '+1', '+2', '+3', '+4', '+5', '潜'].forEach((t, i) => {
      html += cell(`lh${i === p.level ? ' cur' : ''}${i === 6 ? ' pot' : ''}${i === 6 && potOk ? ' ok' : ''}`, t, i === 6 ? '满破满潜：+5 且潜能点满' : i === p.level ? '游戏里现在的等级' : '');
    });
    for (const [name, list] of [['SP', item.sp], ['CD', item.cd]]) {
      html += cell('lh', name);
      for (let i = 0; i < 7; i++) {
        const v = list[i];
        const cut = i > 0 && v < list[i - 1];
        html += cell([cut ? 'cut' : '', i === p.level ? 'cur' : i < p.level ? 'got' : '', i === 6 ? 'pot' : ''].filter(Boolean).join(' '), esc(v ?? '—'), `${i === 6 ? '满破满潜' : `+${i}`} ${name} ${v ?? '—'}${cut ? `（比上一档少 ${list[i - 1] - v}）` : ''}`);
      }
    }
    html += cell('lh', '建议');
    for (let i = 0; i < 7; i++) {
      // wiki 只写了一档（「+3减费」「+0可用」）叫「推荐」，写了两档以上的最低一档叫「保底」、最高一档叫「毕业」
      const mark = !item.lined || i > 5 ? '' : i === p.goal ? `<b>${p.min === p.goal ? '推荐' : '毕业'}</b>` : i === p.min ? '保底' : '';
      html += cell(`lh mark${i === 6 ? ' pot' : ''}`, mark);
    }
    return `<div class="lvgrid">${html}</div>`;
  }

  function nowCell(item, p) {
    const line = p.min === p.goal ? '推荐' : '保底';
    if (p.level < 0) return `<span class="faint">未拥有</span>${item.lined ? `<br><small>到${line} +${p.min} 要 ${p.needMin} 件</small>` : ''}`;
    const tag = p.state === 'owned' ? '<span class="tag">已拥有</span>'
      : p.state === 'done' ? `<span class="tag good">${p.min === p.goal ? '已到推荐' : '已毕业'}</span>`
        : p.state === 'min' ? `<span class="tag warn">到保底 · 差 ${p.needGoal} 件毕业</span>`
          : `<span class="tag bad">差 ${p.needMin} 件到${line}</span>`;
    const pot = p.spOff || p.cdOff ? '，含潜能' : '';
    return `<b class="lvnow">+${p.level}</b> ${tag}<br><small>现在 SP ${esc(p.sp)} · CD ${esc(p.cd)}${pot}</small>`;
  }

  function lineCell(item, p) {
    const free = item.free ? '<span class="tag info">免费送</span> ' : '';
    const text = !item.lined ? '<span class="faint">wiki 没写等级</span>'
      : p.min === p.goal ? `推荐 <b>+${p.goal}</b>` : `保底 <b>+${p.min}</b> · 毕业 <b>+${p.goal}</b>`;
    return `${free}${text}<br><small class="muted">wiki：${esc(item.inv || '—')}</small>`;
  }

  function cutCell(item, p) {
    if (!item.cuts.length && !item.cdcuts.length) return '<span class="faint">没有减费档</span>';
    const parts = [];
    if (p.nextCut !== null) parts.push(`减费 <b>+${p.nextCut}</b>（SP ${esc(item.sp[p.nextCut - 1])}→${esc(item.sp[p.nextCut])}）`);
    if (p.nextCd !== null) parts.push(`减 CD <b>+${p.nextCd}</b>（CD ${esc(item.cd[p.nextCd - 1])}→${esc(item.cd[p.nextCd])}）`);
    if (!parts.length) return '<span class="tag good">减费档都拿到了</span>';
    const next = Math.min(...[p.nextCut, p.nextCd].filter(x => x !== null));
    return `${parts.join('<br>')}<br><small>还要 ${next - p.level} 件</small>`;
  }

  function potCell(p) {
    if (p.level < 0) return '<span class="faint">—</span>';
    if (!p.pot) return '<span class="faint">快照里没有潜能</span>';
    const node = (part, label, off, unit) => {
      if (!part) return '';
      if (part.done >= part.total) return `<span class="tag good">${label} ✓${off ? ` ${unit} −${off}` : ''}</span>`;
      return `<span class="tag warn">${label}${/[A-Z]$/.test(label) ? ' ' : ''}没点${part.total > 1 ? ` ${part.done}/${part.total}` : ''}</span>`;
    };
    const tags = [node(p.pot.sp, '潜能减费', p.potSp, 'SP'), node(p.pot.cd, '潜能减 CD', p.potCd, 'CD')].filter(Boolean);
    return `${p.pot.done >= p.pot.total ? '<b class="good-text">潜能满</b>' : `${p.pot.done} / ${p.pot.total} 个节点`}${tags.length ? `<br><span class="chips">${tags.join(' ')}</span>` : ''}`;
  }

  function levelsTable(list) {
    if (!list.length) return '<div class="empty"><b>没有符合条件的服装</b>放宽上面的筛选，或切到「含未拥有」。</div>';
    const head = '<thead><tr><th>角色</th><th>服装</th><th>强化节点（SP / CD）</th><th>现在</th><th>推荐 / 毕业等级</th><th>下一个减费</th><th>潜能</th></tr></thead>';
    const cells = e => `<td><span class="who">${face(e.owned, e.uid)}<span><b class="${e.owned ? '' : 'faint'}">${esc(e.item.skin)}</b><br><small>${tierText(e.item)} · ${esc(e.item.tag || '—')}</small></span></span></td>
        <td>${grid(e.item, e.p)}</td>
        <td class="nowrap">${nowCell(e.item, e.p)}</td>
        <td>${lineCell(e.item, e.p)}</td>
        <td class="nowrap">${cutCell(e.item, e.p)}</td>
        <td class="nowrap">${potCell(e.p)}</td>`;
    // 服装名下面的梯度：标明是哪张 T 表；按推图 / BOSS / 末日 / PVP 分组时把那一列也写上
    const tierText = item => {
      const parts = [`综合 ${esc(item.tier || '—')}`];
      if (lv.tierBy && lv.tierBy !== 'tier') parts.push(`${esc(LV_TIER.find(([v]) => v === lv.tierBy)[1])} ${esc(TIER_ORDER.includes(item[lv.tierBy]) && item[lv.tierBy] ? item[lv.tierBy] : '—')}`);
      return parts.join(' · ');
    };
    const roleCell = (e, span = 1) => `<td${span > 1 ? ` rowspan="${span}"` : ''} class="nowrap top"><b>${esc(e.item.role)}</b><br><small class="muted">${esc(e.item.attr)}·${esc(e.item.dmg)}伤 · ${esc(e.item.pos)}</small></td>`;
    // 一组服装的表格行：选了「离…最近」就平铺按还差几件排，否则按角色分组
    const rowsHtml = sub => {
      const dist = lvDist[lv.sort];
      if (dist) {
        const rows = sub.map(e => ({ e, d: dist(e) })).sort((a, b) => a.d - b.d || b.e.item.score - a.e.item.score || a.e.item.role.localeCompare(b.e.item.role, 'zh'));
        return rows.map(({ e }) => `<tr>${roleCell(e)}${cells(e)}</tr>`).join('');
      }
      const groups = new Map();
      for (const e of sub) { if (!groups.has(e.item.role)) groups.set(e.item.role, []); groups.get(e.item.role).push(e); }
      return [...groups.keys()].sort((a, b) => a.localeCompare(b, 'zh')).map(role => {
        const rows = groups.get(role).sort((x, y) => Number(x.item.idx) - Number(y.item.idx));
        return rows.map((e, i) => `<tr>${i === 0 ? roleCell(e, rows.length) : ''}${cells(e)}</tr>`).join('');
      }).join('');
    };
    let body;
    if (lv.tierBy) {
      const label = LV_TIER.find(([v]) => v === lv.tierBy)?.[1] ?? '';
      const tierOf = e => TIER_ORDER.includes(e.item[lv.tierBy]) ? e.item[lv.tierBy] : '';
      body = TIER_ORDER.map(t => {
        const sub = list.filter(e => tierOf(e) === t);
        return sub.length ? `<tr class="tiersec"><th colspan="7">${t ? `${esc(label)} ${t}` : `${esc(label)} 没有评级`}<small> · ${sub.length} 套</small></th></tr>${rowsHtml(sub)}` : '';
      }).join('');
    } else body = rowsHtml(list);
    return `<table class="t lvtable">${head}<tbody>${body}</tbody></table>`;
  }

  function levelsView(all) {
    const mine = all.filter(e => e.p.level >= 0);
    const base = lv.scope === 'owned' ? mine : all;
    const q = lv.q.trim();
    let list = base.filter(lvMatch[lv.show] ?? lvMatch.all);
    if (lv.els.size) list = list.filter(e => lv.els.has(e.item.attr));
    if (q) list = list.filter(e => `${e.item.role}${e.item.skin}${e.item.brief}`.includes(q));
    const n = key => mine.filter(lvMatch[key]).length;
    const low = mine.filter(e => e.p.state === 'low').length, half = mine.filter(e => e.p.state === 'min').length;
    const fig = (key, cls, value, label) => `<div class="fig ${cls}" data-act="lv-show" data-v="${key}" title="只看这些"><span>${label}</span><b>${value}</b></div>`;
    const snapAt = App.snapshot?.capturedAt ? h.when(App.snapshot.capturedAt) : '';
    const toolbar = `<div class="toolbar">
        <input type="search" id="lvSearch" placeholder="搜角色 / 服装 / 定位简述" value="${esc(lv.q)}">
        <span class="seg">${ELS.map(x => `<button data-act="lv-el" data-v="${x}" class="${lv.els.has(x) ? 'on' : ''}">${x}</button>`).join('')}</span>
        <span class="seg">${LV_SHOW.map(([v, t]) => `<button data-act="lv-show" data-v="${v}" class="${lv.show === v ? 'on' : ''}">${t}</button>`).join('')}</span>
        <span class="seg">${[['owned', '已拥有'], ['all', '含未拥有']].map(([v, t]) => `<button data-act="lv-scope" data-v="${v}" class="${lv.scope === v ? 'on' : ''}">${t}</button>`).join('')}</span>
        <span class="seg" title="按 wiki 梯度分组（综合 / 推图 / BOSS / 末日 / PVP），组内按右边选的方式排序">${LV_TIER.map(([v, t]) => `<button data-act="lv-tier" data-v="${v}" class="${lv.tierBy === v ? 'on' : ''}">${v ? `${t} T 表` : t}</button>`).join('')}</span>
        <span class="seg" title="按角色分组，或按还差几件从少到多平铺">${LV_SORT.map(([v, t]) => `<button data-act="lv-sort" data-v="${v}" class="${lv.sort === v ? 'on' : ''}">${t}</button>`).join('')}</span>
      </div>`;
    const answer = `<div class="answer">
        ${fig('all', '', `${mine.length}<small> / ${all.length} 套</small>`, '已拥有（wiki 收录）')}
        ${fig('done', 'good', `${n('done')}<small>套</small>`, '已毕业 / 到推荐')}
        ${fig('gap', half + low ? (low ? 'bad' : 'warn') : '', `${half + low}<small>套</small><small class="fig-note">到保底 ${half} · 没到保底 ${low}</small>`, '没毕业')}
        ${fig('cut', '', `${n('cut')}<small>套</small><small class="fig-note">潜能没点 ${n('pot')} 套</small>`, '还有减费档没拿')}
      </div>`;
    const foot = `<footer class="page-foot"><details><summary>数据来源与说明</summary><div class="foot-body"><div>SP / CD、梯度和投入建议来自 GameKee wiki；等级和潜能来自游戏快照${snapAt ? `（${esc(snapAt)}）` : ''}，在游戏里强化或点潜能后，切回终端会自动刷新（状态栏也能手动快照）。「现在 SP」在潜能减费节点点满时按 wiki 的「潜」列减掉。</div>
        ${App.outfitMatch?.extra?.length ? `<div>另有 ${App.outfitMatch.extra.length} 套已拥有的服装 wiki 表没收录（多为低星或新服装），这里不列。</div>` : ''}</div></details></footer>`;
    // wiki 有这名角色、账号也有这套，但服装表里还没有：多半是刚出的新服装，明说，免得以为没读到（12-22 主人：怎么没有圣诞奇迹）
    const known = new Set(all.map(e => e.item.role));
    const fresh = (App.outfitMatch?.extra ?? []).filter(e => known.has(e.who) && (!q || `${e.who}${e.name}`.includes(q)));
    const newNote = fresh.length ? `<div class="note">您有、但服装表里还没有的新服装：${fresh.map(e => `${esc(e.who)}「${esc(e.name)}」${lvText(e.level)}`).join('、')}。wiki 填好梯度和 SP / CD 后，攻略库同步时会自动补上（每 3 天查一次）。</div>` : '';
    return `${answer}
      <div class="layout single"><div class="layout-main">${newNote}
      ${sec('服装练度', `${list.length} 套 · 强化节点每格是那一档的 SP / CD，绿字 = 减费档，蓝框 = 现在的等级`, '', `<div class="sec-body">${toolbar}</div>${levelsTable(list)}`, true)}
      </div></div>${foot}`;
  }

  // ---------- 抽取规划 ----------
  function pullView(all) {
    const line = App.store.outfitLine === 'goal' ? 'goal' : 'min';
    const target = e => e.item.free ? 5 : e.item[line];
    const sorted = [...all].sort((a, b) => b.item.score - a.item.score || a.p.level - b.p.level);
    const free = sorted.filter(e => e.item.free && e.p.level < 5);
    const tier = w => sorted.filter(e => !e.item.free && e.item.lined && (w === 5 ? e.item.tw >= 5 : e.item.tw === w) && e.p.level < target(e));
    const p1 = tier(5), p2 = tier(4), p3 = tier(3);
    const total = list => list.reduce((sum, e) => sum + target(e) - e.p.level, 0);
    const must = all.filter(e => e.item.tw >= 5 && !e.item.free && e.item.lined);
    const mustOk = must.filter(e => e.p.level >= e.item.min).length;
    const li = e => {
      const tgt = target(e), next = e.item.cuts.find(x => x > e.p.level);
      return `<li>${face(e.owned, e.uid)}<div class="grow"><div><b>${esc(e.item.role)}</b> · ${esc(e.item.skin)}</div>
        <small>${esc(e.item.tag)} · ${esc(e.item.tier || '—')} · wiki：${esc(e.item.inv || '—')}${next ? ` · 下一个减费 +${next}（SP ${esc(e.item.sp[next - 1])}→${esc(e.item.sp[next])}）` : ''}</small></div>
        <span class="end"><b>${lvText(e.p.level)} → +${tgt}</b><br><small>差 ${tgt - e.p.level} 件</small></span></li>`;
    };
    const card = (title, sub, list) => sec(title, sub, '', list.length ? `<ul class="list">${list.map(li).join('')}</ul>` : '<div class="empty"><b>这一档已经清空了</b></div>', false);
    const lineName = line === 'goal' ? '毕业线' : '保底线';
    const fig = (cls, value, label, note = '') => `<div class="fig ${cls}"><span>${label}</span><b>${value}${note ? `<small class="fig-note">${note}</small>` : ''}</b></div>`;
    return `<div class="answer">
        ${fig(mustOk === must.length ? 'good' : 'warn', `${mustOk}<small> / ${must.length}</small>`, '「必抽」已到保底线')}
        ${fig(p1.length + p2.length ? 'warn' : 'good', `${total(p1) + total(p2)}<small>件</small>`, '必抽 + 建议抽还差', lineName)}
        ${fig('', `${total(p3)}<small>件</small>`, '可抽 / 开图鉴还差')}
        ${fig(free.length ? 'warn' : 'good', `${free.length}<small>套</small>`, '免费送的没领满')}
      </div>
      <div class="layout single"><div class="layout-main">
        ${sec('抽取线', '按 wiki 抽取标签分档，档内按「标签 × 梯度」排，同分辅助优先；保底 / 毕业线取自 wiki 投入建议里最低 / 最高的 +N', `<span class="seg">${[['min', '保底线'], ['goal', '毕业线']].map(([v, t]) => `<button data-act="pull-line" data-v="${v}" class="${line === v ? 'on' : ''}">${t}</button>`).join('')}</span><button class="btn sm" data-act="pull-copy" title="已拥有的服装，一行一套「角色 服装 +N」">复制练度文本</button>`, '', true)}
        <div class="cols2">
        ${card('第一优先 · 必抽', `共差 ${total(p1)} 件`, p1)}
        ${card('第二优先 · 建议抽', `共差 ${total(p2)} 件`, p2)}
        ${card('有余力 · 可抽 / 开图鉴', `共差 ${total(p3)} 件`, p3)}
        ${card('免费送的，记得领满', `${free.length} 套没到 +5`, free)}
        </div>
      </div></div>`;
  }

  // ---------- C 设定 ----------
  const ui = { scope: 'owned', show: 'all', q: '' };
  const SHOW = [['all', '全部'], ['c', '算 C'], ['notc', '不算 C'], ['changed', '手动改过'], ['odd', '和简述对不上']];

  const rowByCode = () => new Map((globalThis.BD ?? []).map(row => [`${row[15]}-${row[16]}`, row]));

  function entries() {
    const outfits = App.outfitMatch?.outfits ?? {};
    const charByName = new Map((App.snapshot?.characters ?? []).map(c => [c.name, c]));
    return (globalThis.BD ?? []).map(row => {
      const code = `${row[15]}-${row[16]}`;
      const owned = outfits[code] ?? null;
      const c = O.isC(row), hint = O.cHint(row);
      return {
        row, code, who: row[0], skin: row[4], owned, level: owned ? Number(owned.Level) || 0 : -1,
        uid: owned?.UseUniqueCharId ?? charByName.get(row[0])?.UniqueCharId ?? null,
        c, def: O.cDefault(row), over: O.hasCOverride(row), hint, odd: hint !== null && hint !== c, label: O.cLabel(row),
      };
    });
  }

  function toggle(e) {
    return `<span class="seg"><button data-act="c-set" data-code="${esc(e.code)}" data-v="1" class="${e.c ? 'on' : ''}" title="当输出位：主C 精配装备、可进末日第三排">${e.row[3] === '生命c' ? '生命 C' : 'C'}</button><button data-act="c-set" data-code="${esc(e.code)}" data-v="0" class="${e.c ? '' : 'on'}" title="当辅助：不做主C 精配，末日放第一排">辅助</button></span>`;
  }

  function tags(e) {
    const out = [];
    if (e.over) out.push(`<span class="tag accent" title="wiki 定位是「${esc(e.row[3])}」，这里手动改过">手动 · wiki 是${esc(e.row[3])}</span>`);
    if (e.odd) out.push(`<span class="tag warn" title="按 wiki 定位简述「${esc(e.row[12])}」猜的">简述像${e.hint ? ' C' : '辅助'}</span>`);
    return out.join(' ');
  }

  function table(list, base) {
    if (!list.length) return '<div class="empty"><b>没有符合条件的服装</b>放宽上面的筛选，或切到「含未拥有」。</div>';
    const groups = new Map();
    for (const e of list) { if (!groups.has(e.who)) groups.set(e.who, []); groups.get(e.who).push(e); }
    const total = new Map();
    for (const e of base) { const t = total.get(e.who) ?? { n: 0, c: 0 }; t.n++; if (e.c) t.c++; total.set(e.who, t); }
    const body = [...groups.keys()].sort((a, b) => a.localeCompare(b, 'zh')).map(who => {
      const rows = groups.get(who).sort((x, y) => Number(x.row[16]) - Number(y.row[16]));
      const t = total.get(who) ?? { n: rows.length, c: 0 };
      return rows.map((e, i) => `<tr>
        ${i === 0 ? `<td rowspan="${rows.length}" class="top"><b>${esc(who)}</b><br><small class="muted">${esc(e.row[1])}·${esc(e.row[2])}伤 · ${t.c} / ${t.n} 套算 C</small></td>` : ''}
        <td><span class="who">${face(e.owned, e.uid)}<span><b class="${e.owned ? '' : 'faint'}">${esc(e.skin)}</b><br><small>${e.owned ? `+${e.level}` : '<span class="faint">未拥有</span>'}</small></span></span></td>
        <td class="nowrap"><small>${esc(e.row[3])}</small></td>
        <td><small>${esc(e.row[12] || '—')}</small></td>
        <td class="nowrap"><small>综合 ${esc(e.row[5] || '—')} · 末日 ${esc(e.row[8] || '—')}</small></td>
        <td class="nowrap">${toggle(e)}</td>
        <td><span class="chips">${tags(e)}</span></td></tr>`).join('');
    }).join('');
    return `<table class="t"><thead><tr><th>角色</th><th>服装</th><th>wiki 定位</th><th>定位简述</th><th>梯度</th><th>算不算 C</th><th>备注</th></tr></thead><tbody>${body}</tbody></table>`;
  }

  function effects() {
    const a = App.analysis;
    const carry = a?.carry ?? [];
    const doomC = a?.doom?.carries ?? [];
    const names = list => list.slice(0, 14).map(esc).join('、') + (list.length > 14 ? ` 等 ${list.length} 人` : '');
    return `<section class="sec"><div class="sec-head"><h2>现在的结果</h2><span class="sec-hint">改完立即重算</span></div>
      <ul class="list sec-body">
        <li><span class="tag accent">主C适配</span><div class="grow"><div><b>${carry.length} 名角色</b>拥有算 C 的服装，每个部位精配一件装备（服装练度高的先挑） <a href="#gear/carry">看配装 →</a></div><small>${names(carry.map(c => c.profile.name)) || '—'}</small></div></li>
        <li><span class="tag accent">末日之书</span><div class="grow"><div><b>第三排 4C</b>只从算 C 的输出服装里挑（生命 C 放第一排），第一排 9 辅从其余服装里挑 <a href="#doom/lineup">看阵容 →</a></div><small>穿戴计划的主 C：${names(doomC.map(c => c.name)) || '—'}</small></div></li>
        <li><span class="tag accent">配队</span><div class="grow"><div><b>按此轴配装</b>：攻略这条轴用的服装都不算 C 的角色按辅助配（防御 / 血量优先，排在主 C 之后分装备）</div><small>没改过的服装照旧按 wiki 定位和定位简述判断；欲望之塔「辅助抗性」检查也按这里</small></div></li>
      </ul>
      <div class="sec-body"><small class="muted">主C适配决定哪些装备「有用」：改完后养成页的强化 / 精炼 / 分解清单会跟着重算，但已经同步给 F10 助手的清单（gear-ops.json）不会自己变——去 <a href="#grow">养成</a> 重新同步，或者等下一份快照自动同步。</small></div>
    </section>`;
  }

  function cView(all) {
    const mine = all.filter(e => e.owned);
    const base = ui.scope === 'owned' ? mine : all;
    const q = ui.q.trim();
    let list = base;
    if (ui.show === 'c') list = list.filter(e => e.c);
    else if (ui.show === 'notc') list = list.filter(e => !e.c);
    else if (ui.show === 'changed') list = list.filter(e => e.over);
    else if (ui.show === 'odd') list = list.filter(e => e.odd);
    if (q) list = list.filter(e => `${e.who}${e.skin}${e.row[12]}${e.row[3]}`.includes(q));
    const overN = Object.keys(O.getCOverrides()).length;
    const oddMine = mine.filter(e => e.odd);
    const extra = App.outfitMatch?.extra?.length ?? 0;
    const fig = (cls, value, label) => `<div class="fig ${cls}"><span>${label}</span><b>${value}</b></div>`;
    return `<div class="answer">
        ${fig('', `${mine.length}<small>套</small>`, '已拥有（对上 wiki）')}
        ${fig('', `${mine.filter(e => e.c).length}<small>套</small>`, '算 C')}
        ${fig('', `${mine.filter(e => !e.c).length}<small>套</small>`, '按辅助')}
        ${fig(oddMine.length ? 'warn' : '', `${oddMine.length}<small>套</small>`, '和定位简述对不上')}
      </div>
      <div class="layout"><div class="layout-main">
        ${sec('逐套设定', `${list.length} 套 · 手动改过 ${overN} 套`, `<button class="btn sm" data-act="c-hint-all" ${oddMine.length ? '' : 'disabled'} title="已拥有、和 wiki 定位简述对不上的服装，按简述改（如「最厚盾辅」改成辅助）">对不上的按简述改（${oddMine.length}）</button><button class="btn sm ghost" data-act="c-reset-all" ${overN ? '' : 'disabled'}>全部恢复跟随 wiki</button>`,
          `<div class="sec-body"><div class="toolbar">
        <input type="search" id="outfitSearch" placeholder="搜角色 / 服装 / 定位简述" value="${esc(ui.q)}">
        <span class="seg">${SHOW.map(([v, t]) => `<button data-act="c-show" data-v="${v}" class="${ui.show === v ? 'on' : ''}">${t}</button>`).join('')}</span>
        <span class="seg">${[['owned', '已拥有'], ['all', '含未拥有']].map(([v, t]) => `<button data-act="c-scope" data-v="${v}" class="${ui.scope === v ? 'on' : ''}">${t}</button>`).join('')}</span>
      </div></div>${table(list, base)}`, true)}
      </div><div class="layout-side">${effects()}</div></div>
      <footer class="page-foot"><details><summary>说明</summary><div class="foot-body"><div>「简述像辅助 / 像 C」是按 wiki 定位简述猜的（写了「辅 / 坦克 / 回血 / 奶 / 拐」算辅助，「自拐」不算；写了「c / 输出」算 C；两样都写的不猜），只是提示，不会自动改。
        改回和 wiki 一样就不再记录（跟随 wiki）。${extra ? `wiki 表没收录的 ${extra} 套服装不在这里（这些角色没有 wiki 定位，配装按面板判断）。` : ''}</div></div></details></footer>`;
  }

  // ---------- 页面 ----------
  const LEDE = {
    '': '每套服装各等级的 SP / CD 和减费档，对照 wiki 推荐的保底 / 毕业等级。',
    pull: '还差哪些服装、各差几件，按 wiki 抽取标签和梯度排优先级。',
    c: '逐套设定哪些服装算 C（输出位），默认跟 wiki「定位」走，这里可以一套一套改；设定存在本地，不改 wiki 数据。',
  };

  App.register('outfits', {
    render(el, param) {
      const tab = TABS.some(([key]) => key === param) ? param : '';
      const all = levelEntries();
      const counts = {
        '': all.filter(e => e.p.level >= 0 && ['low', 'min'].includes(e.p.state)).length,
        pull: all.filter(e => !e.item.free && e.item.lined && e.item.tw >= 4 && e.p.level < e.item[App.store.outfitLine === 'goal' ? 'goal' : 'min']).length,
        c: Object.keys(O.getCOverrides()).length,
      };
      const body = tab === 'pull' ? pullView(all) : tab === 'c' ? cView(entries()) : levelsView(all);
      el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>服装</h1><p class="ph-sub">${LEDE[tab]}</p></div></div>
        ${tabs(tab, counts)}${body}`;
      bindSearch(el, 'lvSearch', v => { lv.q = v; });
      bindSearch(el, 'outfitSearch', v => { ui.q = v; });
    },
    action(name, el) {
      if (name === 'c-set') return setOne(el.dataset.code, el.dataset.v === '1');
      if (name === 'c-hint-all') return hintAll();
      if (name === 'pull-copy') return copyLevels(el);
      if (name === 'c-show') ui.show = el.dataset.v;
      else if (name === 'c-scope') ui.scope = el.dataset.v;
      else if (name === 'lv-show') lv.show = el.dataset.v;
      else if (name === 'lv-scope') lv.scope = el.dataset.v;
      else if (name === 'lv-sort') lv.sort = el.dataset.v;
      else if (name === 'lv-tier') lv.tierBy = el.dataset.v;
      else if (name === 'lv-el') { const v = el.dataset.v; if (lv.els.has(v)) lv.els.delete(v); else lv.els.add(v); }
      else if (name === 'pull-line') { App.store.outfitLine = el.dataset.v === 'goal' ? 'goal' : 'min'; App.saveStore(); }
      else if (name === 'c-reset-all') {
        const n = Object.keys(O.getCOverrides()).length;
        if (!n || !confirm(`把手动改过的 ${n} 套服装全部恢复成跟随 wiki 定位？`)) return;
        App.setCostumeC({});
        return App.toast(`已恢复 ${n} 套服装跟随 wiki，已重新分析`);
      } else return;
      App.dirty.add('outfits');
      App.keepScroll = true;
      App.render();
    },
  });

  // 「角色 服装 +N」一行一套，已拥有的都列上
  function copyLevels(btn) {
    const text = levelEntries().filter(e => e.p.level >= 0).map(e => `${e.item.role} ${e.item.skin} +${e.p.level}`).join('\n');
    Promise.resolve(navigator.clipboard?.writeText(text)).then(() => { btn.textContent = '已复制'; App.toast(`已复制 ${text.split('\n').length} 套服装的练度`); }).catch(() => App.toast('复制失败：剪贴板不可用'));
  }

  // 和 wiki 默认一样就删掉记录（跟随 wiki），不一样才记
  function put(next, row, want) {
    const code = `${row[15]}-${row[16]}`;
    if (want === O.cDefault(row)) delete next[code]; else next[code] = want;
  }

  function setOne(code, want) {
    const row = rowByCode().get(code);
    if (!row || O.isC(row) === want) return;
    const next = O.getCOverrides();
    put(next, row, want);
    App.setCostumeC(next);
    App.toast(`「${row[0]}·${row[4]}」${want ? '算 C' : '按辅助'}，已重新分析`);
  }

  function hintAll() {
    const odd = entries().filter(e => e.owned && e.odd);
    if (!odd.length) return;
    const toC = odd.filter(e => e.hint).length;
    if (!confirm(`按 wiki 定位简述改 ${odd.length} 套已拥有的服装（${odd.length - toC} 套改辅助、${toC} 套改 C）？\n\n之后可以在表里逐套改回，或者点「全部恢复跟随 wiki」。`)) return;
    const next = O.getCOverrides();
    for (const e of odd) put(next, e.row, e.hint);
    App.setCostumeC(next);
    App.toast(`已按定位简述改了 ${odd.length} 套服装，已重新分析`);
  }
})();
