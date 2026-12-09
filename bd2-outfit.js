// 服装强化规划（整合进配装器）：wiki 数据 data/part*.js + 游戏快照 costumes[].Level → 强化总表 / 抽取规划 / 游戏内变化记录
(function (root) {
  'use strict';
  const STORE = 'bd2-outfit-v1';
  const TAGW = t => /必抽|限定必抽|必抽限定/.test(t) && !/必抽\+0/.test(t) ? 5 : /建议抽/.test(t) ? 4 : /可抽|开图鉴|必抽\+0|限定/.test(t) ? 3 : /看需求/.test(t) ? 2 : /慎抽|PVP|糕手|联动/.test(t) ? 1 : 0;
  const TIERW = t => ({ T0: 6, 'T0.5': 5, T1: 4, 'T1.5': 3, T2: 2, T3: 1 })[t] || 0;
  const isFree = (tag, inv) => /免费|白送\+5|送\+5/.test(tag + inv);
  const norm = text => String(text ?? '').replace(/[\s·・\-—「」『』《》()（）!！?？,，.。:：~～]/g, '').toLowerCase();
  // 「叛夜」⊂「背叛之夜」这类 wiki 与客户端译名差异：短名按顺序出现在长名里即视为同一套
  const subseq = (short, long) => { let i = 0; for (const ch of long) if (ch === short[i]) i++; return short.length >= 2 && i === short.length; };

  const items = (root.BD ?? []).map(row => {
    const [role, attr, dmg, pos, skin, tier, pve, boss, brawl, pvp, tag, inv, brief, spS, cdS, cid, idx] = row;
    const sp = String(spS).split('/').map(Number), cd = String(cdS).split('/').map(Number);
    const nums = [...String(inv).matchAll(/\+(\d)/g)].map(m => +m[1]);
    let min = nums.length ? Math.min(...nums) : 0, goal = nums.length ? Math.max(...nums) : 0;
    if (/拉满|抽满/.test(inv)) goal = 5;
    const free = isFree(tag, inv); if (free) { min = 5; goal = 5; }
    const cuts = [], cdcuts = [];
    for (let i = 1; i <= 5; i++) { if (sp[i] < sp[i - 1]) cuts.push(i); if (cd[i] < cd[i - 1]) cdcuts.push(i); }
    const tw = TAGW(tag);
    const score = tw * 10 + Math.max(TIERW(tier), TIERW(boss)) + (pos === '辅助' ? .5 : 0);
    return { key: `${cid}-${idx}`, role, attr, dmg, pos, skin, tier, pve, boss, brawl, pvp, tag, inv, brief, sp, cd, cid, idx, min, goal, free, cuts, cdcuts, tw, score };
  });
  const byKey = new Map(items.map(item => [item.key, item]));

  function loadStore() {
    try { return { mode: 'min', levels: null, changes: [], ...(JSON.parse(localStorage.getItem(STORE)) ?? {}) }; }
    catch { return { mode: 'min', levels: null, changes: [] }; }
  }

  // 把快照服装逐套对到 wiki 行；返回 { levels: {key: 0..5}, outfits: {key: costume}, extra: [未收录的已拥有服装] }
  function matchSnapshot(snapshot) {
    const charName = new Map((snapshot?.characters ?? []).map(character => [character.UniqueCharId, character.name]));
    const rowsByRole = new Map();
    for (const item of items) { if (!rowsByRole.has(item.role)) rowsByRole.set(item.role, []); rowsByRole.get(item.role).push(item); }
    const levels = {}, outfits = {}, extra = [];
    for (const outfit of snapshot?.costumes ?? []) {
      const who = charName.get(outfit.UseUniqueCharId);
      const rows = rowsByRole.get(who) ?? [];
      const name = norm(outfit.name);
      const hit = rows.find(item => norm(item.skin) === name)
        ?? rows.find(item => { const skin = norm(item.skin); return skin.includes(name) || name.includes(skin); })
        ?? rows.find(item => { const skin = norm(item.skin); return name.length < skin.length ? subseq(name, skin) : subseq(skin, name); });
      if (!hit) { extra.push({ who: who ?? `#${outfit.UseUniqueCharId}`, name: outfit.name, level: outfit.Level }); continue; }
      const level = Math.max(0, Math.min(5, Number(outfit.Level) || 0));
      if (!(hit.key in levels) || level > levels[hit.key]) { levels[hit.key] = level; outfits[hit.key] = outfit; }
    }
    return { levels, outfits, extra };
  }

  function create({ esc, portrait }) {
    let store = loadStore();
    let levels = {}, outfits = {}, extra = [], capturedAt = null;
    const filter = { q: '', els: new Set(), tag: '', own: '' };
    const save = () => { try { localStorage.setItem(STORE, JSON.stringify(store)); } catch { } };
    const lvOf = key => key in levels ? levels[key] : -1;
    const target = item => store.mode === 'goal' ? item.goal : item.min;
    const lvText = value => value < 0 ? '未拥有' : `+${value}`;

    // 每次收到新快照：对比上次记录的等级，记下游戏内发生的变化
    function update(snapshot) {
      const matched = matchSnapshot(snapshot);
      levels = matched.levels; outfits = matched.outfits; extra = matched.extra;
      capturedAt = snapshot?.capturedAt ?? null;
      const prev = store.levels;
      if (prev) {
        const keys = new Set([...Object.keys(prev), ...Object.keys(levels)]);
        const fresh = [];
        for (const key of keys) {
          const from = key in prev ? prev[key] : -1, to = lvOf(key);
          if (from !== to && byKey.has(key)) fresh.push({ key, from, to, at: capturedAt });
        }
        if (fresh.length) store.changes = [...fresh, ...(store.changes ?? [])].slice(0, 40);
      }
      store.levels = { ...levels };
      save();
    }

    function lvGrid(item) {
      const my = lvOf(item.key), tgt = target(item);
      let html = '<div class="olv">' + ['+0', '+1', '+2', '+3', '+4', '+5', '潜'].map((t, i) => `<div class="h${i === my ? ' mine' : ''}">${t}</div>`).join('');
      html += item.sp.map((v, i) => `<div class="${i > 0 && v < item.sp[i - 1] ? 'c' : ''}${i === my ? ' mine' : i < my ? ' got' : ''}${i === tgt && i < 6 ? ' goal' : ''}" title="SP ${v}">${v}</div>`).join('');
      html += item.cd.map((v, i) => `<div class="cdrow${i > 0 && v < item.cd[i - 1] ? ' c' : ''}" title="CD ${v}">${v}</div>`).join('');
      return html + '</div>';
    }
    const tagCls = item => item.free ? 'free' : item.tw >= 5 ? 'w5' : item.tw === 4 ? 'w4' : '';
    const who = item => `${portrait(item.role, outfits[item.key]?.Id)}<span class="oel oel-${item.attr}">${item.attr}</span>`;

    function changesCard() {
      const list = (store.changes ?? []).slice(0, 12);
      if (!list.length) return `<div class="banner dim-banner">服装等级直接读取游戏快照（切到终端窗口时采集器刷新一次，状态栏也能手动快照）。游戏里抽到或强化服装后，切回终端这里会自动列出变化。</div>`;
      const when = at => { const d = new Date(at); return Number.isNaN(d.getTime()) ? '' : d.toLocaleString('zh-CN', { hour12: false, month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' }); };
      return `<div class="banner">游戏内最近变化：${list.map(change => { const item = byKey.get(change.key); return `<span class="ochg">${esc(item.role)}·${esc(item.skin)} <b>${lvText(change.from)} → ${lvText(change.to)}</b> <small>${when(change.at)}</small></span>`; }).join('')}
        <button class="sm ghost" data-oact="clear">清空记录</button></div>`;
    }

    function stats() {
      const own = items.filter(item => lvOf(item.key) >= 0);
      const must = items.filter(item => item.tw >= 5 && !item.free);
      const mustOk = must.filter(item => lvOf(item.key) >= item.min).length;
      const copies = own.reduce((sum, item) => sum + lvOf(item.key) + 1, 0);
      const gap = items.filter(item => item.tw >= 4 && !item.free).reduce((sum, item) => sum + Math.max(0, target(item) - lvOf(item.key)), 0);
      return `<div class="ostats">${[[`${own.length} / ${items.length}`, '已拥有 wiki 收录服装'], [copies, '已投入件数（含 +0）'], [`${mustOk} / ${must.length}`, '「必抽」已达保底线'], [gap, `必抽+建议抽还差（${store.mode === 'goal' ? '进阶' : '保底'}）`]]
        .map(([b, s]) => `<div class="ostat"><b>${b}</b><span>${s}</span></div>`).join('')}</div>`;
    }

    function modeSeg() {
      return `<div class="seg" id="oMode">${[['min', '保底线'], ['goal', '进阶线']].map(([v, t]) => `<button data-omode="${v}" class="${store.mode === v ? 'on' : ''}">${t}</button>`).join('')}</div>`;
    }

    function renderTable(el) {
      const q = filter.q.trim();
      let prev = '';
      const rows = items.filter(item => {
        if (q && !(item.role + item.skin).includes(q)) return false;
        if (filter.els.size && !filter.els.has(item.attr)) return false;
        if (filter.tag === 'free') { if (!item.free) return false; } else if (filter.tag !== '' && (item.free || item.tw !== +filter.tag)) return false;
        const my = lvOf(item.key);
        if (filter.own === 'own' && my < 0) return false;
        if (filter.own === 'not' && my >= 0) return false;
        if (filter.own === 'gap' && !(my < target(item) && item.tw >= 2)) return false;
        return true;
      }).map(item => {
        const first = item.role !== prev; prev = item.role;
        const cutTxt = (item.cuts.length ? '减费 ' + item.cuts.map(i => '+' + i).join(' ') : '无减费') + (item.cdcuts.length ? ' · 减CD ' + item.cdcuts.map(i => '+' + i).join(' ') : '');
        const my = lvOf(item.key);
        return `<tr class="${first ? 'role-first' : ''}">
          <td><div class="owho">${who(item)}<div><b>${esc(item.role)}</b> · ${esc(item.skin)}<small class="muted">${esc(item.dmg)}·${esc(item.pos)}${item.brief ? ' · ' + esc(item.brief) : ''} · <a href="https://www.gamekee.com/zsca2/${item.cid}?tab=fzpc&style=style${item.idx}" target="_blank" rel="noopener">评测</a></small></div></div></td>
          <td class="otier"><b>${esc(item.tier || '–')}</b> <i>${[item.pve, item.boss, item.brawl, item.pvp].map(v => esc(v || '–')).join(' · ')}</i></td>
          <td><span class="otag ${tagCls(item)}">${esc(item.tag || '–')}</span></td>
          <td class="oinv">${esc(item.inv || '–')}<br><small class="muted">${cutTxt}</small></td>
          <td>${lvGrid(item)}</td>
          <td class="omy ${my < 0 ? 'none' : my >= target(item) ? 'ok' : 'low'}">${lvText(my)}</td></tr>`;
      });
      el.innerHTML = `${changesCard()}${stats()}
        <div class="toolbar">
          <input type="search" id="oQ" placeholder="搜索角色或服装" value="${esc(filter.q)}">
          <div class="seg" id="oEls">${['火', '水', '风', '光', '暗'].map(e => `<button data-oel="${e}" class="${filter.els.has(e) ? 'on' : ''}">${e}</button>`).join('')}</div>
          <select id="oTag">${[['', '全部标签'], ['5', '必抽'], ['4', '建议抽'], ['3', '可抽 / 开图鉴'], ['2', '看需求'], ['1', '慎抽 / PVP'], ['0', '不抽'], ['free', '免费']].map(([v, t]) => `<option value="${v}"${filter.tag === v ? ' selected' : ''}>${t}</option>`).join('')}</select>
          <select id="oOwn">${[['', '全部'], ['own', '已拥有'], ['not', '未拥有'], ['gap', '低于目标线']].map(([v, t]) => `<option value="${v}"${filter.own === v ? ' selected' : ''}>${t}</option>`).join('')}</select>
          ${modeSeg()}
        </div>
        <p class="muted osmall">每格是该等级的 SP 消耗，<span class="oc">绿色</span>=比上一级减费，第二行是 CD，「潜」=满破满潜。金色下划线=当前档位的目标等级，蓝底=游戏里的当前等级。等级只读，来自游戏快照${capturedAt ? `（${new Date(capturedAt).toLocaleString('zh-CN', { hour12: false })}）` : ''}。</p>
        <div class="otable"><table>
          <thead><tr><th>角色 / 服装</th><th>梯度 <i>综合·推图·BOSS·末日·PVP</i></th><th>抽取</th><th>投入建议</th><th>强化节点（SP / CD）</th><th>当前</th></tr></thead>
          <tbody>${rows.join('') || '<tr><td colspan="6" class="muted">没有符合筛选的服装</td></tr>'}</tbody>
        </table></div>
        ${extra.length ? `<details class="more"><summary>已拥有但 wiki 未收录的服装 ${extra.length} 套（多为低星或新服装）</summary><p class="muted osmall">${extra.map(row => `${esc(row.who)}·${esc(row.name)} +${row.level}`).join('、')}</p></details>` : ''}`;
    }

    function itemHtml(item, tgt) {
      const my = lvOf(item.key), need = tgt - my, next = item.cuts.find(i => i > my);
      return `<div class="oitem"><div class="otop"><span class="owho">${who(item)}<span><b>${esc(item.role)}</b> · ${esc(item.skin)}</span></span><span class="oneed">${lvText(my)} → +${tgt}（${need} 件）</span></div>
        <small class="muted">${esc(item.tag)} · ${esc(item.tier || '–')} · ${esc(item.inv)}</small>${next ? `<small class="muted">下一个减费节点：+${next}（SP ${item.sp[next - 1]}→${item.sp[next]}）</small>` : ''}</div>`;
    }
    function renderPlan(el) {
      const sorted = [...items].sort((a, b) => b.score - a.score);
      const free = sorted.filter(item => item.free && lvOf(item.key) < 5);
      const p1 = sorted.filter(item => !item.free && item.tw >= 5 && lvOf(item.key) < target(item));
      const p2 = sorted.filter(item => !item.free && item.tw === 4 && lvOf(item.key) < target(item));
      const p3 = sorted.filter(item => !item.free && item.tw === 3 && lvOf(item.key) < Math.max(0, target(item)));
      const total = list => list.reduce((sum, item) => sum + target(item) - lvOf(item.key), 0);
      const card = (title, sub, list, fn) => `<section class="ocard"><h3>${title}<small class="muted">${sub}</small></h3>${list.length ? `<div class="oitems">${list.map(fn).join('')}</div>` : '<p class="muted">这一档已经清空了</p>'}</section>`;
      const exportText = items.filter(item => lvOf(item.key) >= 0).map(item => `${item.role} ${item.skin} +${lvOf(item.key)}`).join('\n');
      el.innerHTML = `${changesCard()}${stats()}
        <div class="toolbar">${modeSeg()}<span class="muted">优先级 = 抽取标签 × 梯度，同分时辅助优先（辅助在魔兽 / 会战跨队通用）。</span><span class="grow"></span><button class="sm" data-oact="copy">复制练度文本</button></div>
        ${card('第一优先 · 必抽', `共差 ${total(p1)} 件`, p1, item => itemHtml(item, target(item)))}
        ${card('第二优先 · 建议抽', `共差 ${total(p2)} 件`, p2, item => itemHtml(item, target(item)))}
        ${card('有余力 · 可抽 / 开图鉴', `共差 ${total(p3)} 件`, p3, item => itemHtml(item, target(item)))}
        ${card('免费送的，记得领满', `${free.length} 件未到 +5`, free, item => itemHtml(item, 5))}
        <textarea id="oExport" readonly hidden>${esc(exportText)}</textarea>`;
    }

    // 事件：rerender 由页面传入，按当前标签重画
    function bind(container, rerender) {
      container.addEventListener('click', event => {
        const el = event.target.closest('[data-oel],[data-omode],[data-oact]');
        if (!el) return;
        if (el.dataset.oel) { const v = el.dataset.oel; filter.els.has(v) ? filter.els.delete(v) : filter.els.add(v); }
        if (el.dataset.omode) { store.mode = el.dataset.omode; save(); }
        if (el.dataset.oact === 'clear') { store.changes = []; save(); }
        if (el.dataset.oact === 'copy') {
          const text = container.querySelector('#oExport')?.value ?? '';
          navigator.clipboard?.writeText(text).then(() => { el.textContent = '已复制'; }).catch(() => { el.textContent = '复制失败'; });
          return;
        }
        rerender();
      });
      let timer;
      container.addEventListener('input', event => {
        const id = event.target.id;
        if (id === 'oTag') filter.tag = event.target.value;
        else if (id === 'oOwn') filter.own = event.target.value;
        else if (id === 'oQ') {
          filter.q = event.target.value;
          clearTimeout(timer);
          timer = setTimeout(() => { rerender(); const input = container.querySelector('#oQ'); if (input) { input.focus(); input.setSelectionRange(input.value.length, input.value.length); } }, 200);
          return;
        } else return;
        rerender();
      });
    }

    const gapCount = () => items.filter(item => !item.free && item.tw >= 4 && lvOf(item.key) < target(item)).length;
    return { update, renderTable, renderPlan, bind, gapCount };
  }

  // ---------- C 服装判定（装备分析主C适配 / 末日之书 4C 与 9 辅 / 配队按轴配装 / 欲望之塔辅助抗性共用） ----------
  // wiki 的「定位」（row[3]）是按角色整体标的：同一角色每套服装都一样（黛安娜三套都写「输出」、黎维塔三套都写「生命c」）。
  // 终端「服装预设」页（ui/view-outfits.js）可以逐套改，改过的记在 app-state 的 costumeC（wiki 服装 code → true / false），
  // 页面启动时 setCOverrides 写进来；没改过的照旧跟 wiki：输出 / 生命c 算 C，辅助不算。
  let cOverrides = {};
  const codeOf = row => `${row[15]}-${row[16]}`;
  const cDefault = row => row?.[3] === '输出' || row?.[3] === '生命c';
  const hasCOverride = (row, overrides = cOverrides) => !!row && typeof overrides?.[codeOf(row)] === 'boolean';
  function isC(row, overrides = cOverrides) {
    if (!row) return false;
    return hasCOverride(row, overrides) ? overrides[codeOf(row)] : cDefault(row);
  }
  // C 服装的种类：wiki 写「生命c」的仍是生命 c，其余（含 wiki 写「辅助」、被改成 C 的）按输出算
  const cKind = row => row?.[3] === '生命c' ? '生命c' : '输出';
  // 这套服装按什么定位用：输出 / 生命c / 辅助
  const cLabel = (row, overrides = cOverrides) => isC(row, overrides) ? cKind(row) : '辅助';
  // 按 wiki「定位简述」猜：true = 像 C（写了 c / 输出），false = 像辅助（辅 / 坦克 / 回血 / 奶 / 拐，自拐不算），null = 看不出或两样都写了
  function cHint(row) {
    const brief = String(row?.[12] ?? '');
    const c = /c|输出/i.test(brief), support = /辅|坦克|回血|奶|(?:^|[^自])拐/.test(brief);
    return c && !support ? true : support && !c ? false : null;
  }
  function setCOverrides(map) {
    cOverrides = {};
    for (const [code, value] of Object.entries(map ?? {})) if (typeof value === 'boolean') cOverrides[code] = value;
  }
  const getCOverrides = () => ({ ...cOverrides });

  const api = { create, matchSnapshot, items, isC, cKind, cLabel, cDefault, cHint, hasCOverride, setCOverrides, getCOverrides };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Outfit = api;
})(globalThis);
