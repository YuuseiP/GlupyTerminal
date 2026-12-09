// 「服装预设」页：逐套设定哪些服装算 C（主C / 输出位），代替 wiki「定位」按角色一刀切（同一角色每套服装定位都一样）。
// 设定存 app-state 的 costumeC（App.setCostumeC，只存和 wiki 默认不同的），判定在 bd2-outfit.js isC；
// 用到它的：装备分析「主C适配」（bd2-gearai.js profiles）、末日之书 4C / 9 辅（doomCarries、bd2-axis.js doomPlan）、
// 配队按轴配装的辅助判定（bd2-team.js isSupportRow）、欲望之塔辅助抗性（bd2-axis.js supportResist）。
(function () {
  'use strict';
  const h = App.h;
  const { esc } = h;
  const O = globalThis.BD2Outfit;
  const art = globalThis.BD2Art ?? {};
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

  function face(e) {
    const path = e.owned ? art.costumes?.[e.owned.Id] : null;
    if (!path) return e.uid ? h.pt(e.uid, 'sm') : '<span class="pt sm"></span>';
    return `<span class="pt sm ${esc(App.charByUid?.get(e.uid)?.element ?? '')}"><img src="/assets/gear/${esc(path)}" alt="" loading="lazy"></span>`;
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
    if (!list.length) return '<div class="empty-state">没有符合条件的服装</div>';
    const groups = new Map();
    for (const e of list) { if (!groups.has(e.who)) groups.set(e.who, []); groups.get(e.who).push(e); }
    const total = new Map();
    for (const e of base) { const t = total.get(e.who) ?? { n: 0, c: 0 }; t.n++; if (e.c) t.c++; total.set(e.who, t); }
    const body = [...groups.keys()].sort((a, b) => a.localeCompare(b, 'zh')).map(who => {
      const rows = groups.get(who).sort((x, y) => Number(x.row[16]) - Number(y.row[16]));
      const t = total.get(who) ?? { n: rows.length, c: 0 };
      return rows.map((e, i) => `<tr>
        ${i === 0 ? `<td rowspan="${rows.length}" style="vertical-align:top"><b>${esc(who)}</b><br><small class="muted">${esc(e.row[1])}·${esc(e.row[2])}伤 · ${t.c} / ${t.n} 套算 C</small></td>` : ''}
        <td><span class="who">${face(e)}<span><b class="${e.owned ? '' : 'faint'}">${esc(e.skin)}</b><br><small>${e.owned ? `+${e.level}` : '<span class="faint">未拥有</span>'}</small></span></span></td>
        <td class="nowrap"><small>${esc(e.row[3])}</small></td>
        <td><small>${esc(e.row[12] || '—')}</small></td>
        <td class="nowrap"><small>综合 ${esc(e.row[5] || '—')} · 末日 ${esc(e.row[8] || '—')}</small></td>
        <td class="nowrap">${toggle(e)}</td>
        <td><span class="chips">${tags(e)}</span></td></tr>`).join('');
    }).join('');
    return `<div class="table-wrap"><table class="t"><thead><tr><th>角色</th><th>服装</th><th>wiki 定位</th><th>定位简述</th><th>梯度</th><th>算不算 C</th><th>备注</th></tr></thead><tbody>${body}</tbody></table></div>`;
  }

  function effects() {
    const a = App.analysis;
    const carry = a?.carry ?? [];
    const doomC = a?.doom?.carries ?? [];
    const names = list => list.slice(0, 14).map(esc).join('、') + (list.length > 14 ? ` 等 ${list.length} 人` : '');
    return `<section class="card" style="margin-bottom:16px">
      <header><h2>现在的结果</h2><small>改完立即重算</small></header>
      <ul class="list">
        <li><span class="tag accent">主C适配</span><div class="grow" style="white-space:normal"><div><b>${carry.length} 名角色</b>拥有算 C 的服装，每个部位精配一件装备（服装练度高的先挑） <a href="#gear/carry">看配装 →</a></div><small>${names(carry.map(c => c.profile.name)) || '—'}</small></div></li>
        <li><span class="tag accent">末日之书</span><div class="grow" style="white-space:normal"><div><b>第三排 4C</b>只从算 C 的输出服装里挑（生命 C 放第一排），第一排 9 辅从其余服装里挑 <a href="#doom/lineup">看阵容 →</a></div><small>穿戴计划的主 C：${names(doomC.map(c => c.name)) || '—'}</small></div></li>
        <li><span class="tag accent">配队</span><div class="grow" style="white-space:normal"><div><b>按此轴配装</b>：攻略这条轴用的服装都不算 C 的角色按辅助配（防御 / 血量优先，排在主 C 之后分装备）</div><small>没改过的服装照旧按 wiki 定位和定位简述判断；欲望之塔「辅助抗性」检查也按这里</small></div></li>
      </ul>
      <div class="note">主C适配决定哪些装备「有用」：改完后养成页的强化 / 精炼 / 分解清单会跟着重算，但已经同步给 F10 助手的清单（gear-ops.json）不会自己变——去 <a href="#grow">养成</a> 重新同步，或者等下一份快照自动同步。</div>
    </section>`;
  }

  App.register('outfits', {
    render(el) {
      const all = entries();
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
      el.innerHTML = `<div class="page-head"><div class="titles"><div class="eyebrow">分析 · 服装预设</div><h1>服装预设</h1>
        <p class="lede">逐套设定哪些服装算 C（输出位）。默认跟 GameKee wiki 的「定位」走，但 wiki 是按角色整体标的——黛安娜三套都写「输出」、黎维塔三套都写「生命c」——这里可以一套一套改。设定存在本地（captures/app-state.json），不改 wiki 数据。</p></div></div>
        <div class="kpis">
          <div class="kpi"><b>${mine.length}</b><span>套已拥有（对上 wiki）</span></div>
          <div class="kpi accent"><b>${mine.filter(e => e.c).length}</b><span>套算 C</span></div>
          <div class="kpi"><b>${mine.filter(e => !e.c).length}</b><span>套按辅助</span></div>
          <div class="kpi ${overN ? 'good' : ''}"><b>${overN}</b><span>套手动改过</span></div>
          <div class="kpi ${oddMine.length ? 'warn' : ''}"><b>${oddMine.length}</b><span>套和定位简述对不上</span></div>
        </div>
        ${effects()}
        <div class="toolbar">
          <input type="search" id="outfitSearch" placeholder="搜角色 / 服装 / 定位简述" value="${esc(ui.q)}">
          <span class="seg">${SHOW.map(([v, t]) => `<button data-act="c-show" data-v="${v}" class="${ui.show === v ? 'on' : ''}">${t}</button>`).join('')}</span>
          <span class="seg">${[['owned', '已拥有'], ['all', '含未拥有']].map(([v, t]) => `<button data-act="c-scope" data-v="${v}" class="${ui.scope === v ? 'on' : ''}">${t}</button>`).join('')}</span>
          <span class="muted" style="margin-left:auto">${list.length} 套</span>
          <button class="btn sm" data-act="c-hint-all" ${oddMine.length ? '' : 'disabled'} title="已拥有、和 wiki 定位简述对不上的服装，按简述改（如「最厚盾辅」改成辅助）">对不上的按简述改（${oddMine.length}）</button>
          <button class="btn sm ghost" data-act="c-reset-all" ${overN ? '' : 'disabled'}>全部恢复跟随 wiki</button>
        </div>
        ${table(list, base)}
        <div class="note">「简述像辅助 / 像 C」是按 wiki 定位简述猜的（写了「辅 / 坦克 / 回血 / 奶 / 拐」算辅助，「自拐」不算；写了「c / 输出」算 C；两样都写的不猜），只是提示，不会自动改。
          改回和 wiki 一样就不再记录（跟随 wiki）。${extra ? `wiki 表没收录的 ${extra} 套服装不在这里（这些角色没有 wiki 定位，配装按面板判断）。` : ''}</div>`;
      const search = el.querySelector('#outfitSearch');
      if (search) {
        search.addEventListener('input', () => {
          ui.q = search.value;
          clearTimeout(search.timer);
          search.timer = setTimeout(() => { App.dirty.add('outfits'); App.keepScroll = true; App.render(); const s = document.querySelector('#outfitSearch'); s.focus(); s.setSelectionRange(s.value.length, s.value.length); }, 200);
        });
      }
    },
    action(name, el) {
      if (name === 'c-set') return setOne(el.dataset.code, el.dataset.v === '1');
      if (name === 'c-show') ui.show = el.dataset.v;
      else if (name === 'c-scope') ui.scope = el.dataset.v;
      else if (name === 'c-hint-all') return hintAll();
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
