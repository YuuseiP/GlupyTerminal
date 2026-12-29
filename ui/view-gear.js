// 「装备分析」页：专武词条 / 主C适配 / 魔兽双抗 / 全部装备 / 装备制作（自定义制作 + 按缺口规划）
// 处理队列在「养成」页，末日之书穿戴与阵容在「末日之书」页。
(function () {
  'use strict';
  const h = App.h;
  const { esc, big } = h;
  const AI = globalThis.BD2GearAI;
  const Craft = globalThis.BD2Craft;
  const TABS = [['excl', '专武词条'], ['carry', '主C适配'], ['monster', '魔兽双抗'], ['all', '全部装备'], ['craft', '装备制作']];
  const KEEP_OPTS = [[-1, '全部保留（不分解）'], [1, '高级及以上'], [2, '顶级及以上'], [3, '仅保留传说']];
  const BATCH_PRESETS = [[0, '不限'], [1, '1'], [5, '5'], [10, '10'], [20, '20']];
  const REFINE_MIN = 16, REFINE_MAX = 24, REFINE_CLICKS_SLIDER_MAX = 50000, REFINE_CLICKS_STEP = 100;
  const QCLS = ['', 'info', 'accent', 'warn'];
  const GRADE_FILTERS = [[0, '全部品阶'], [4, 'UR'], [3, 'SR'], [2, 'R'], [1, 'N']];
  const MAX_PICKER_ROWS = 120;

  const ui = {
    excl: 'mismatch', exclDefault: false, q: '', slot: -1, verdict: '',
    basis: 'mean', fillGrade: 3,
    craftQ: '', craftGrade: 0, craftSlot: -1,
  };

  function craftCfg() {
    const c = (App.store.customCraft ??= { mode: 'custom', keepQuality: -1, batchSize: 0, keepUpgrade: false, keepRefineTo: 0, keepRefineMaxClicks: 0, items: [] });
    if (c.mode !== 'custom' && c.mode !== 'plan') c.mode = 'custom';
    const q = Number(c.keepQuality);
    c.keepQuality = Number.isFinite(q) && q >= 0 ? Math.min(3, Math.floor(q)) : -1;
    c.batchSize = Math.max(0, Math.floor(Number(c.batchSize) || 0));
    const refRaw = Math.floor(Number(c.keepRefineTo) || 0);
    c.keepRefineTo = refRaw > 0 ? Math.min(REFINE_MAX, Math.max(REFINE_MIN, refRaw)) : 0;
    c.keepUpgrade = !!c.keepUpgrade || c.keepRefineTo > 0;
    c.keepRefineMaxClicks = Math.max(0, Math.floor(Number(c.keepRefineMaxClicks) || 0));
    if (!Array.isArray(c.items)) c.items = [];
    return c;
  }

  function refineOdds(target) {
    const Budget = globalThis.BD2Budget;
    const snap = App.snapshot;
    if (!Budget?.buildEconomy || !Budget?.refineBudget || !snap || !(target >= REFINE_MIN)) return null;
    if (App._craftEcoFor !== snap) { App._craftEcoFor = snap; App._craftEco = Budget.buildEconomy(snap); }
    const eco = App._craftEco;
    const sample = (snap.gear ?? []).find(g => g && g.Grade === 4 && !g.IsMonsterHunt)
      ?? (snap.gear ?? []).find(g => g && !g.IsMonsterHunt);
    if (!sample) return null;
    const r = Budget.refineBudget(eco, sample, 0, target);
    if (!r || !(r.prob > 0)) return null;
    return {
      prob: r.prob,
      mean: Math.max(1, Math.round(1 / r.prob)),
      p90: Math.max(1, Math.ceil(Math.log(0.1) / Math.log(1 - r.prob))),
    };
  }

  function keepLabel(q) {
    const hit = KEEP_OPTS.find(([v]) => v === q);
    return hit ? hit[1] : '全部保留（不分解）';
  }

  function dismantleMeta() {
    return Craft.dismantleLevelsFor ? Craft.dismantleLevelsFor(App.analysis?.tier) : null;
  }

  function dismantleBrief(meta) {
    if (!meta?.levels) return '';
    const parts = [4, 3, 2, 1].filter(g => meta.levels[String(g)] != null).map(g => `${Craft.GRADE[g]} +${meta.levels[String(g)]}`);
    return parts.length ? `${meta.label}：${parts.join(' / ')}` : '';
  }

  function craftGapPlan(a) {
    const key = `${ui.basis}|${ui.fillGrade}`;
    if (App._craftFor !== a || App._craftKey !== key) {
      App._craftFor = a; App._craftKey = key;
      App._craft = Craft.plan(App.snapshot, a.doom, { basis: ui.basis, fillGrade: ui.fillGrade });
    }
    return App._craft;
  }

  function craftCustomPlan() {
    const cfg = craftCfg();
    return Craft.customPlan(App.snapshot, cfg);
  }

  function craftTabCount(a) {
    const cfg = craftCfg();
    if (cfg.mode === 'plan') {
      try { const p = craftGapPlan(a); return p.totals.crafts ? big(p.totals.crafts) : 0; } catch { return 0; }
    }
    return cfg.items.length;
  }

  function tabs(active, a) {
    const count = { excl: a.counts.mismatch, carry: a.carry.length, monster: a.monster.length, all: a.counts.gear, craft: craftTabCount(a) };
    return `<nav class="subtabs">${TABS.map(([key, label]) => `<a role="tab" tabindex="0" href="#gear/${key}" class="${key === active ? 'on' : ''}">${label}<span class="count">${count[key] || ''}</span></a>`).join('')}</nav>`;
  }

  const sec = (title, hint, body, { tools = '', flush = false } = {}) => `<section class="sec"><div class="sec-head"><h2>${title}</h2>${hint ? `<span class="sec-hint">${hint}</span>` : ''}${tools ? `<span class="sec-tools">${tools}</span>` : ''}</div><div class="sec-body${flush ? ' flush' : ''}">${body}</div></section>`;
  const fold = (title, body) => `<details class="sec sec-fold"><summary>${title}</summary><div class="gear-scroll">${body}</div></details>`;
  const table = (head, rows) => `<div class="gear-scroll"><table class="t"><thead><tr>${head}</tr></thead><tbody>${rows}</tbody></table></div>`;
  const empty = (title, text) => `<div><div class="empty"><b>${title}</b>${text}</div></div>`;
  const fig = (label, value, unit = '', cls = '', note = '') => `<div class="fig ${cls}"><span>${label}</span><b>${value}${unit ? `<small>${unit}</small>` : ''}</b>${note ? `<small class="fig-note">${note}</small>` : ''}</div>`;
  const foot = (summary, body) => `<footer class="page-foot"><details><summary>${summary}</summary><div class="foot-body">${body}</div></details></footer>`;
  const count = n => `<span class="gear-count">${n} 件</span>`;
  const n = v => Number.isFinite(v) ? big(v) : '—';
  const pct = p => `${p >= .1 ? Math.round(p * 100) : +(p * 100).toFixed(p >= .01 ? 1 : 2)}%`;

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

  // ---------- 装备制作（#gear/craft）：自定义制作 + 按缺口规划（原末日之书 → 锻造清单） ----------
  let cstat = null, cstatLoading = false, cstatAt = 0;
  async function loadCraftStatus() {
    if (cstatLoading) return false;
    cstatLoading = true;
    cstatAt = Date.now();
    let next = cstat;
    try {
      const r = await fetch(`/captures/account/craft-status.json?at=${Date.now()}`, { cache: 'no-store' });
      next = r.ok ? await r.json() : null;
    } catch { cstatLoading = false; return false; }
    cstatLoading = false;
    const changed = JSON.stringify(next) !== JSON.stringify(cstat);
    cstat = next;
    return changed;
  }
  App.watch(['craft-status.json'], async () => {
    if (App.view === 'gear' && App.param === 'craft' && await loadCraftStatus()) App.softRender('gear');
  });
  setInterval(() => {
    if (App.view === 'gear' && App.param === 'craft') loadCraftStatus().then(x => { if (x) App.softRender('gear'); });
  }, 5000);

  const recipeIcon = r => {
    const rec = r.recipe ?? r;
    const w = (r.items?.[0]) ?? (r.unknownItems?.[0]) ?? (rec.rewards ?? []).slice().sort((x, y) => x.quality - y.quality)[0];
    return w ? h.gi({ Id: w.refId ?? w.Id, name: w.name, Grade: w.grade ?? r.grade ?? rec.grade, QualityType: Math.max(0, w.quality ?? 0), PrivateUniqueCharId: w.exclusive ?? 0 }, 'sm', { click: false }) : '';
  };

  let ownedSnap = null, ownedIdx = null;
  function getOwnedIndex() {
    if (ownedSnap !== App.snapshot) {
      ownedSnap = App.snapshot;
      ownedIdx = Craft.ownedIndex(App.snapshot);
    }
    return ownedIdx;
  }

  function ownedCell(recipe, keepQuality = -1) {
    const own = Craft.recipeOwned(getOwnedIndex(), recipe);
    const head = own.total > 0
      ? `<span class="gear-owned-head"><b>共 ${own.total} 件</b>${own.worn > 0 ? `<small>穿戴 ${own.worn}</small>` : ''}</span>`
      : '<span class="gear-owned-head zero">未持有</span>';
    const badges = own.byQuality.map(b => {
      const qName = Craft.QUALITY[b.quality] ?? '?';
      const short = qName[0] ?? '?';
      const cls = ['gear-own', QCLS[b.quality] ?? '', b.count > 0 ? '' : 'zero', keepQuality >= 0 && b.quality >= keepQuality && b.count > 0 ? 'hit' : ''].filter(Boolean).join(' ');
      const tip = `${qName}：${b.count} 件${b.worn > 0 ? `（其中 ${b.worn} 件穿戴中）` : ''}`;
      return `<span class="${cls}" title="${esc(tip)}">${esc(short)} ${b.count}</span>`;
    }).join('');
    return `<td class="gear-owned">${head}<div class="gear-owned-list">${badges}</div></td>`;
  }

  const matRow = (m, hasAlchemy, showSplit = false) => {
    const al = m.alchemy;
    const alText = !m.short ? '<span class="faint">—</span>' : !hasAlchemy ? '<small class="faint">旧快照没有炼金表</small>' : !al?.possible ? '<small class="faint">没有炼金配方</small>'
      : al.made ? `<span class="tag good">${big(al.made)}</span><br><small>${al.steps.map(s => `${esc(s.result)} 炼 ${big(s.runs)} 次（${s.costs.map(c => `${esc(c.name)}×${big(c.Count)}`).join('、')}）`).join('<br>')}</small>` : '<small class="faint">原料也不够</small>';
    return `<tr><td><b>${esc(m.name)}</b></td>
      <td class="num">${big(m.need)}${showSplit ? `<br><small class="faint">珍藏集 ${big(m.collect)} · 末日 ${big(m.doom)}</small>` : ''}</td>
      <td class="num">${big(m.have)}</td>
      <td class="num">${m.short ? `<span class="tag warn">缺 ${big(m.short)}</span>` : '<span class="tag good">够</span>'}</td>
      <td>${alText}</td>
      <td class="num">${m.deficit ? `<span class="tag bad">${big(m.deficit)}</span>` : m.short ? '<span class="tag good">补得上</span>' : '<span class="faint">0</span>'}</td></tr>`;
  };

  function matFigOf(t) {
    if (t.short > 0) return fig('材料', `${t.short} 种不够`, '', 'bad', `现成够 ${Math.floor(t.directCoverage * 100)}%，炼金后够 ${Math.floor(t.coverage * 100)}%`);
    if (t.directShort > 0) return fig('材料', '需炼金补足', '', 'warn', `现成够 ${Math.floor(t.directCoverage * 100)}%，炼金后够 100%（${t.needAlchemy} 种）`);
    return fig('材料', '够', '', 'good', '背包现成够 100%');
  }

  function craftStatusSec() {
    const s = cstat;
    if (!s || s.kind !== 'craft-status') return '';
    if (s.mode === 'codex') return sec('F10 制作进度', '', '<p class="gear-state">游戏里现在是<a href="#collection/craft">补装备图鉴</a>的计划；在这里同步会换成当前制作计划。</p>');
    const items = Array.isArray(s.items) ? s.items : [];
    const log = Array.isArray(s.log) ? s.log.slice(-10).reverse() : [];
    const state = s.running ? '<span class="tag info">进行中</span>' : `<span class="tag ${s.level === 2 ? 'bad' : s.level === 1 ? 'warn' : ''}">${esc(s.message || '未在制作')}</span>`;
    const msg = s.running && s.message ? ` <small class="${s.level === 2 ? 'gear-bad' : 'faint'}">${esc(s.message)}</small>` : '';
    const cp = App.store.craftPushed;
    const stale = s.planCreatedAt && cp && s.planCreatedAt !== cp
      ? `<div class="alert warn"><b>计划已过期</b><span>游戏里助手用的是旧计划（同步于 ${h.when(s.planCreatedAt)}），重新同步后它下次开始时按新计划从头算。</span></div>` : '';
    const sq = Number(s.keepQuality);
    const sKeep = Number.isFinite(sq) && sq >= 0 ? sq : -1;
    const sBatch = Math.max(0, Number(s.batchSize) || 0);
    const sRef = Math.min(REFINE_MAX, Math.max(0, Number(s.keepRefineTo) || 0));
    const sUp = !!s.keepUpgrade || sRef > 0;
    const sMaxC = Math.max(0, Number(s.keepRefineMaxClicks) || 0);
    const sLevels = sKeep >= 0 && s.dismantleLevels && typeof s.dismantleLevels === 'object'
      ? [4, 3, 2, 1].filter(g => s.dismantleLevels[String(g)] != null).map(g => `${Craft.GRADE[g]} +${s.dismantleLevels[String(g)]}`).join(' / ')
      : '';
    const keepProc = sUp ? (sRef > 0 ? `强化满 + 精炼到 ${sRef} 分${sMaxC > 0 ? `，单件上限 ${big(sMaxC)} 次` : ''}` : '强化满') : '不强化';
    const ruleLine = `<p class="gear-state"><small class="faint">保留门槛：${esc(keepLabel(sKeep))}${sLevels ? ` · ${esc(s.dismantleTier ? `${s.dismantleTier}：` : '')}${esc(sLevels)} 先强化再分解` : ''} · 保留装备：${esc(keepProc)} · 单次个数：${sBatch > 0 ? `${sBatch} 个一批` : '不限'}</small></p>`;
    return `${stale}${sec('F10 制作进度', `助手更新于 ${h.when(s.at)}`, `<p class="gear-state">${state}${msg}</p>${ruleLine}
      ${items.length ? `<table class="t"><thead><tr><th>配方</th><th class="num">${sKeep >= 0 ? '已达标 / 目标（已搓）' : '已做 / 计划'}</th></tr></thead><tbody>${items.map(i => `<tr><td><b>${esc(i.name ?? i.recipeId)}</b>${i.note ? `<br><small class="faint">${esc(i.note)}</small>` : ''}</td><td class="num">${sKeep >= 0 ? `${esc(i.kept ?? 0)} / ${esc(i.want ?? 0)}<br><small class="faint">已搓 ${esc(i.made ?? 0)} 次</small>` : `${esc(i.made ?? 0)} / ${esc(i.want ?? 0)}`}</td></tr>`).join('')}</tbody></table>` : ''}
      ${log.length ? `<details class="gear-log" open><summary>最近日志（${log.length} 行）</summary><ul class="side-list">${log.map(l => `<li>${esc(typeof l === 'string' ? l : JSON.stringify(l))}</li>`).join('')}</ul></details>` : ''}`)}`;
  }

  // 悬浮装备详情窗（仅悬停在装备图标上时出现在鼠标右侧，移开立即消失）
  let tipEl = null, tipRecipeId = 0;

  function ensureTipEl() {
    if (tipEl && document.body.contains(tipEl)) return tipEl;
    tipEl = document.createElement('div');
    tipEl.id = 'gearRecipeTip';
    tipEl.className = 'gear-tip';
    tipEl.hidden = true;
    document.body.append(tipEl);
    return tipEl;
  }

  function hideTip() {
    tipRecipeId = 0;
    if (tipEl) tipEl.hidden = true;
  }

  function formatOptLine(o) {
    if (!o || o.Id == null) return '';
    if (h.optValue) return h.optValue(o);
    const name = AI.optName(o.Id);
    const val = Number.isFinite(o.value) ? +o.value.toFixed(2) : '—';
    return `${name} +${val}${o.percent && !/%$/.test(name) ? '%' : ''}`;
  }

  function buildRecipeDetailHtml(recipe, cfg) {
    const snap = App.snapshot;
    const rewardIds = new Set((recipe.rewards ?? []).map(w => w.Id));
    const ownedList = (snap?.gear ?? [])
      .filter(g => g && rewardIds.has(g.Id))
      .sort((x, y) => (y.QualityType ?? 0) - (x.QualityType ?? 0) || (y.Level ?? 0) - (x.Level ?? 0) || (y.owner ? 1 : 0) - (x.owner ? 1 : 0));
    const catList = (snap?.catalog ?? []).filter(c => c && (c.recipeId === recipe.id || rewardIds.has(c.Id)));
    const catRef = catList.slice().sort((x, y) => (y.QualityType ?? 0) - (x.QualityType ?? 0))[0] ?? null;
    const sampleItem = ownedList[0] ?? null;

    // catalog[].main 为二维数组（每槽位一个候选数组），gear[].main 为一维对象数组
    let mainSlots = [];
    let mainSrc = '';
    if (Array.isArray(catRef?.main) && catRef.main.length) {
      mainSlots = catRef.main.map(slot => (Array.isArray(slot) ? slot : [slot]).map(formatOptLine).filter(Boolean).join(' / ')).filter(Boolean);
      mainSrc = `目录（${Craft.QUALITY[catRef.QualityType] ?? ''}满级参考）`;
    } else if (Array.isArray(sampleItem?.main) && sampleItem.main.length) {
      mainSlots = sampleItem.main.map(formatOptLine).filter(Boolean);
      mainSrc = `背包已有（${Craft.QUALITY[sampleItem.QualityType] ?? ''} +${sampleItem.Level ?? 0}）`;
    }

    const eqCol = snap?.collection?.loaded ? (snap.collection.categories ?? []).find(c => c.key === 'equipment') : null;
    const missingSet = new Set((eqCol?.missing ?? []).map(m => m.refId));
    const isKeep = cfg.keepQuality >= 0;
    const sortedRewards = (recipe.rewards ?? []).slice().sort((x, y) => x.quality - y.quality);

    const needMap = new Map();
    for (const c of recipe.costs ?? []) {
      const k = `${c.Type}:${c.Id}`;
      needMap.set(k, { Type: c.Type, Id: c.Id, name: c.name, need: c.Count, collect: 0, doom: 0 });
    }
    const mats = Craft.compareMaterials ? Craft.compareMaterials(snap, needMap) : [];
    const maxDirect = mats.length ? Math.min(...mats.map(m => m.need > 0 ? Math.floor(m.have / m.need) : Infinity)) : 0;
    const talent = snap?.crafting?.talent ?? null;
    const potionEach = talent?.catalyst?.[recipe.talentLevel - 1] ?? 0;
    const inQueue = cfg.items.find(it => Number(it.recipeId) === recipe.id);

    const headBlock = `<div class="gear-detail-head">
      ${recipeIcon(recipe)}
      <div class="gear-detail-title">
        <b>${esc(recipe.name)}</b>
        <small>${esc(Craft.GRADE[recipe.grade] ?? '?')} · ${esc(Craft.SLOT[recipe.slot] ?? '?')}${recipe.talentLevel ? ` · 锻造天赋 ${recipe.talentLevel}` : ''} · 配方 #${recipe.id}</small>
      </div>
      ${inQueue ? `<span class="tag info">队列 ${inQueue.count}</span>` : ''}
    </div>`;

    const attrBlock = `<div class="gear-detail-block">
      <h4>基础属性${mainSrc ? `<small>${esc(mainSrc)}</small>` : ''}</h4>
      ${mainSlots.length
        ? `<div class="gear-detail-opts">${mainSlots.map((text, idx) => `<span class="tag">主${idx + 1}：${esc(text)}</span>`).join('')}</div>`
        : '<p class="gear-detail-empty">快照未记录该配方目录属性且背包暂未持有，锻造后即可查看完整词条。</p>'}
    </div>`;

    const rewardBlock = `<div class="gear-detail-block">
      <h4>产出品质 · 出率${eqCol ? '<small>含珍藏集收录</small>' : ''}</h4>
      <ul class="gear-detail-list">${sortedRewards.map(w => {
        const hit = !isKeep || (w.quality ?? -1) >= cfg.keepQuality;
        const colTag = eqCol ? (missingSet.has(w.Id) ? '<span class="tag warn">图鉴缺</span>' : '<span class="tag good">已收录</span>') : '';
        return `<li class="${hit ? '' : 'dim'}"><span><span class="tag ${QCLS[w.quality] ?? ''} gear-q">${esc(Craft.QUALITY[w.quality] ?? '?')}</span> ${esc(w.name)}</span><span class="gear-detail-right">${colTag}<b>${pct(w.prob)}</b></span></li>`;
      }).join('')}</ul>
    </div>`;

    const matBlock = `<div class="gear-detail-block">
      <h4>单次材料与库存<small>${Number.isFinite(maxDirect) ? `现成够做 ${big(maxDirect)} 次` : ''}${potionEach ? ` · 神药 ${potionEach}/次` : ''}</small></h4>
      <ul class="gear-detail-list">${mats.map(m => {
        const ok = m.have >= m.need;
        const status = ok ? `<span class="gear-good">${big(m.have)}</span>`
          : m.alchemy?.made >= m.short ? `<span class="tag warn">需炼金</span> <small class="faint">${big(m.have)}</small>`
          : `<span class="gear-bad">缺 ${big(m.short)}</span>`;
        return `<li><span>${esc(m.name)} <small class="faint">×${big(m.need)}</small></span><span class="gear-detail-right">${status}</span></li>`;
      }).join('')}</ul>
    </div>`;

    const ownedItemRow = g => {
      const owner = h.owner(g);
      const qName = Craft.QUALITY[g.QualityType] ?? '?';
      const rank = globalThis.BD2Gear?.rankText?.(g.rank) ?? '';
      return `<li class="gear-detail-item" data-item="${esc(g.instance)}" title="点击打开完整装备详情">
        <span><span class="tag ${QCLS[g.QualityType] ?? ''} gear-q">${esc(qName)}</span> <b>+${g.Level ?? 0}</b>${rank && rank !== '—' ? ` <small class="faint">${esc(rank)}</small>` : ''}${g.LockFlag ? ' <small class="faint">锁</small>' : ''}</span>
        <span class="gear-detail-right">${owner ? `<small>${esc(owner)}</small>` : '<small class="faint">未穿戴</small>'}</span>
      </li>`;
    };
    const ownedBlock = `<div class="gear-detail-block">
      <h4>背包已有 ${ownedList.length} 件<small>${ownedList.length ? '点单件看词条' : ''}</small></h4>
      ${ownedList.length
        ? `<ul class="gear-detail-list">${ownedList.slice(0, 6).map(ownedItemRow).join('')}</ul>${ownedList.length > 6 ? `<details class="gear-detail-more"><summary>展开其余 ${ownedList.length - 6} 件</summary><ul class="gear-detail-list">${ownedList.slice(6).map(ownedItemRow).join('')}</ul></details>` : ''}`
        : '<p class="gear-detail-empty">当前背包没有这件装备。</p>'}
    </div>`;

    return `<div class="gear-detail-body">${headBlock}${attrBlock}${rewardBlock}${matBlock}${ownedBlock}</div>`;
  }

  function showRecipeTip(id, clientX, clientY) {
    if (!App.snapshot || !Craft?.recipesOf) return;
    const all = Craft.recipesOf(App.snapshot).recipes;
    const recipe = all.find(r => r.id === id);
    if (!recipe) return;
    const el = ensureTipEl();
    if (tipRecipeId !== id || el.hidden) {
      tipRecipeId = id;
      el.innerHTML = buildRecipeDetailHtml(recipe, craftCfg());
      el.hidden = false;
    }
    const gap = 16, pad = 12;
    const rect = el.getBoundingClientRect();
    const vw = window.innerWidth, vh = window.innerHeight;
    let left = clientX + gap;
    if (left + rect.width > vw - pad) left = Math.max(pad, clientX - rect.width - gap);
    let top = clientY - 24;
    if (top + rect.height > vh - pad) top = Math.max(pad, vh - rect.height - pad);
    if (top < pad) top = pad;
    el.style.left = `${Math.round(left)}px`;
    el.style.top = `${Math.round(top)}px`;
  }

  function ruleCard(cfg) {
    const seg = (act, cur, list) => `<span class="gear-seg">${list.map(([v, label]) => `<button class="btn sm" data-act="${act}" data-v="${v}" aria-pressed="${String(cur) === String(v)}">${label}</button>`).join('')}</span>`;
    const dMeta = cfg.keepQuality >= 0 ? dismantleMeta() : null;
    const dBrief = dismantleBrief(dMeta);
    const keepNote = cfg.keepQuality >= 0
      ? `<p class="gear-rule-note">每批做完将低于「<b>${esc(Craft.QUALITY[cfg.keepQuality] ?? '?')}</b>」品质的新搓装备${dBrief ? `按当前档位（${esc(dBrief)}）先强化再分解` : '自动分解'}，达标件数到位或超过即停。专武、上锁和旧装备绝不分解。</p>`
      : `<p class="gear-rule-note">保留全部新搓装备，做够指定件数即停。</p>`;
    const extra = cfg.mode === 'plan'
      ? `<div class="frow"><div class="f-label">次数按</div><div class="f-ctl">${seg('craft-basis', ui.basis, Object.entries(Craft.BASIS))}</div></div>
         <div class="frow"><div class="f-label">末日空格补位用</div><div class="f-ctl">${seg('craft-fill', ui.fillGrade, [[3, 'SR'], [4, 'UR']])}</div></div>`
      : '';
    const refineOn = cfg.keepUpgrade && cfg.keepRefineTo > 0;
    const odds = refineOn ? refineOdds(cfg.keepRefineTo) : null;
    const hitChance = odds && cfg.keepRefineMaxClicks > 0 ? (1 - Math.pow(1 - odds.prob, cfg.keepRefineMaxClicks)) : null;
    const refineRows = cfg.keepUpgrade ? `
      <div class="frow"><div class="f-label">保留装备精炼</div><div class="f-ctl">
        ${seg('craft-keep-ref-on', refineOn ? 1 : 0, [[0, '不精炼'], [1, '自动精炼']])}
        ${refineOn ? `<div class="gear-slider-row">
          <input type="range" id="craftKeepRefineSlider" min="${REFINE_MIN}" max="${REFINE_MAX}" step="1" value="${cfg.keepRefineTo}" aria-label="精炼目标分滑块">
          <input type="number" id="craftKeepRefineInput" min="${REFINE_MIN}" max="${REFINE_MAX}" step="1" value="${cfg.keepRefineTo}" aria-label="精炼目标分">
          <span class="unit">分</span>
        </div>
        <p class="gear-rule-note" id="craftKeepRefineNote">${odds ? `目标 ${cfg.keepRefineTo} 分：单次 ${(odds.prob * 100).toFixed(odds.prob >= 0.001 ? 2 : 4)}%，期望约 ${big(odds.mean)} 次，九成把握 ${big(odds.p90)} 次。` : `强化满后自动精炼到 ${cfg.keepRefineTo} 分（范围 ${REFINE_MIN}–${REFINE_MAX}）。`}</p>` : '<p class="gear-rule-note">保留装备只强化满，不自动精炼。</p>'}
      </div></div>
      ${refineOn ? `<div class="frow"><div class="f-label">单件精炼次数上限</div><div class="f-ctl">
        <div class="gear-slider-row">
          <input type="range" id="craftKeepRefineMaxSlider" min="0" max="${REFINE_CLICKS_SLIDER_MAX}" step="${REFINE_CLICKS_STEP}" value="${Math.min(REFINE_CLICKS_SLIDER_MAX, cfg.keepRefineMaxClicks)}" aria-label="单件精炼次数上限滑块">
          <input type="number" id="craftKeepRefineMaxInput" min="0" step="100" value="${cfg.keepRefineMaxClicks}" aria-label="单件精炼次数上限">
          <span class="unit">次</span>
        </div>
        <p class="gear-rule-note" id="craftKeepRefineMaxNote">${cfg.keepRefineMaxClicks > 0 ? `单件最多精炼 ${big(cfg.keepRefineMaxClicks)} 次，未达标就停在当前最高分继续做下一件${hitChance != null ? `（达标把握约 ${Math.min(99.9, +(hitChance * 100).toFixed(1))}%）` : ''}。` : '0 = 不限次数，精炼到目标分或材料用完为止；滑条 0–5 万次（步长 100），输入框可填更大值。'}</p>
      </div></div>` : ''}` : '';
    const keepUpNote = !cfg.keepUpgrade
      ? '保留下来的新装备保持 +0，不强化也不精炼。'
      : '保留下来的新装备自动强化满；金币或强化粉不够会停下。';
    return `<div class="fgroup"><header><h3>制作规则</h3><small>两种模式共用</small></header>
      <div class="frow"><div class="f-label">保留门槛</div><div class="f-ctl">${seg('craft-keep', cfg.keepQuality, KEEP_OPTS)}${keepNote}</div></div>
      <div class="frow"><div class="f-label">保留装备强化</div><div class="f-ctl">${seg('craft-keep-up', cfg.keepUpgrade ? 1 : 0, [[0, '不强化'], [1, '强化满']])}<p class="gear-rule-note">${keepUpNote}</p></div></div>
      ${refineRows}
      <div class="frow"><div class="f-label">单次制作个数</div><div class="f-ctl"><div class="gear-batch"><input type="number" id="craftBatchInput" min="0" step="1" value="${cfg.batchSize}" aria-label="单次制作个数">${seg('craft-batch', cfg.batchSize, BATCH_PRESETS)}</div><p class="gear-rule-note">0 = 不限（按锻造天赋单次上限和背包空格自动取小）。</p></div></div>
      ${extra}</div>`;
  }

  function modeBar(cfg) {
    return `<div class="gear-mode"><span class="gear-seg">
      <button class="btn sm" data-act="craft-mode" data-v="custom" aria-pressed="${cfg.mode === 'custom'}">自定义制作</button>
      <button class="btn sm" data-act="craft-mode" data-v="plan" aria-pressed="${cfg.mode === 'plan'}">按缺口规划（珍藏集 + 末日）</button>
    </span></div>`;
  }

  function craftCustom(a, cfg) {
    const p = craftCustomPlan();
    const t = p.totals;
    const isKeep = cfg.keepQuality >= 0;
    const pushed = App.store.craftMode === 'custom' ? App.store.craftPushed : '';
    const canPush = t.recipes > 0;
    const sub = pushed ? `已于 ${h.when(pushed)}同步；进游戏在 F10「养成」页确认制作。` : '自由挑选配方、设定达标件数与保留门槛；低于门槛的新搓装备每批自动分解，到位或超过即停。';
    const actions = `<button class="btn primary" data-act="craft-push" ${canPush ? '' : 'disabled title="队列里没有可制作的配方"'}>${pushed ? '重新同步给 F10 助手制作' : '同步给 F10 助手制作'}</button>`;
    const alerts = p.full ? '' : `<div class="alert warn"><b>配方没采全</b><span>当前快照（采集器 ${esc(p.generator || '旧版')}）只有部分配方；采集器 1.3.4 以上进游戏会自动补全全部配方。</span></div>`;
    const poor = t.potionHave != null && t.potion > t.potionHave;
    const answer = `<div class="answer">
      ${fig(isKeep ? '目标达标' : '计划制作', n(t.targetKept), '件', t.targetKept ? 'info' : '', `${t.recipes} 个有效配方`)}
      ${fig('预计制作', n(t.estCrafts), '次', t.estCrafts ? 'warn' : '', isKeep ? '按出率期望估算' : '与目标件数一致')}
      ${matFigOf(t)}
      ${t.potion ? fig('天赋神药', n(t.potion), '个', poor ? 'warn' : '', `现有 ${t.potionHave == null ? '—' : n(t.potionHave)}`) : ''}
      ${t.slots == null ? '' : fig('背包空格', n(t.slots), '格', t.slots < Math.max(1, cfg.batchSize || 1) ? 'warn' : '', isKeep ? '每批自动分解腾格' : '')}
    </div>`;

    const queueRows = p.rows.map(r => {
      const probText = !isKeep ? '<span class="faint">100%</span>'
        : r.impossible ? `<span class="tag bad">出不了${esc(Craft.QUALITY[cfg.keepQuality] ?? '')}</span>`
        : `<b>${pct(r.hitProb)}</b><br><small class="faint">约 ${n(r.estCrafts)} 次</small>`;
      const tags = [
        r.locked ? '<span class="tag warn">天赋不足</span>' : '',
        r.impossible ? '<span class="tag bad">跳过</span>' : '',
      ].filter(Boolean).join(' ');
      return `<tr data-recipe="${r.recipe.id}" class="gear-pick-row">
        <td><span class="who">${recipeIcon(r)}<span><b>${esc(r.name)}</b> ${tags}<br><small>${esc(Craft.GRADE[r.grade] ?? '?')} · ${esc(Craft.SLOT[r.slot] ?? '?')}${r.recipe.talentLevel ? ` · 锻造天赋 ${r.recipe.talentLevel}` : ''}</small></span></span></td>
        ${ownedCell(r.recipe, cfg.keepQuality)}
        <td class="num"><input type="number" class="gear-cnt-input" min="1" step="1" data-craft-count="${r.recipe.id}" value="${r.count}" aria-label="${esc(r.name)} 数量"></td>
        <td class="num">${probText}</td>
        <td><small>${r.costs.map(c => `${esc(c.name)}×${c.Count}`).join('、')}</small></td>
        <td class="num"><div class="gear-ops"><button class="btn sm ghost" data-act="craft-add" data-v="${r.recipe.id}" data-n="10">+10</button><button class="btn sm ghost" data-act="craft-del" data-v="${r.recipe.id}">移除</button></div></td>
      </tr>`;
    }).join('');

    const queueSec = sec('待制作队列', isKeep ? `已选 ${p.rows.length} 个配方；每批最多 ${cfg.batchSize > 0 ? `${cfg.batchSize} 个` : '天赋上限'}，达标即停` : `已选 ${p.rows.length} 个配方；全部保留，做够即停`,
      p.rows.length ? table(`<th>装备（配方）</th><th>已有库存</th><th class="num">${isKeep ? '目标达标件数' : '制作件数'}</th><th class="num">${isKeep ? '达标概率 / 预计' : '概率'}</th><th>单次材料</th><th class="num">操作</th>`, queueRows)
        : empty('队列还是空的。', '从下面的「挑选装备配方」里按品阶和部位挑选加入。'),
      { flush: true, tools: p.rows.length ? '<button class="btn sm ghost" data-act="craft-clear">清空队列</button>' : '' });

    const inQueue = new Map(cfg.items.map(it => [Number(it.recipeId), Number(it.count) || 0]));
    const q = ui.craftQ.trim().toLowerCase();
    let pool = p.allRecipes.slice();
    if (ui.craftGrade > 0) pool = pool.filter(r => r.grade === ui.craftGrade);
    if (ui.craftSlot >= 0) pool = pool.filter(r => r.slot === ui.craftSlot);
    if (q) pool = pool.filter(r => `${r.name}${Craft.GRADE[r.grade] ?? ''}${Craft.SLOT[r.slot] ?? ''}`.toLowerCase().includes(q));
    pool.sort((x, y) => y.grade - x.grade || x.slot - y.slot || x.sortOrder - y.sortOrder);
    const totalPool = pool.length;
    const shown = pool.slice(0, MAX_PICKER_ROWS);
    const rewardChips = r => {
      const sorted = r.rewards.slice().sort((x, y) => x.quality - y.quality);
      const hitSum = isKeep ? sorted.filter(w => (w.quality ?? -1) >= cfg.keepQuality).reduce((s, w) => s + w.prob, 0) : 1;
      const chips = sorted.map(w => `<span class="gear-chip${isKeep && (w.quality ?? -1) < cfg.keepQuality ? ' dim' : ''}" title="${esc(w.name)}"><span class="tag ${QCLS[w.quality] ?? ''} gear-q">${esc(Craft.QUALITY[w.quality] ?? '?')}</span>${pct(w.prob)}</span>`).join('');
      const summary = isKeep ? (hitSum > 0 ? `<small class="gear-prob-sum gear-good">达标率 ${pct(Math.min(1, hitSum))}</small>` : `<small class="gear-prob-sum gear-bad">最高${esc(Craft.QUALITY[sorted[sorted.length - 1]?.quality] ?? '?')}，出不了${esc(Craft.QUALITY[cfg.keepQuality] ?? '')}</small>`) : '';
      return `<div class="gear-probs">${chips}</div>${summary}`;
    };
    const pickerToolbar = `<div class="toolbar"><div class="gear-search-row">
      <input type="search" id="craftRecipeSearch" placeholder="搜配方名 / 品阶 / 部位" value="${esc(ui.craftQ)}">
      <span class="seg">${GRADE_FILTERS.map(([v, label]) => `<button data-act="craft-grade" data-v="${v}" class="${ui.craftGrade === v ? 'on' : ''}">${label}</button>`).join('')}</span>
      <span class="seg">${[[-1, '全部部位'], ...Craft.SLOT.map((s, i) => [i, s])].map(([v, label]) => `<button data-act="craft-slot" data-v="${v}" class="${ui.craftSlot === v ? 'on' : ''}">${label}</button>`).join('')}</span>
      <span class="gear-count">${totalPool}${totalPool > MAX_PICKER_ROWS ? `（显示前 ${MAX_PICKER_ROWS}）` : ''} 个配方</span>
    </div></div>`;
    const pickerRows = shown.map(r => {
      const cnt = inQueue.get(r.id) ?? 0;
      const locked = !!p.talent && r.talentLevel > (p.talent.level ?? 0);
      const act = cnt > 0
        ? `<div class="gear-ops"><span class="tag info">已在队列 ${cnt}</span><button class="btn sm ghost" data-act="craft-add" data-v="${r.id}" data-n="10">+10</button></div>`
        : `<div class="gear-ops"><button class="btn sm" data-act="craft-add" data-v="${r.id}" data-n="${cfg.batchSize > 0 ? cfg.batchSize : 10}">加入</button></div>`;
      return `<tr data-recipe="${r.id}" class="gear-pick-row">
        <td><span class="who">${recipeIcon(r)}<span><b>${esc(r.name)}</b>${locked ? ' <span class="tag warn">天赋不足</span>' : ''}<br><small>${esc(Craft.GRADE[r.grade] ?? '?')} · ${esc(Craft.SLOT[r.slot] ?? '?')}${r.talentLevel ? ` · 锻造天赋 ${r.talentLevel}` : ''}</small></span></span></td>
        ${ownedCell(r, cfg.keepQuality)}
        <td>${rewardChips(r)}</td>
        <td class="gear-costs"><small>${r.costs.map(c => `${esc(c.name)}×${c.Count}`).join('、')}</small></td>
        <td class="num">${act}</td>
      </tr>`;
    }).join('');
    const pickerSec = sec('挑选装备配方', '来自当前账号快照的全部可锻造配方',
      `${pickerToolbar}${shown.length ? `<div class="table-wrap"><table class="t"><thead><tr><th>装备（配方）</th><th>已有库存</th><th>产出品质 · 出率</th><th>单次材料</th><th class="num">操作</th></tr></thead><tbody>${pickerRows}</tbody></table></div>` : empty('没有匹配的配方。', '换一个品阶、部位或搜索词。')}`);

    const matSec = sec('材料对比库存', isKeep ? '按预计制作次数（目标 ÷ 达标率）汇总；实际耗材取决于运气' : '按制作件数汇总；不够的先看能不能用现有原料炼金补',
      p.materials.length ? table('<th>材料</th><th class="num">需要</th><th class="num">库存</th><th class="num">差额</th><th>炼金可补</th><th class="num">仍缺</th>', p.materials.map(m => matRow(m, p.hasAlchemy, false)).join(''))
        : empty('还没有材料需求。', '先往待制作队列里加入至少一个有效配方。'),
      { flush: true });

    const main = `${queueSec}${pickerSec}${matSec}`;
    const side = `${ruleCard(cfg)}${craftStatusSec()}`;
    return `<div class="ph"><div class="ph-titles"><h1>装备分析</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${actions}</div></div>
      ${tabs('craft', a)}${modeBar(cfg)}${answer}${alerts}
      <div class="layout"><div class="layout-main">${main}</div><div class="layout-side">${side}</div></div>
      ${foot('说明与数据来源', `<div>F10 助手调游戏制作界面自己的「制作」按钮逐批制作；现成材料不够时，会在基础原料和天赋神药充足时自动炼金补齐；仍缺材料或天赋不够的配方会跳过继续做下一个。</div>
        <div>开启「保留门槛」后，每批做完助手只统计本批新搓出来且品质 ≥ 门槛的装备（查不到装备表或专武也算保留），并按当前分解档位先把低于门槛、未上锁、未穿戴的新搓装备强化到位再自动分解以腾出背包；一旦累计达标件数 ≥ 目标（到位或超过）立刻停止该配方。</div>
        <div>与「珍藏集 → 补装备图鉴」共用一份计划文件（<code>craft-plan.json</code>），后同步的会盖掉先同步的。配方来自游戏表（采集器 ${esc(p.generator || '?')}，${p.full ? '全部锻造配方' : '只有 UR 传说'}）。</div>`)}`;
  }

  function craftGap(a, cfg) {
    const p = craftGapPlan(a);
    const t = p.totals;
    const cpushed = App.store.craftMode === 'plan' ? App.store.craftPushed : '';
    const pushItems = p.rows.filter(r => r.crafts > 0 && Number.isFinite(r.crafts));
    const actions = `<button class="btn primary" data-act="craft-push" ${pushItems.length ? '' : 'disabled title="没有要做的锻造"'}>${cpushed ? '重新同步给 F10 助手制作' : '同步给 F10 助手制作'}</button>`;
    const sub = cpushed ? `已于 ${h.when(cpushed)}同步；背包现成材料不够时，F10 助手会在基础原料和天赋神药充足时自动炼金补齐；仍缺材料或天赋不够的配方会跳过继续做下一个。` : '珍藏集缺口 + 末日空格，算每件装备至少搓几次，材料对比库存。';
    if (!p.rows.length && !p.uncraftable.length) {
      return `<div class="ph"><div class="ph-titles"><h1>装备分析</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${actions}</div></div>
        ${tabs('craft', a)}${modeBar(cfg)}
        <div class="layout"><div class="layout-main">${sec('锻造清单', '', empty(esc(p.reason || '没有要锻造的。'), '珍藏集装备已收齐、末日之书也全员穿满了。'), { flush: true })}</div><div class="layout-side">${ruleCard(cfg)}${craftStatusSec()}</div></div>`;
    }
    const alerts = p.full ? '' : `<div class="alert warn"><b>出率没采全</b><span>当前快照（采集器 ${esc(p.generator || '旧版')}）只带了 UR 传说的出率（5%），其他缺口先列在下面不计次数；采集器 1.3.4 会导出全部配方，装好新插件后重开游戏会自动补全。</span></div>`;
    const answer = `<div class="answer">${fig('锻造', n(t.crafts), '次', t.crafts ? 'warn' : 'good', esc(p.basisName))}${fig('补珍藏集', n(t.collect), '次', '', `缺 ${t.craftable} 件`)}${fig('补末日空格', n(t.doom), '次', '', `共 ${t.doomShort} 格`)}${matFigOf(t)}${t.partial ? fig('概率待采集', t.partial, '件', 'warn') : ''}${t.uncraftable ? fig('不能锻造', t.uncraftable, '件') : ''}</div>`;

    const qChip = (i, known = true) => `<span class="gear-chip${known ? '' : ' dim'}" title="${esc(i.name)}"><span class="tag ${QCLS[i.quality] ?? ''} gear-q">${esc(Craft.QUALITY[i.quality] ?? '?')}</span>${known ? pct(i.prob) : '?'}</span>`;
    const recipeRow = r => `<tr data-recipe="${r.recipe.id}" class="gear-pick-row">
        <td><span class="who">${recipeIcon(r)}<span><b>${esc(r.name)}</b><br><small>${esc(Craft.GRADE[r.grade] ?? '?')} · ${esc(Craft.SLOT[r.slot] ?? '?')}${r.recipe.talentLevel ? ` · 锻造天赋 ${r.recipe.talentLevel}` : ''}</small></span></span></td>
        ${ownedCell(r.recipe, cfg.keepQuality)}
        <td><div class="gear-probs">${r.items.map(i => qChip(i)).join('')}${r.unknownItems.map(i => qChip(i, false)).join('')}${!r.items.length && !r.unknownItems.length ? '<small class="faint">珍藏集已齐</small>' : ''}</div></td>
        <td class="num">${r.items.length || r.unknownItems.length ? n(r.min) : '<span class="faint">—</span>'}</td>
        <td class="num">${r.items.length ? `${n(r.mean)}${r.partial ? '+' : ''}` : '<span class="faint">—</span>'}</td>
        <td class="num">${r.items.length ? n(r.p90) : '<span class="faint">—</span>'}</td>
        <td class="num">${r.doom ? `<span class="tag warn">+${r.doom}</span>` : '<span class="faint">0</span>'}</td>
        <td class="num">${r.crafts ? `<b>${n(r.crafts)}</b>` : '<small class="faint">待采集</small>'}</td>
        <td><small>${r.crafts ? r.recipe.costs.map(c => `${esc(c.name)}×${big(c.Count * r.crafts)}`).join('<br>') : `单次：${r.recipe.costs.map(c => `${esc(c.name)}×${c.Count}`).join('、')}`}</small></td></tr>`;

    const slotRows = p.slots.filter(s => s.short || s.fromCollect).map(s => `<tr><td><b>${esc(s.slot)}</b></td><td class="num">${s.short || '<span class="faint">0</span>'}</td>
        <td class="num">${n(s.fromCollect)}</td><td class="num">${s.extra ? `<span class="tag warn">${s.extra}</span>` : '<span class="tag good">0</span>'}</td>
        <td>${s.filler ? esc(s.filler) : s.extra ? '<span class="tag bad">找不到补位配方</span>' : '<span class="faint">—</span>'}</td></tr>`).join('');

    const unknown = p.unknown.length ? fold(`概率待采集的锻造缺口 ${p.unknown.length} 件（旧快照没有这些配方）`, `<div class="gear-chips">${p.unknown.map(i => `<span class="tag">${esc(Craft.GRADE[i.grade] ?? '')} ${esc(i.name)}</span>`).join('')}</div>`) : '';
    const bySource = new Map();
    for (const i of p.uncraftable) { const k = i.sources[0] ?? '途径不明'; if (!bySource.has(k)) bySource.set(k, []); bySource.get(k).push(i); }
    const uncraftable = p.uncraftable.length ? fold(`不能锻造的缺口 ${p.uncraftable.length} 件（${[...bySource].map(([k, v]) => `${esc(k)} ${v.length}`).join('、')}）`,
      [...bySource].map(([k, v]) => `<h3>${esc(k)} <span class="sec-hint">${v.length} 件</span></h3><div class="gear-chips">${v.map(i => h.gi({ Id: i.refId, name: i.name, Grade: i.grade, QualityType: Math.max(0, i.quality ?? 0), PrivateUniqueCharId: i.exclusive }, 'sm', { click: false })).join('')}</div>`).join('')) : '';

    const main = `${sec('每件装备至少搓几次', '「保底」= 缺几种就至少几次；「期望」「九成把握」按不等概率集卡算', table('<th>装备（配方）</th><th>已有库存</th><th>珍藏集缺的品质 · 出率</th><th class="num">保底</th><th class="num">期望</th><th class="num">九成把握</th><th class="num">末日补位</th><th class="num">计划搓</th><th>材料</th>',
        p.rows.map(recipeRow).join('') || '<tr><td colspan="9" class="faint">没有能锻造补上的缺口</td></tr>'), { flush: true })}
      ${unknown}
      ${slotRows ? sec('末日之书空格', `每部位空格 − 补珍藏集顺带搓出的同部位装备 = 还要另搓；补位按 ${ui.fillGrade === 4 ? 'UR（评分更高但更贵）' : 'SR（609881 强化到 +9 垫上）'}`, table('<th>部位</th><th class="num">空格</th><th class="num">补珍藏集顺带</th><th class="num">还要另搓</th><th>补位配方</th>', slotRows), { flush: true }) : ''}
      ${sec('材料对比库存', '需要 = 计划搓的次数 × 单次材料；不够的先看能不能用现有原料炼金补', p.materials.length ? table('<th>材料</th><th class="num">需要</th><th class="num">库存</th><th class="num">差额</th><th>炼金可补</th><th class="num">仍缺</th>', p.materials.map(m => matRow(m, p.hasAlchemy, true)).join('')) : empty('不需要任何材料。', ''), { flush: true })}
      ${uncraftable}`;
    const side = `${ruleCard(cfg)}${craftStatusSec()}`;
    return `<div class="ph"><div class="ph-titles"><h1>装备分析</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${actions}</div></div>
      ${tabs('craft', a)}${modeBar(cfg)}${answer}${alerts}
      <div class="layout"><div class="layout-main">${main}</div><div class="layout-side">${side}</div></div>
      ${foot('说明与数据来源', `<div>F10 助手按这份计划调游戏制作界面自己的「制作」按钮逐个做；背包现成材料不够时，F10 助手会在基础原料和天赋神药充足时自动炼金补齐；仍缺材料或天赋不够的配方会跳过继续做下一个。</div>
        <div>珍藏集装备拿到一次就登记（只增不减），补珍藏集搓出来的重复件可以分解；末日空格要的那几件留着、强化到 +9 再穿。「期望」是平均要搓的次数，运气差时会多不少，想稳一点切到「九成把握」。锻造天赋没到传说的配方出不了传说，表里按已解锁算。</div>
        <div>与「珍藏集 → 补装备图鉴」共用一份计划文件（<code>craft-plan.json</code>），后同步的会盖掉先同步的。配方 / 出率 / 材料都来自游戏表（采集器 ${esc(p.generator || '?')}，${p.full ? '全部锻造配方' : '只有 UR 传说'}）。${p.errors.length ? `采集时的问题：${esc(p.errors.join('；'))}` : ''}${!p.hasAlchemy ? '快照里还没有炼金表（采集器 1.3.4 起），「仍缺」暂时没扣掉能用原料炼出来的部分。' : ''}</div>`)}`;
  }

  async function pushCraft() {
    const a = App.analysis;
    if (!a) return App.toast('还没有分析结果');
    if (await App.staleBlock('同步装备制作计划')) return;
    const cfg = craftCfg();
    const dMeta = cfg.keepQuality >= 0 ? dismantleMeta() : null;
    const createdAt = new Date().toISOString();
    let body;
    if (cfg.mode === 'custom') {
      const p = craftCustomPlan();
      body = Craft.customPlanJson(p, dMeta ? { ...cfg, dismantleLevels: dMeta.levels, dismantleTier: dMeta.label } : cfg, createdAt);
      if (!body.items.length) return App.toast('队列里没有可制作的配方');
    } else {
      const p = craftGapPlan(a);
      const items = p.rows.filter(r => r.crafts > 0 && Number.isFinite(r.crafts)).map(r => ({ recipeId: r.recipe.id, name: r.name, grade: r.grade, slot: r.slot, crafts: r.crafts }));
      if (!items.length) return App.toast('没有要做的锻造');
      body = {
        kind: 'craft-plan', mode: 'plan', createdAt, basis: p.basis, keepQuality: cfg.keepQuality, batchSize: cfg.batchSize,
        keepUpgrade: cfg.keepUpgrade, keepRefineTo: cfg.keepUpgrade ? cfg.keepRefineTo : 0,
        keepRefineMaxClicks: cfg.keepUpgrade && cfg.keepRefineTo > 0 ? cfg.keepRefineMaxClicks : 0,
        ...(dMeta ? { dismantleLevels: dMeta.levels, dismantleTier: dMeta.label } : {}),
        items,
      };
    }
    try {
      const reply = await fetch('/api/craft-plan', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json());
      if (!reply.ok) throw new Error(reply.error);
      App.store.craftPushed = body.createdAt;
      App.store.craftMode = cfg.mode;
      App.saveStore();
      App.toast(cfg.keepQuality >= 0 ? `已同步（低于${Craft.QUALITY[cfg.keepQuality]}${dMeta ? '先强化再分解' : '自动分解'}）：进游戏在 F10「养成」页确认制作` : '已同步：进游戏在 F10「养成」页点「开始制作」');
      App.dirty.add('gear'); App.keepScroll = true; App.render();
    } catch (error) { App.toast(`装备制作计划同步失败：${error.message}（格鲁菲终端需更新）`); }
  }

  function redrawGear() {
    App.dirty.add('gear');
    App.keepScroll = true;
    App.render();
  }

  function bindImeSearch(el, selector, getVal, setVal) {
    const search = el.querySelector(selector);
    if (!search) return;
    const onQuery = event => {
      if (event.isComposing) return;
      setVal(search.value);
      clearTimeout(search.timer);
      search.timer = setTimeout(() => {
        redrawGear();
        const s = document.querySelector(selector);
        if (s) { s.focus(); s.setSelectionRange(s.value.length, s.value.length); }
      }, 200);
    };
    search.addEventListener('input', onQuery);
    search.addEventListener('compositionend', onQuery);
    search.addEventListener('compositionstart', () => clearTimeout(search.timer));
  }

  document.addEventListener('mouseover', event => {
    if (App.view !== 'gear' || App.param !== 'craft') return;
    const icon = event.target?.closest?.('tr[data-recipe] .who > .gi');
    if (!icon) return;
    const tr = icon.closest('tr[data-recipe]');
    const id = Number(tr?.dataset?.recipe) || 0;
    if (id > 0) showRecipeTip(id, event.clientX, event.clientY);
  });

  document.addEventListener('mousemove', event => {
    if (!tipEl || tipEl.hidden || App.view !== 'gear' || App.param !== 'craft') return;
    const icon = event.target?.closest?.('tr[data-recipe] .who > .gi');
    if (!icon) { hideTip(); return; }
    const tr = icon.closest('tr[data-recipe]');
    const id = Number(tr?.dataset?.recipe) || 0;
    if (id > 0) showRecipeTip(id, event.clientX, event.clientY);
  });

  document.addEventListener('mouseout', event => {
    if (!tipEl || tipEl.hidden) return;
    const fromIcon = event.target?.closest?.('tr[data-recipe] .who > .gi');
    if (!fromIcon) return;
    if (event.relatedTarget?.closest?.('tr[data-recipe] .who > .gi') === fromIcon) return;
    hideTip();
  });

  window.addEventListener('scroll', () => { if (tipEl && !tipEl.hidden) hideTip(); }, true);

  document.addEventListener('input', event => {
    if (App.view !== 'gear' || App.param !== 'craft') return;
    const target = event.target;
    if (!target) return;
    if (target.id === 'craftKeepRefineSlider') {
      const v = Math.min(REFINE_MAX, Math.max(REFINE_MIN, Math.floor(Number(target.value) || REFINE_MIN)));
      const inp = document.getElementById('craftKeepRefineInput');
      if (inp) inp.value = String(v);
      const cfg = craftCfg();
      cfg.keepRefineTo = v;
      cfg.keepUpgrade = true;
      const note = document.getElementById('craftKeepRefineNote');
      const odds = refineOdds(v);
      if (note && odds) note.textContent = `目标 ${v} 分：单次 ${(odds.prob * 100).toFixed(odds.prob >= 0.001 ? 2 : 4)}%，期望约 ${big(odds.mean)} 次，九成把握 ${big(odds.p90)} 次。`;
      const maxNote = document.getElementById('craftKeepRefineMaxNote');
      if (maxNote && odds && cfg.keepRefineMaxClicks > 0) {
        const ch = 1 - Math.pow(1 - odds.prob, cfg.keepRefineMaxClicks);
        maxNote.textContent = `单件最多精炼 ${big(cfg.keepRefineMaxClicks)} 次，未达标就停在当前最高分继续做下一件（达标把握约 ${Math.min(99.9, +(ch * 100).toFixed(1))}%）。`;
      }
      return;
    }
    if (target.id === 'craftKeepRefineMaxSlider') {
      const v = Math.max(0, Math.floor(Number(target.value) || 0));
      const inp = document.getElementById('craftKeepRefineMaxInput');
      if (inp) inp.value = String(v);
      const cfg = craftCfg();
      cfg.keepRefineMaxClicks = v;
      const maxNote = document.getElementById('craftKeepRefineMaxNote');
      const odds = refineOdds(cfg.keepRefineTo);
      if (maxNote) {
        const ch = odds && v > 0 ? 1 - Math.pow(1 - odds.prob, v) : null;
        maxNote.textContent = v > 0
          ? `单件最多精炼 ${big(v)} 次，未达标就停在当前最高分继续做下一件${ch != null ? `（达标把握约 ${Math.min(99.9, +(ch * 100).toFixed(1))}%）` : ''}。`
          : '0 = 不限次数，精炼到目标分或材料用完为止；滑条 0–5 万次（步长 100），输入框可填更大值。';
      }
      return;
    }
  });

  document.addEventListener('change', event => {
    if (App.view !== 'gear' || App.param !== 'craft') return;
    const target = event.target;
    if (!target) return;
    if (target.id === 'craftBatchInput') {
      const cfg = craftCfg();
      cfg.batchSize = Math.max(0, Math.floor(Number(target.value) || 0));
      App.saveStore();
      redrawGear();
      return;
    }
    if (target.id === 'craftKeepRefineInput' || target.id === 'craftKeepRefineSlider') {
      const cfg = craftCfg();
      cfg.keepRefineTo = Math.min(REFINE_MAX, Math.max(REFINE_MIN, Math.floor(Number(target.value) || REFINE_MIN)));
      cfg.keepUpgrade = true;
      App.saveStore();
      redrawGear();
      return;
    }
    if (target.id === 'craftKeepRefineMaxInput' || target.id === 'craftKeepRefineMaxSlider') {
      const cfg = craftCfg();
      cfg.keepRefineMaxClicks = Math.max(0, Math.floor(Number(target.value) || 0));
      App.saveStore();
      redrawGear();
      return;
    }
    const recipeId = Number(target.dataset?.craftCount);
    if (recipeId > 0) {
      const cfg = craftCfg();
      const entry = cfg.items.find(it => Number(it.recipeId) === recipeId);
      if (entry) {
        entry.count = Math.max(1, Math.floor(Number(target.value) || 1));
        App.saveStore();
        redrawGear();
      }
    }
  });

  const BODY = { excl: exclusives, carry, monster, all };
  const NOTE = { excl: exclNote, carry: carryNote, monster: monsterNote, all: () => '' };

  App.register('gear', {
    render(el, param) {
      const a = App.analysis;
      if (!a) {
        el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>装备分析</h1><p class="ph-sub">还没有账号分析结果。</p></div></div>${empty('缺账号快照。', '进游戏出一次快照后再看。')}`;
        return;
      }
      if (param === 'craft') {
        hideTip();
        if (Date.now() - cstatAt > 4000) loadCraftStatus().then(x => { if (x) App.softRender('gear'); });
        const cfg = craftCfg();
        el.innerHTML = cfg.mode === 'plan' ? craftGap(a, cfg) : craftCustom(a, cfg);
        bindImeSearch(el, '#craftRecipeSearch', () => ui.craftQ, v => { ui.craftQ = v; });
        return;
      }
      hideTip();
      const tab = BODY[param] ? param : 'excl';
      const perfect = a.carry.reduce((sum, x) => sum + x.perfect, 0);
      el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>装备分析</h1>
        <p class="ph-sub">按毕业面板判断谁该穿什么、该刷哪些词条；要动手处理（强化 / 精炼 / 锁定 / 洗 / 分解）去养成，锻造装备切到「装备制作」。</p></div></div>
        ${tabs(tab, a)}
        <div class="answer"><div class="fig ${a.counts.mismatch ? 'bad' : 'good'}"><span>专武词条不匹配</span><b>${a.counts.mismatch}<small>件</small></b></div>
          <div class="fig"><span>主C角色</span><b>${a.carry.length}<small>名</small></b></div>
          <div class="fig"><span>部位完美适配</span><b>${perfect}<small>/ ${a.carry.length * 5}</small></b></div>
          <div class="fig"><span>本地锁定</span><b>${a.counts.locked}<small>件</small></b></div></div>
        <div class="layout single"><div class="layout-main">${BODY[tab](a)}</div></div>
        <div class="page-foot"><details><summary>判定规则与数据来源</summary><div class="foot-body">${NOTE[tab]()}<p>保留顺序：主 C › 魔兽双抗 › 末日之书全员支援。</p>${tab === 'excl' ? exclNote() : ''}</div></details></div>`;
      bindImeSearch(el, '#gearSearch', () => ui.q, v => { ui.q = v; });
    },
    action(name, el) {
      const v = el.dataset.v;
      if (name === 'excl') ui.excl = v;
      else if (name === 'excl-default') ui.exclDefault = el.checked;
      else if (name === 'slot') ui.slot = Number(v);
      else if (name === 'verdict') ui.verdict = v;
      else if (name === 'craft-push') return void pushCraft();
      else if (name === 'craft-basis') ui.basis = v;
      else if (name === 'craft-fill') ui.fillGrade = Number(v);
      else if (name === 'craft-mode') { const cfg = craftCfg(); cfg.mode = v === 'plan' ? 'plan' : 'custom'; App.saveStore(); }
      else if (name === 'craft-keep') { const cfg = craftCfg(); const q = Number(v); cfg.keepQuality = Number.isFinite(q) && q >= 0 ? Math.min(3, Math.floor(q)) : -1; App.saveStore(); }
      else if (name === 'craft-keep-up') { const cfg = craftCfg(); cfg.keepUpgrade = Number(v) === 1; if (!cfg.keepUpgrade) cfg.keepRefineTo = 0; App.saveStore(); }
      else if (name === 'craft-keep-ref-on') { const cfg = craftCfg(); if (Number(v) === 1) { cfg.keepUpgrade = true; if (!(cfg.keepRefineTo >= REFINE_MIN)) cfg.keepRefineTo = 18; } else { cfg.keepRefineTo = 0; } App.saveStore(); }
      else if (name === 'craft-batch') { const cfg = craftCfg(); cfg.batchSize = Math.max(0, Math.floor(Number(v) || 0)); App.saveStore(); }
      else if (name === 'craft-grade') ui.craftGrade = Number(v) || 0;
      else if (name === 'craft-slot') ui.craftSlot = Number(v);
      else if (name === 'craft-add') {
        const cfg = craftCfg();
        const id = Number(v);
        const addN = Math.max(1, Math.floor(Number(el.dataset.n) || 1));
        const hit = cfg.items.find(it => Number(it.recipeId) === id);
        if (hit) hit.count = Math.max(1, (Number(hit.count) || 0) + addN);
        else cfg.items.push({ recipeId: id, count: addN });
        App.saveStore();
      } else if (name === 'craft-del') {
        const cfg = craftCfg();
        const id = Number(v);
        cfg.items = cfg.items.filter(it => Number(it.recipeId) !== id);
        App.saveStore();
      } else if (name === 'craft-clear') {
        const cfg = craftCfg();
        cfg.items = [];
        App.saveStore();
      } else return;
      redrawGear();
    },
  });
})();
