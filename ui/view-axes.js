// 「配队」页：选轴推荐。数据：captures/guides/axes.js（tools/guide-axes.mjs 生成），判定：bd2-axis.js。
// 选中一条轴 →「按此轴配装」调 App.applyAxis（bd2-team.js）：自动排队、配装、同步 F10 助手，并带上逐回合 SP 提示。末日之书已移到「末日之书」页。
(function () {
  'use strict';
  const { esc, ago, when } = App.h;
  const h = App.h;
  const Axis = globalThis.BD2Axis;
  const GK = id => `https://www.gamekee.com/zsca2/${id}.html`;
  const TABS = [
    ['fiend', '魔兽讨伐'], ['guild', '公会会战'], ['challenge', '挑战战斗'], ['pvp', 'PVP'], ['tactic', '战术教材'], ['other', '卡带与其他'],
    ['tower', '救赎之塔'], ['castle', '恶魔城 / 欲望之塔'],
  ];
  const STATUS_CLS = { ok: 'good', growth: 'info', sp: 'warn', blocked: 'bad', text: '' };
  // 非技能动作：repel = 击退（游戏里只有部分服装能选），dead = 作者图里已阵亡，其余 = 普攻
  const actName = a => ({ repel: '击退', dead: '阵亡' })[a.act] ?? '普攻';

  // ---------- 账号上下文与分析缓存 ----------
  let ctx = null, ctxSnap = null;
  const cache = new Map();
  function context() {
    if (!App.snapshot) return null;
    if (ctxSnap !== App.snapshot) { ctx = Axis.prepare(App.snapshot, globalThis.BD, globalThis.BD2Outfit); ctxSnap = App.snapshot; cache.clear(); }
    return ctx;
  }
  App.axisContext = () => (Axis ? context() : null);
  function guidesOf(mode) { return globalThis.BD2Axes?.modes?.[mode] ?? []; }
  function analyzed(guide, mode) {
    const key = `${mode}:${guide.id}:${guide.updatedAt}`;
    if (!cache.has(key)) cache.set(key, Axis.analyze(guide, context(), mode));
    return cache.get(key);
  }
  App.axisPicks = () => {
    if (!Axis || !context()) return [];
    return ['fiend', 'guild', 'challenge'].map(mode => {
      const guide = guidesOf(mode)[0];
      if (!guide) return null;
      const a = analyzed(guide, mode);
      return { mode, guide, pick: a.pick, fallback: a.fallback, count: a.results.length, results: a.results };
    }).filter(Boolean);
  };

  const ui = () => (App.store.axes ??= { mode: 'fiend', guide: {}, axis: {}, round: {} });

  // ---------- 攻略库同步状态 ----------
  let lastSync = null;
  function syncText() {
    const s = App.status?.guideSync, g = App.status?.guides;
    const run = s?.state === 'running';
    const text = run ? `正在同步攻略库…${s.step ? `（${esc(s.step)}）` : ''}`
      : s?.state === 'error' ? '上次攻略库同步失败，详情见下方'
        : s?.finishedAt ? `${ago(s.finishedAt)}同步${s.changed?.length ? `，更新了 ${s.changed.length} 篇：${s.changed.slice(0, 3).map(c => esc(c.title)).join('、')}${s.changed.length > 3 ? ' 等' : ''}` : '，没有新攻略'}`
          : g?.syncedAt ? `攻略库 ${ago(g.syncedAt)}同步` : '攻略库还没同步';
    const built = globalThis.BD2Axes?.generatedAt;
    return `${text}${built ? ` · 选轴数据 ${when(built)}生成` : ''}`;
  }
  // 同步失败 / 没拦住整个同步的步骤（毕业面板）失败：放在主体前，展开看退出码和输出
  function syncAlerts() {
    const s = App.status?.guideSync;
    const out = [];
    if (s?.state === 'error') out.push(`<div class="alert bad"><b>上次同步失败</b><span>${esc(s.error ?? '')}${App.scriptErrorDetail(s)}</span></div>`);
    if (s?.state === 'done') for (const x of (s.steps ?? []).filter(x => !x.ok)) out.push(`<div class="alert warn"><b>${esc(x.label)}失败</b><span>${esc(x.tail ?? '')}${App.scriptErrorDetail({ ...x, log: s.log })}</span></div>`);
    return out.join('');
  }

  // ---------- 「立即同步」按钮：点了变成进度条 → 画对勾（失败画叉号并抖一下）→ 变回按钮 ----------
  // 进度按 sync-status.json 的 plan 推算（每步预计耗时 = 上次同一步的实际耗时，tools/guide-sync.mjs），同步期间每 300 ms 直接读状态文件。
  // 状态放在模块里、每帧按选择器找元素更新，页面重画不会打断；形变 / 对勾动画用负的延迟（--t）接着播。
  const SYNC_MIN_MS = 900, SYNC_OK_MS = 1600, SYNC_FAIL_MS = 2800;
  const sync = { phase: 'idle', at: 0, since: 0, shown: 0, file: null, result: null, timer: 0, raf: 0, doneStarted: 0 };
  function syncButton() {
    const t = `--t:-${Math.min(Date.now() - sync.at, 9000)}ms`;
    if (sync.phase === 'run') {
      const pct = Math.round(sync.shown * 100), label = `${esc(syncStepLabel())} ${pct}%`;
      return `<span class="sync-btn run" style="${t};--p:${sync.shown.toFixed(3)}" role="progressbar" aria-label="正在同步攻略库" aria-valuemin="0" aria-valuemax="100" aria-valuenow="${pct}"><b>${label}</b><i aria-hidden="true"><b>${label}</b></i></span>`;
    }
    if (sync.phase === 'ok' || sync.phase === 'fail') {
      const mark = sync.phase === 'ok' ? '<path d="M7.5 12.5l3 3 6-6.5"/>' : '<path d="M9 9l6 6M15 9l-6 6"/>';
      return `<span class="sync-btn ${sync.phase}" style="${t}" role="status"><svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="10"/>${mark}</svg><b>${esc(sync.result?.text ?? '')}</b></span>`;
    }
    return `<button class="btn sm sync-btn idle" style="${t}" data-act="sync">立即同步</button>`;
  }
  const syncFresh = s => s && Date.parse(s.startedAt) >= sync.since;
  function syncStepLabel() {
    const s = sync.file;
    if (!syncFresh(s)) return '同步攻略库';
    return s.state !== 'running' ? (s.state === 'done' ? '完成' : '出错') : s.step || '同步攻略库';
  }
  // 上一次同步的步骤当作这次的预计（状态文件还没换成这一轮时用）
  function syncLastPlan() {
    const steps = (App.status?.guideSync?.steps ?? []).filter(s => s.ms > 0);
    return steps.length ? steps.map(s => ({ label: s.label, ms: s.ms })) : [{ label: '同步攻略库', ms: 2000 }];
  }
  // 跑到哪了（0～1）：前面步骤的预计耗时 + 当前步骤按指数逼近（不会自己走满，等真的完成才到 100%）
  function syncTarget(now) {
    const s = sync.file, fresh = syncFresh(s);
    if (fresh && s.state !== 'running') return 1;
    const plan = fresh && s.plan?.length ? s.plan : syncLastPlan();
    const total = plan.reduce((sum, p) => sum + p.ms, 0) || 2000;
    let i = fresh ? plan.findIndex(p => p.label === s.step) : 0, done = 0;
    if (i < 0) i = 0;
    for (let k = 0; k < i; k++) done += plan[k].ms;
    const ms = plan[i]?.ms || total, began = fresh && s.stepAt ? Date.parse(s.stepAt) : sync.at;
    return Math.min(0.96, (done + ms * (1 - Math.exp(-Math.max(0, now - began) / ms))) / total);
  }
  function syncPaint(full) {
    for (const slot of document.querySelectorAll('.sync-slot')) {
      const bar = slot.querySelector('.sync-btn.run');
      if (full || !bar) { slot.innerHTML = syncButton(); continue; }
      const pct = Math.round(sync.shown * 100), label = `${syncStepLabel()} ${pct}%`;
      bar.style.setProperty('--p', sync.shown.toFixed(3));
      bar.setAttribute('aria-valuenow', pct);
      for (const b of bar.querySelectorAll('b')) if (b.textContent !== label) b.textContent = label;
    }
  }
  function syncPhase(phase) { sync.phase = phase; sync.at = Date.now(); syncPaint(true); }
  async function syncRead() {
    try { sync.file = await fetch(`/captures/guides/sync-status.json?t=${Date.now()}`, { cache: 'no-store' }).then(r => r.ok ? r.json() : null); } catch { }
    if (sync.phase === 'run' && document.hidden && syncFresh(sync.file) && sync.file.state !== 'running') syncFinish();   // 窗口在后台时不跑动画帧，直接收尾
  }
  function syncStart(since) {
    if (sync.phase === 'run') return;
    Object.assign(sync, { since, shown: 0, file: null, result: null });
    syncPhase('run');
    clearInterval(sync.timer); sync.timer = setInterval(syncRead, 300); syncRead();
    cancelAnimationFrame(sync.raf); sync.raf = requestAnimationFrame(syncTick);
  }
  function syncTick() {
    if (sync.phase !== 'run') return;
    const now = Date.now(), elapsed = now - sync.at;
    let target = syncTarget(now);
    if (elapsed < SYNC_MIN_MS) target = Math.min(target, elapsed / SYNC_MIN_MS);   // 再快也让进度条走满一遍
    sync.shown += (target - sync.shown) * (target >= 1 ? 0.3 : 0.12);
    if (syncFresh(sync.file) && sync.file.state !== 'running' && elapsed >= SYNC_MIN_MS && sync.shown > 0.995) return syncFinish();
    if (elapsed > 10 * 60 * 1000) { sync.result = { ok: false, text: '同步超时：10 分钟还没结束' }; return syncEnd(); }
    syncPaint(false);
    sync.raf = requestAnimationFrame(syncTick);
  }
  function syncFinish() {
    const s = sync.file, n = s?.changed?.length ?? 0;
    sync.doneStarted = Date.parse(s?.startedAt) || Date.now();
    sync.result = s?.state === 'done' ? { ok: true, text: n ? `更新了 ${n} 篇` : '已是最新' } : { ok: false, text: s?.error || '同步失败' };
    if (!sync.result.ok) App.showScriptError('攻略库同步失败', s?.state === 'error' ? s : { error: sync.result.text });   // 手动点「立即同步」失败：当场弹出完整报错
    if (sync.result.ok && s.finishedAt) { lastSync = s.finishedAt; reloadAxes(n ? `攻略库更新了 ${n} 篇，选轴已重算` : ''); }
    syncEnd();
  }
  function syncEnd() {
    if (sync.phase !== 'run') return;
    clearInterval(sync.timer); cancelAnimationFrame(sync.raf);
    sync.shown = 1;
    const ok = sync.result.ok;
    syncPhase(ok ? 'ok' : 'fail');
    if (!ok) App.toast(`攻略库同步失败：${sync.result.text}`);
    setTimeout(() => { syncPhase('idle'); if (App.view === 'axes') { App.dirty.add('axes'); App.keepScroll = true; App.render(); } }, ok ? SYNC_OK_MS : SYNC_FAIL_MS);
  }
  App.guideSyncButton = () => ({ phase: sync.phase, shown: sync.shown, result: sync.result });   // 体检 / 调试用

  // 同步完成后重新载入 axes.js（msg 为空就不弹提示）
  function reloadAxes(msg) {
    const script = document.createElement('script');
    script.src = `/captures/guides/axes.js?t=${Date.now()}`;
    script.onload = () => { script.remove(); cache.clear(); tacticCache.clear(); App.invalidate(); if (msg) App.toast(msg); };
    script.onerror = () => script.remove();
    document.head.append(script);
  }
  // 同上，但等载入完成（战术教材同步被服务端判为数据过期时用）
  function reloadAxesNow() {
    return new Promise(resolve => {
      const script = document.createElement('script');
      script.src = `/captures/guides/axes.js?t=${Date.now()}`;
      script.onload = () => { script.remove(); cache.clear(); tacticCache.clear(); App.invalidate(); resolve(); };
      script.onerror = () => { script.remove(); resolve(); };
      document.head.append(script);
    });
  }
  setInterval(() => {
    const s = App.status?.guideSync;
    // 不是点按钮开始的同步（终端启动时、问题反馈页触发的）也显示进度
    if (s?.state === 'running' && sync.phase === 'idle' && Date.parse(s.startedAt) > sync.doneStarted) syncStart(Date.parse(s.startedAt) - 1000);
    if (s?.state === 'running' || !s?.finishedAt) return;
    if (lastSync && lastSync !== s.finishedAt) reloadAxes('攻略库已更新，选轴已重算');
    lastSync = s.finishedAt;
  }, 3000);

  // 给 F10 助手的逐回合提示：hints[team][round]，助手在第 r 回合显示第 r + 1 回合的这一行（含召唤物出手顺序、爆发不够的提醒，见 Axis.roundHints）
  const hintsOf = result => Axis.roundHints(result, context());
  const apply = (guide, result) => App.applyAxis(guide, result, hintsOf(result));
  // 总览页「一键配装」：本期魔兽 / 会战 / 挑战默认选中的那条轴
  App.applyPick = mode => {
    const guide = guidesOf(mode)[0];
    if (!guide || !context()) return App.toast('还没有选轴数据');
    const a = analyzed(guide, mode);
    const result = a.pick ?? a.fallback;
    if (!result) return App.toast('这篇攻略没有带排轴的轴');
    ui().guide[mode] = guide.id; ui().axis[guide.id] = result.index;
    return apply(guide, result);
  };

  // ---------- 渲染：轴列表 ----------
  function statusTag(r) { return `<span class="tag ${STATUS_CLS[r.status]}">${Axis.STATUS_TEXT[r.status]}</span>`; }
  function axisRow(r, on) {
    const why = r.status === 'blocked' ? r.blockers.map(b => b.text).slice(0, 2).join('；')
        : r.status === 'sp' ? r.teams.flatMap(t => t.problems).map(p => p.text).slice(0, 1).join('')
          : r.gaps.length ? `${r.gaps.length} 项养成差距` : '直接抄';
    return `<li class="axis-item ${on ? 'on' : ''}" data-act="axis" data-index="${r.index}">
      <div class="grow"><div><b>${r.score != null ? `${r.score}e` : '—'}</b> <span class="tag">${esc(r.tier)}</span>${r.difficulty ? ` <span class="tag">${esc(r.difficulty)}</span>` : ''} ${esc(short(r.title))}</div>
      <small>${statusTag(r)} ${esc(why)}</small></div></li>`;
  }
  const short = t => { const s = String(t ?? '').replace(/\s+/g, ' '); return s.length > 46 ? `${s.slice(0, 46)}…` : s; };

  // ---------- 渲染：轴详情 ----------
  function memberHead(m) {
    const ch = ctx.chars.get(m.cid);
    return `<th>${ch ? h.pt(ch.UniqueCharId, 'sm') : '<span class="pt sm"></span>'}<br>${esc(m.name)}</th>`;
  }
  // 区块内的小标题（h3 + 一句说明）、空状态、清单行
  const sub = (title, hint) => `<div class="sub-head"><h3>${title}</h3>${hint ? `<span class="sec-hint">${hint}</span>` : ''}</div>`;
  const emptySec = msg => `<section class="sec"><div class="empty">${msg}</div></section>`;
  const rowLi = (text, note, tag) => `<li><div><span class="${note ? 'r-title' : ''}">${esc(text)}</span>${note ? `<span class="r-sub">${esc(note)}</span>` : ''}</div>${tag ?? ''}</li>`;
  function cell(acts, m) {
    const a = acts.find(x => x.cid === m.cid);
    if (!a) return '<td class="faint">—</td>';
    const info = ctx.costumes.get(a.code);
    const skin = ctx.rowByCode.get(a.code)?.[4] ?? info?.skin ?? m.skins?.find(x => x.code === a.code)?.name ?? '';
    if (a.act !== 'skill') return `<td><small>${actName(a)}</small><br><small class="faint">#${a.order + 1}</small></td>`;
    const lowBurst = a.burst > 0 && info && info.burst < a.burst;
    return `<td title="${esc(skin)}${a.lv != null ? ` · 作者 +${a.lv} 潜能 ${a.pot ?? '?'}/3` : ''}${a.burst ? ` · 攻略开 ${a.burst} 级爆发` : ''}${info ? ` · 我 +${info.level} 潜能 ${info.pot}/${info.potMax} 爆发 ${info.burst} 级` : ' · 我没有这套'}"><b>技</b>${a.burst ? ` <span class="tag ${lowBurst ? 'warn' : 'accent'}">爆${a.burst}${lowBurst ? `（我 ${info.burst}）` : ''}</span>` : ''}<br><small>${esc(skin.slice(0, 6))} #${a.order + 1}</small></td>`;
  }
  // 召唤物（魔法增幅器等）也占一个出手顺序，助手按这个顺序把它插进出手列表
  const petCell = a => `${esc(a.name || '召唤物')}<br><small>召唤物${a.order >= 0 ? ` #${a.order + 1}` : ''}</small>`;
  const petsOf = rounds => [...new Set((rounds ?? []).flat().filter(a => a.pet).map(a => a.name || '召唤物'))];
  function petTd(acts, name) {
    const p = acts.find(a => a.pet && (a.name || '召唤物') === name);
    return p ? `<td><small>召唤物</small><br><small class="faint">${p.order >= 0 ? `#${p.order + 1}` : '顺序未知'}</small></td>` : '<td class="faint">—</td>';
  }
  function grid(acts, members) {
    const at = new Map();
    for (const a of acts) if (a.pos >= 0) at.set(a.pos, a);
    const cells = [];
    for (let row = 0; row < 3; row++) for (let col = 0; col < 4; col++) {
      const a = at.get(row * 4 + col);
      const m = a && !a.pet ? members.find(x => x.cid === a.cid) : null;
      cells.push(`<div class="pos ${a ? 'used' : ''}">${a ? (a.pet ? petCell(a) : `${esc(m?.name ?? '?')}<br><small>${a.act === 'skill' ? '技' : '攻'} #${a.order + 1}</small>`) : ''}</div>`);
    }
    return `<div class="posgrid">${cells.join('')}</div><small class="faint">3 行 × 4 列，与 F10 助手「第 x 行第 y 列」一致</small>`;
  }
  function teamTable(guide, r, t) {
    const st = ui();
    const key = `${guide.id}:${r.index}:${t.index}`;
    const pick = st.round[key] ?? -1;
    const members = t.members;
    const auto = Axis.MODE_BY_KEY.get(st.mode)?.auto;
    const pets = petsOf(t.rounds);
    // 公会战「兰斯洛特行动」：攻略里有出手的回合才多这一列
    const lancelot = t.union?.some(Boolean);
    const lancelotTd = u => `<td class="nowrap">${u?.skill ? `${esc(u.skill)}${u.level ? ` <small class="faint">Lv${u.level}</small>` : ''}` : u?.idle ? '<span class="muted">待命</span>' : '<span class="faint">—</span>'}</td>`;
    const rows = (t.rounds ?? []).map((acts, i) => {
      const sp = t.spRows[i];
      const bad = t.problems.some(p => p.round === i);
      const spText = !sp ? '' : sp.author != null ? `${sp.author} → <b class="${sp.short ? 't-bad' : sp.mine !== sp.author ? 't-warn' : 't-good'}">${sp.mine}</b>` : sp.extra > 0 ? `<span class="t-warn">多花 ${sp.extra}</span>` : '<span class="faint">—</span>';
      return `<tr data-act="round" data-key="${key}" data-round="${i}" class="${pick === i ? 'on' : ''} ${bad ? 'bad' : ''}"><td class="nowrap">${i + 1}</td>${members.map(m => cell(acts, m)).join('')}${pets.map(n => petTd(acts, n)).join('')}${lancelot ? lancelotTd(t.union[i]) : ''}${auto ? '' : `<td class="nowrap">${spText}</td>`}</tr>`;
    }).join('');
    return `${sub(`第 ${t.index + 1} 队`, `${(t.rounds ?? []).length} 回合${r.axis.rules?.skipTeams?.includes(t.index) ? ' · 垫队，不用配装' : ''}${t.guess ? ' · 作者部分服装只点了 1–2 个技能潜能，按已点减费推测' : ''}`)}
      <div class="t-wrap"><table class="t timeline"><thead><tr><th>回合</th>${members.map(memberHead).join('')}${pets.map(n => `<th><small>召唤物</small><br>${esc(n)}</th>`).join('')}${lancelot ? '<th><small>公会战</small><br>兰斯洛特</th>' : ''}${auto ? '' : '<th>攻略 SP → 我的 SP</th>'}</tr></thead><tbody>${rows || `<tr><td colspan="${members.length + pets.length + (lancelot ? 3 : 2)}" class="faint">没有逐回合数据</td></tr>`}</tbody></table></div>
      ${pick >= 0 && t.rounds?.[pick] ? `<div class="posblock">${sub(`第 ${pick + 1} 回合站位`)}${grid(t.rounds[pick], members)}</div>` : ''}`;
  }
  function reqList(r) {
    const items = [
      ...r.blockers.map(b => rowLi(b.text, '', '<span class="tag bad">缺</span>')),
      ...r.reqs.map(q => rowLi(q.text, q.note, q.ok === true ? '<span class="tag good">满足</span>' : q.ok === false ? '<span class="tag bad">不满足</span>' : '<span class="tag">待确认</span>')),
    ];
    return items.length ? `<ul class="rows">${items.join('')}</ul>` : '<div class="empty">没有缺角色 / 服装，文字里也没解析出硬性要求。</div>';
  }
  const unknownFold = (r, open) => r.unknown.length ? `<details class="fold" ${open ? 'open' : ''}><summary>没能自动判断的要求（${r.unknown.length} 句原文）</summary><ul class="rows">${r.unknown.map(u => rowLi(u)).join('')}</ul></details>` : '';
  const GAP_KIND = { level: '破度', pot: '潜能', burst: '爆发', panel: '面板', resist: '抗性' };
  const gapRows = r => r.gaps.map(g => rowLi(g.text, '', `<span class="tag">${GAP_KIND[g.kind] ?? esc(g.kind)}</span>`)).join('');
  function detail(guide, r) {
    const st = ui();
    const applied = st.applied?.guide === guide.id && st.applied?.axis === r.index;
    const plan = App.status?.plan;
    const problems = r.teams.flatMap(t => t.problems);
    return `<section class="sec axis-detail">
      <div class="sec-head"><h2>${esc(short(r.title))}</h2>${statusTag(r)}
        <span class="sec-tools"><a href="${GK(guide.id)}" target="_blank">原文 →</a>
        <button class="btn primary" data-act="apply" data-index="${r.index}">${applied ? '重新按此轴配装' : '按此轴配装并同步助手'}</button></span></div>
      <div class="sec-body">
      <div class="apply-line"><small>${applied ? `已于 ${when(st.applied.at)}配装${plan?.createdAt ? ` · 计划 ${h.hhmm(plan.createdAt)}${plan.loaded ? ' · 助手已载入' : ''}` : ''}` : '自动排好队伍、按攻略要求配装、把逐回合站位 / 服装 / SP 提示同步给 F10 助手'}</small>
        ${r.axis.teamCode ? `<span class="tag">队伍代码 ${esc(r.axis.teamCode)}</span>` : ''}</div>
      ${problems.length ? `${sub('SP / CD 检查', '能不能抄只看这一项：差任何一点都算抄不了')}
        <ul class="rows">${problems.map(p => `<li><div><span class="r-title">${esc(p.text)}</span>${p.advice.map(a => `<span class="r-sub">→ ${esc(a)}</span>`).join('')}</div><span class="tag bad">不够</span></li>`).join('')}</ul>` : r.status !== 'text' && !Axis.MODE_BY_KEY.get(st.mode)?.auto ? '<div class="note">SP / CD 逐回合检查通过：按我的破度和已点的减费 / 减 CD 潜能，每回合剩余 SP 都不低于 0，技能都能按时转好，可以抄。破度比作者低只记在养成差距里。</div>' : ''}
      ${(r.notes ?? []).map(n => `<div class="note warn-note">${esc(n.text)}</div>`).join('')}
      ${sub('硬性要求')}${reqList(r)}
      ${unknownFold(r, true)}
      ${r.gaps.length ? `${sub('养成差距', '不影响抄轴，会少一些伤害')}<ul class="rows">${gapRows(r)}</ul>` : ''}
      ${r.axis.text ? `<details class="fold"><summary>作者说明</summary><div class="note pre">${esc([r.axis.text, r.axis.foldText].filter(Boolean).join('\n'))}</div></details>` : ''}
      ${r.teams.map(t => teamTable(guide, r, t)).join('')}
      </div>
    </section>`;
  }

  // ---------- 渲染：有排轴的玩法 ----------
  function battleMode(mode) {
    const st = ui();
    const guides = guidesOf(mode);
    if (!guides.length) return emptySec('攻略库里还没有这个玩法的排轴攻略。点右上角的「立即同步」拉取最新攻略。');
    const guide = guides.find(g => g.id === st.guide[mode]) ?? guides[0];
    const a = analyzed(guide, mode);
    const sel = a.results.find(r => r.index === st.axis[guide.id]) ?? a.pick ?? a.fallback;
    const modeInfo = Axis.MODE_BY_KEY.get(mode);
    const notes = mode === 'guild' ? `魔王防卫战 7 人，SP 上限 ${modeInfo.cap}、开场 ${modeInfo.start}（635230）。` : mode === 'pvp' ? Axis.RULES.pvp.lines.join(' ') : '';
    return `<div class="axes-bar">
        <select data-act="guide">${guides.map((g, i) => `<option value="${g.id}" ${g.id === guide.id ? 'selected' : ''}>${i === 0 ? '本期 · ' : ''}${esc(g.title)}（${when(new Date(g.updatedAt * 1000).toISOString())}更新 · ${g.axes.length} 轴）</option>`).join('')}</select>
        <small>${a.pick ? `默认选中能抄的最高分轴` : a.fallback ? '<span class="t-warn">没有能直接抄的轴，先选了差距最小的一条</span>' : ''}</small>
      </div>
      ${notes ? `<div class="alert info"><span>${esc(notes)}</span></div>` : ''}
      <div class="axes-layout">
        <section class="sec axis-pane"><div class="sec-head"><h2>攻略轴</h2><span class="sec-hint">${a.results.length} 条 · 按能不能抄排序</span></div>
          <ul class="axis-list">${a.results.map(r => axisRow(r, r === sel)).join('')}</ul></section>
        <div class="axes-main">${sel ? detail(guide, sel) : ''}</div>
      </div>`;
  }

  // ---------- PVP：进攻、防守各选一套，再一起配装 ----------
  // 两套各自配装、互不抢装备：游戏保存阵形时给两边各拍一份装备快照（装备指南 进阶篇 634481）
  const SIDES = [['attack', '进攻'], ['defense', '防守']];
  const SIDE_NAME = Object.fromEntries(SIDES);
  function sidesOf(r) {
    const t = `${r.axis.battle?.title ?? ''} ${r.title}`;
    const atk = /进攻/.test(t), def = /防守/.test(t);
    return atk && !def ? ['attack'] : def && !atk ? ['defense'] : ['attack', 'defense'];
  }
  const pvpName = r => { const b = r.axis.battle?.title; return b && (r.title.length > 30 || !/进攻|防守/.test(r.title)) ? b : r.title; };
  function pvpState(guide) { const st = ui(); st.pvp ??= {}; return (st.pvp[guide.id] ??= { attack: null, defense: null, flip: {} }); }
  // 旧版（v2）阵容图作者多半写「左边是前排」，默认翻转；v3 排轴与游戏一样最右列是前排
  const flipOf = (p, r) => p.flip[r.index] ?? (r.axis.battle?.version === 2);
  const mirror = pos => Math.floor(pos / 4) * 4 + (3 - pos % 4);
  const cellName = pos => `第 ${Math.floor(pos / 4) + 1} 行第 ${pos % 4 + 1} 列`;
  const membersOf = r => r.axis.battle?.teams?.[0]?.members ?? [];

  function pvpRow(r, side, p) {
    const on = p[side] === r.index;
    const other = SIDES.find(([k]) => k !== side)[0];
    const why = r.status === 'blocked' ? r.blockers.map(b => b.text).slice(0, 2).join('；') : r.gaps.length ? `${r.gaps.length} 项养成差距` : '能直接抄';
    return `<li class="axis-item ${on ? 'on' : ''}" data-act="pvp-pick" data-index="${r.index}">
      <div class="grow"><div>${on ? '<span class="tag good">已选</span> ' : ''}${esc(short(pvpName(r)))}${r.axis.battle?.version === 2 ? ' <span class="tag">旧版图</span>' : ''}${p[other] === r.index ? ` <span class="tag">已选为${SIDE_NAME[other]}</span>` : ''}</div>
      <small>${statusTag(r)} ${esc(membersOf(r).map(m => m.name).join('、'))}</small><small class="faint">${esc(why)}</small></div></li>`;
  }
  // 当前在选哪一边：没选过的一边优先
  const activeSide = p => p.side ?? (p.attack == null ? 'attack' : p.defense == null ? 'defense' : 'attack');
  function pvpSlot(k, label, step, r, p, active) {
    return `<button class="pvp-slot ${active ? 'on' : ''}" data-act="pvp-side" data-side="${k}">
      <span class="k">${step} ${label}阵容${r ? ' <span class="tag good">已选</span>' : ''}${r && flipOf(p, r) ? ' <span class="tag">已翻转</span>' : ''}</span>
      <b class="${r ? '' : 'empty'}">${r ? esc(short(pvpName(r))) : `点这里，从下面选一套${label}`}</b>
      <small>${r ? esc(membersOf(r).map(m => m.name).join('、')) : '&nbsp;'}</small>
    </button>`;
  }
  // 每人：格子（已按翻转换成最右列前排）、出手顺序、技能服装顺序（攻略逐回合里放技能时穿的服装，普攻不计）
  function pvpChars(r, flip) {
    const raw = r.axis.battle.teams[0];
    const first = raw.rounds?.[0] ?? [];
    return raw.members.map(m => {
      const acts = (raw.rounds ?? []).map(round => round.find(a => a.cid === m.cid)).filter(Boolean);
      const at = first.find(a => a.cid === m.cid) ?? acts[0];
      const pos = at && at.pos >= 0 ? (flip ? mirror(at.pos) : at.pos) : -1;
      const seq = acts.filter(a => a.act === 'skill').slice(0, 10).map(a => ({ code: a.code, burst: a.burst || 0, name: m.skins?.find(x => x.code === a.code)?.name ?? ctx.rowByCode.get(a.code)?.[4] ?? a.code, own: ctx.costumes.has(a.code) }));
      return { m, pos, order: at ? at.order : 99, seq, ovr: r.axis.rules?.memberOverrides?.[m.name], has: ctx.chars.has(String(m.cid)) };
    }).sort((a, b) => a.order - b.order);
  }
  function pvpGrid(chars) {
    const at = new Map(chars.filter(c => c.pos >= 0).map(c => [c.pos, c]));
    const cells = [];
    for (let row = 0; row < 3; row++) for (let col = 0; col < 4; col++) {
      const c = at.get(row * 4 + col);
      cells.push(`<div class="pos ${c ? 'used' : ''}">${c ? `${esc(c.m.name)}<br><small>#${c.order + 1} 出手</small>` : ''}</div>`);
    }
    return `<div class="posgrid-wrap"><div class="posgrid-head"><span>← 后排</span><span>前排 →</span></div><div class="posgrid">${cells.join('')}</div></div>`;
  }
  function pvpCard(guide, r, side, p) {
    const flip = flipOf(p, r);
    const chars = pvpChars(r, flip);
    const b = r.axis.battle;
    return `<section class="sec axis-detail">
      <div class="sec-head"><span class="tag ${side === 'attack' ? 'warn' : 'info'}">${SIDE_NAME[side]}</span><h2>${esc(short(pvpName(r)))}</h2>${statusTag(r)}
        <span class="sec-tools"><a href="${GK(guide.id)}" target="_blank">原文 →</a><button class="btn sm" data-act="pvp-flip" data-index="${r.index}">左右翻转</button></span></div>
      <div class="sec-body">
      <div class="apply-line"><small>${flip ? '已翻转：攻略图左边是前排，换成游戏的右边前排' : '按攻略图原样：最右列是前排'}${b.version === 2 ? '（旧版阵容图默认翻转，作者多写「左边是前排」）' : ''} · 看不准就对照原文图和作者说明再点</small></div>
      ${pvpGrid(chars)}
      <div class="t-wrap"><table class="t"><thead><tr><th>出手</th><th>角色</th><th>格子</th><th>技能服装顺序</th><th>装备要求</th></tr></thead><tbody>
        ${chars.map(c => {
          const ch = ctx.chars.get(String(c.m.cid));
          return `<tr><td class="nowrap">#${c.order + 1}</td><td class="nowrap">${ch ? h.pt(ch.UniqueCharId, 'sm') : ''} ${esc(c.m.name)}${c.has ? '' : ' <span class="tag bad">没有</span>'}</td>
          <td class="nowrap">${c.pos >= 0 ? cellName(c.pos) : '—'}</td>
          <td>${c.seq.length ? c.seq.map(x => `<span class="${x.own ? '' : 'bad-text'}" title="${x.own ? '' : '我没有这套'}">${esc(x.name)}${x.burst ? `<small>·爆${x.burst}</small>` : ''}</span>`).join(' → ') : `<span class="faint">${esc(c.m.skins?.[0]?.name ?? '默认服装')}（只普攻）</span>`}</td>
          <td><small>${esc(c.ovr?.reasons?.join(' · ') ?? '')}</small></td></tr>`;
        }).join('')}
      </tbody></table></div>
      ${b.desc ? `${sub('作者说明 · 配装参考')}<div class="note pre">${esc(b.desc)}</div>` : ''}
      ${r.blockers.length || r.reqs.length ? `${sub('硬性要求')}${reqList(r)}` : ''}
      ${unknownFold(r, false)}
      ${r.gaps.length ? `<details class="fold"><summary>养成差距（${r.gaps.length} 项，不影响抄）</summary><ul class="rows">${gapRows(r)}</ul></details>` : ''}
      </div>
    </section>`;
  }
  function pvpMode() {
    const st = ui();
    const guides = guidesOf('pvp');
    if (!guides.length) return emptySec('攻略库里还没有 PVP 阵容攻略。点右上角的「立即同步」。');
    const guide = guides.find(g => g.id === st.guide.pvp) ?? guides[0];
    const a = analyzed(guide, 'pvp');
    const p = pvpState(guide);
    const pick = side => a.results.find(r => r.index === p[side]) ?? null;
    const atk = pick('attack'), def = pick('defense');
    const both = atk && def;
    const side = activeSide(p), label = SIDE_NAME[side];
    const list = a.results.filter(r => sidesOf(r).includes(side));
    const overlap = both ? membersOf(atk).map(m => m.name).filter(n => membersOf(def).some(m => m.name === n)) : [];
    const applied = st.applied?.guide === guide.id && st.applied?.pvp;
    const plan = App.status?.plan;
    return `<div class="axes-bar">
        <select data-act="guide">${guides.map((g, i) => `<option value="${g.id}" ${g.id === guide.id ? 'selected' : ''}>${i === 0 ? '本期 · ' : ''}${esc(g.title)}（${when(new Date(g.updatedAt * 1000).toISOString())}更新 · ${g.axes.length} 套阵容）</option>`).join('')}</select>
      </div>
      <details class="fold"><summary>PVP 规则与操作顺序</summary><ul class="rows">${Axis.RULES.pvp.lines.map(l => rowLi(l)).join('')}</ul></details>
      <div class="pvp-slots">
        ${pvpSlot('attack', '进攻', '①', atk, p, side === 'attack')}
        ${pvpSlot('defense', '防守', '②', def, p, side === 'defense')}
        <div class="pvp-go">
          <button class="btn primary" data-act="pvp-apply" ${both ? '' : 'disabled'}>${applied ? '重新按这两套配装' : '③ 按这两套配装并同步助手'}</button>
          <small>${both ? (applied ? `已于 ${when(st.applied.at)}配装${plan?.createdAt ? ` · 计划 ${h.hhmm(plan.createdAt)}${plan.loaded ? ' · 助手已载入' : ''}` : ''}` : '两队各自配装，装备可以重复') : '进攻、防守都选好才能配装'}</small>
        </div>
      </div>
      ${overlap.length ? `<div class="alert info"><span>两套都用到：${overlap.map(esc).join('、')}。两边装备各拍各的快照，可以穿同一批：先一键穿戴防守队、保存防守阵形，再一键穿戴进攻队、保存进攻阵形。</span></div>` : ''}
      <div class="axes-layout">
        <section class="sec axis-pane"><div class="sec-head"><h2>选一套${label}阵容</h2><span class="sec-hint">${list.length} 套</span></div>
          <ul class="axis-list">${list.map(r => pvpRow(r, side, p)).join('')}</ul></section>
        <div class="axes-main">${pick(side) ? pvpCard(guide, pick(side), side, p) : emptySec(`从左边点一套${label}阵容，这里会显示站位、出手顺序、服装顺序和作者的配装说明。`)}</div>
      </div>`;
  }
  async function applyPvp(guide) {
    const p = pvpState(guide);
    const results = analyzed(guide, 'pvp').results;
    const picks = {};
    for (const [k] of SIDES) { const r = results.find(x => x.index === p[k]); if (!r) return App.toast('进攻和防守都要选一套'); picks[k] = { index: r.index, flip: flipOf(p, r) }; }
    await App.applyPvp(guide, picks);
  }

  // ---------- 战术教材：官方固定角色，不配装，进战斗后 F10 助手按场上角色认关、逐回合换位和选技能 ----------
  const tacticCache = new Map();
  function tacticOf(guide) {
    const key = `${guide.id}:${guide.updatedAt}:${ctx ? 1 : 0}`;
    if (!tacticCache.has(key)) tacticCache.set(key, Axis.tacticStages(guide, ctx));
    return tacticCache.get(key);
  }
  const tacticState = () => (ui().tactic ??= { flip: false, synced: null });
  const tacticKey = (guide, t) => `${guide.id}:${guide.updatedAt}:${t.flip ? 1 : 0}:${ui().axis[guide.id] ?? ''}`;
  let tacticSyncing = false, tacticError = '';
  async function syncTactic(guide, quiet, retried) {
    const t = tacticState(), stages = tacticOf(guide);
    const sel = stages.find(x => x.index === ui().axis[guide.id]);
    const key = tacticKey(guide, t);
    tacticSyncing = true;
    try {
      const res = await fetch('/api/tactic-guide', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ version: 1, createdAt: new Date().toISOString(), axesAt: globalThis.BD2Axes?.generatedAt ?? '', guideId: guide.id, title: guide.title, updatedAt: guide.updatedAt, flip: !!t.flip, pick: sel ? sel.no : 0, stages }),
      });
      const r = await res.json().catch(() => ({}));
      // 磁盘上的选轴数据比页面新：重新载入后再同步一次（新的关卡数据由 reloadAxes 之后重算）
      if (r.stale && !retried) { tacticSyncing = false; await reloadAxesNow(); return syncTactic(guidesOf('tactic').find(g => g.id === guide.id) ?? guide, quiet, true); }
      if (!res.ok || !r.ok) throw new Error(r.error || `HTTP ${res.status}`);
      t.synced = { key, at: new Date().toISOString() };
      tacticError = '';
      App.saveStore();
      if (!quiet) App.toast(`已把 ${stages.length} 关同步给 F10 助手`);
    } catch (error) {
      tacticError = error.message;
      if (!quiet) App.toast(`同步失败：${error.message}`);
    }
    tacticSyncing = false;
    if (App.view === 'axes' && ui().mode === 'tactic') rerender();
    else if (App.view === 'home') { App.dirty.add('home'); App.keepScroll = true; App.render(); }
  }
  // 总览页用：本期战术教材的同步状态与「一键同步」
  const tacticGuide = () => { const guides = guidesOf('tactic'); return guides.find(g => g.id === ui().guide.tactic) ?? guides[0]; };
  App.tacticStatus = () => {
    const guide = tacticGuide();
    if (!guide || !Axis || !context()) return null;
    const stages = tacticOf(guide);
    if (!stages.length) return null;
    ui().axis[guide.id] ??= stages[0].index;
    const t = tacticState();
    return { guide, stages: stages.length, synced: t.synced?.key === tacticKey(guide, t) ? t.synced.at : null, syncing: tacticSyncing, error: tacticError };
  };
  App.syncTactic = () => {
    if (!App.tacticStatus()) return App.toast('攻略库里还没有战术教材的逐回合数据');
    tacticError = '';
    return syncTactic(tacticGuide(), false);
  };
  const tacticPos = (pos, flip) => pos < 0 ? -1 : flip ? mirror(pos) : pos;
  function tacticGrid(acts, flip) {
    const at = new Map(acts.filter(a => a.pos >= 0).map(a => [tacticPos(a.pos, flip), a]));
    const cells = [];
    for (let row = 0; row < 3; row++) for (let col = 0; col < 4; col++) {
      const a = at.get(row * 4 + col);
      cells.push(`<div class="pos ${a ? 'used' : ''}">${a ? (a.pet ? petCell(a) : `${esc(a.name)}<br><small>${a.act === 'skill' ? `技${a.burst ? `·爆${a.burst}` : ''}` : actName(a)} #${a.order + 1}</small>`) : ''}</div>`);
    }
    return `<div class="posgrid-wrap"><div class="posgrid-head"><span>← 后排</span><span>前排 →</span></div><div class="posgrid">${cells.join('')}</div></div>`;
  }
  function tacticRow(x, on) {
    const bursts = x.rounds.flat().filter(a => a.burst).length;
    const tags = [`${x.rounds.length} 回合`, bursts ? `爆发 ${bursts} 次` : '', x.notes.preempt.length ? '先发制人' : '', x.notes.unresolved.length ? '有注释要手动' : ''].filter(Boolean);
    return `<li class="axis-item ${on ? 'on' : ''}" data-act="axis" data-index="${x.index}">
      <div class="grow"><div><b>第 ${x.no} 关</b> ${esc(x.members.map(m => m.name).join('、'))}</div>
      <small>${tags.map(t => `<span class="tag ${t === '有注释要手动' ? 'warn' : ''}">${esc(t)}</span>`).join(' ')}</small></div></li>`;
  }
  function tacticDetail(guide, x, flip) {
    const st = ui();
    const key = `${guide.id}:t${x.index}`;
    const pick = Math.max(0, Math.min(x.rounds.length - 1, st.round[key] ?? 0));
    const cols = x.members;
    const pets = petsOf(x.rounds);
    const rows = x.rounds.map((acts, r) => {
      const cellsHtml = cols.map(m => {
        const a = acts.find(y => y.cid === m.cid);
        if (!a) return '<td class="faint">—</td>';
        return `<td>${a.act === 'skill' ? `<b>技</b>${a.burst ? ` <span class="tag accent">爆${a.burst}</span>` : ''}` : `<small>${actName(a)}</small>`}<br><small class="faint">#${a.order + 1} · ${esc(cellName(tacticPos(a.pos, flip)))}</small></td>`;
      }).join('');
      const notes = x.notes.rounds[r]?.notes ?? [];
      return `<tr data-act="round" data-key="${key}" data-round="${r}" class="${pick === r ? 'on' : ''}"><td class="nowrap">${r + 1}<br><small class="faint">游戏第 ${r * 2 + 1} 回合</small></td>${cellsHtml}${pets.map(n => petTd(acts, n)).join('')}<td><small>${notes.map(esc).join('<br>')}</small></td></tr>`;
    }).join('');
    const acts = x.rounds[pick] ?? [];
    const extra = [...x.notes.general, ...x.notes.unresolved.map(u => `没认出是谁，请手动处理：${u}`)];
    return `<section class="sec axis-detail">
      <div class="sec-head"><h2>第 ${x.no} 关 · ${esc(x.members.map(m => m.name).join('、'))}</h2><span class="sec-tools"><a href="${GK(guide.id)}" target="_blank">原文 →</a></span></div>
      <div class="sec-body">
      <div class="note">不用配装：进这一关后按 F10（会自动切到「战斗」页），点「按攻略调整本回合」。助手按场上角色认出是第 ${x.no} 关，换到本回合站位，选好技能 / 击退 / 普攻和爆发，排好出手顺序；核对后自己点「开始」。每到我方回合点一次。</div>
      ${x.notes.preempt.length ? `<div class="note">先发制人：${x.notes.preempt.map(p => `<b>${esc(p.name)}</b>`).join('、')}（第 1 回合 F10 点「按攻略调整本回合」会先换位并替你开，动画放完再点一次选技能；没开成就手动点左侧头像 → 技能右边「先发制人」下的小开关）</div>` : ''}
      ${sub('逐回合', '我方在游戏第 1、3、5… 回合行动；点一行看站位')}
      <div class="t-wrap"><table class="t timeline"><thead><tr><th>回合</th>${cols.map(m => `<th>${esc(m.name)}<br><small class="faint">${esc(m.skin)}</small></th>`).join('')}${pets.map(n => `<th><small>召唤物</small><br>${esc(n)}</th>`).join('')}<th>注释</th></tr></thead><tbody>${rows}</tbody></table></div>
      <div class="posblock">${sub(`第 ${pick + 1} 回合站位`, flip ? '已左右翻转' : '按攻略图原样：最右列是前排')}${tacticGrid(acts, flip)}</div>
      ${extra.length ? `${sub('作者说明')}<ul class="rows">${extra.map(t => rowLi(t)).join('')}</ul>` : ''}
      </div>
    </section>`;
  }
  function tacticMode() {
    const st = ui();
    const guides = guidesOf('tactic');
    if (!guides.length) return emptySec('攻略库里还没有战术教材攻略。点右上角的「立即同步」。');
    const guide = guides.find(g => g.id === st.guide.tactic) ?? guides[0];
    const stages = tacticOf(guide);
    if (!stages.length) return emptySec('这篇攻略没有逐回合排轴数据。');
    const t = tacticState();
    const sel = stages.find(x => x.index === st.axis[guide.id]) ?? stages[0];
    if (st.axis[guide.id] !== sel.index) st.axis[guide.id] = sel.index;
    const synced = t.synced?.key === tacticKey(guide, t);
    if (!synced && !tacticSyncing && !tacticError) setTimeout(() => syncTactic(guide, true), 0);
    const helper = App.status?.assistant;
    const seen = helper?.tactic ? ` · 助手：${esc(helper.tactic)}` : helper?.battleStatus ? ` · 助手：${esc(helper.battleStatus)}` : '';
    return `<div class="axes-bar">
        <select data-act="guide">${guides.map((g, i) => `<option value="${g.id}" ${g.id === guide.id ? 'selected' : ''}>${i === 0 ? '本期 · ' : ''}${esc(g.title)}（${when(new Date(g.updatedAt * 1000).toISOString())}更新 · ${g.axes.length} 关）</option>`).join('')}</select>
        <small>${synced ? `已于 ${when(t.synced.at)}同步 ${stages.length} 关，进战斗后助手自动认关` : tacticError ? `<span class="t-bad">同步失败：${esc(tacticError)}</span>` : '正在同步…'}${seen}</small>
        <span class="axes-bar-tools"><button class="btn" data-act="tactic-flip">左右翻转</button>
        <button class="btn primary" data-act="tactic-sync" ${tacticSyncing ? 'disabled' : ''}>${synced ? '重新同步给 F10 助手' : '同步全部关卡给 F10 助手'}</button></span>
      </div>
      <details class="fold"><summary>战术教材规则与操作</summary><ul class="rows">${Axis.RULES.tactic.lines.map(l => rowLi(l)).join('')}</ul></details>
      <div class="axes-layout">
        <section class="sec axis-pane"><div class="sec-head"><h2>关卡</h2><span class="sec-hint">${stages.length} 关</span></div>
          <ul class="axis-list">${stages.map(x => tacticRow(x, x === sel)).join('')}</ul></section>
        <div class="axes-main">${tacticDetail(guide, sel, !!t.flip)}</div>
      </div>`;
  }

  // ---------- 渲染：塔 / 恶魔城（文字规则 + 账号检查） ----------
  function rules(key) {
    const r = Axis.RULES[key];
    return `<section class="sec"><div class="sec-head"><h2>${esc(r.name)} 规则</h2><span class="sec-tools"><a href="${GK(r.src)}" target="_blank">来源攻略 →</a></span></div>
      <ul class="rows">${r.lines.map(l => rowLi(l)).join('')}</ul></section>`;
  }
  function tower() {
    const list = Axis.towerStart(ctx);
    return `<div class="axes-main">${rules('tower')}
      <section class="sec"><div class="sec-head"><h2>开局 T0</h2><span class="sec-hint">至少有一个</span></div>
        <ul class="rows">${list.map(t => rowLi(t.label, t.own ? `+${t.level} · 技能潜能 ${t.pot}` : '没有这套服装', `<span class="tag ${t.own ? 'good' : 'bad'}">${t.own ? '有' : '没有'}</span>`)).join('')}</ul>
        ${list.some(t => t.own) ? '' : '<div class="note">三个 T0 都没有：救赎之塔开局建议重开，直到刷到其中一个。</div>'}</section></div>`;
  }
  function castle() {
    const list = Axis.supportResist(ctx);
    return `<div class="axes-main">${rules('castle')}
      <section class="sec"><div class="sec-head"><h2>欲望之塔 70 层后：辅助 90% 物抗或魔抗</h2><span class="sec-hint">当前装备口径</span></div>
        <ul class="rows">${list.map(s => rowLi(s.name, `物抗 ${s.pdef.toFixed(0)}% · 魔抗 ${s.mdef.toFixed(0)}%`, `<span class="tag ${s.ok ? 'good' : 'bad'}">${s.ok ? '达标' : '不足'}</span>`)).join('')}</ul></section></div>`;
  }

  App.register('axes', {
    render(el, param) {
      const st = ui();
      if (param && TABS.some(([k]) => k === param)) st.mode = param;
      const head = sub => `<div class="ph"><div class="ph-titles"><h1>配队 · 选轴</h1><p class="ph-sub">${sub}</p></div>
        <div class="ph-actions"><span class="sync-slot">${syncButton()}</span></div></div>`;
      if (!Axis || !globalThis.BD2Axes) {
        el.innerHTML = `${head(syncText())}${syncAlerts()}<div class="alert warn"><b>还没有选轴数据</b><span>captures/guides/axes.js 不存在。点右上角「立即同步」，或运行 <code>node tools/guide-sync.mjs</code>。</span></div>`;
        return;
      }
      context();
      if (!TABS.some(([k]) => k === st.mode)) st.mode = 'fiend';
      const body = ['tower', 'castle'].includes(st.mode) ? { tower, castle }[st.mode]() : st.mode === 'pvp' ? pvpMode() : st.mode === 'tactic' ? tacticMode() : battleMode(st.mode);
      el.innerHTML = `${head(syncText())}${syncAlerts()}
        <nav class="subtabs" role="tablist">${TABS.map(([k, label]) => `<a href="#axes/${k}" role="tab" tabindex="0" class="${st.mode === k ? 'on' : ''}">${label}${guidesOf(k).length ? `<span class="count">${guidesOf(k)[0].axes.length}</span>` : ''}</a>`).join('')}</nav>
        ${body}
        <footer class="page-foot"><details><summary>判定规则与数据来源</summary><div class="foot-body">
          <div>按账号快照检查每条攻略轴能不能抄，只看 SP / CD：按我的破度和已点的减费 / 减 CD 潜能逐回合重算，差一点都算抄不了；缺角色、缺服装排在最后；破度、潜能、面板、抗性比作者低照样推荐，只标成养成差距。</div>
          <div>选中后一键配装，F10 助手负责上阵、穿戴和战斗中换位。选轴数据来自 captures/guides/axes.js（tools/guide-axes.mjs 生成），判定逻辑在 bd2-axis.js。</div>
        </div></details></footer>`;
    },
    action(name, act) {
      const st = ui();
      if (name === 'sync') {
        if (sync.phase !== 'idle') return;
        syncStart(Date.now() - 2000);
        fetch('/api/guide-sync', { method: 'POST' }).then(r => r.json()).then(r => {
          if (r.ok) return;
          if (/已经在同步/.test(r.error ?? '')) { sync.since = Date.now() - 10 * 60 * 1000; return; }   // 已有一轮在跑：跟着它的进度
          sync.result = { ok: false, text: r.error || '没能开始同步' }; syncEnd();
          App.showScriptError('攻略库同步没能开始', { error: sync.result.text, log: App.status?.guideSync?.log });
        }).catch(() => { sync.result = { ok: false, text: '本地服务没有响应' }; syncEnd(); });
        return;
      }
      if (name === 'axis') { const guide = currentGuide(); st.axis[guide.id] = Number(act.dataset.index); App.saveStore(); return rerender(); }
      if (name === 'round') { const k = act.dataset.key, r = Number(act.dataset.round); st.round[k] = st.round[k] === r ? -1 : r; return rerender(); }
      if (name === 'pvp-side') { pvpState(currentGuide()).side = act.dataset.side; App.saveStore(); return rerender(); }
      if (name === 'pvp-pick') {
        const p = pvpState(currentGuide()), side = activeSide(p);
        const first = p[side] == null;
        p[side] = Number(act.dataset.index);
        // 第一次选好进攻后，若防守还没选，自动切到防守
        const other = side === 'attack' ? 'defense' : 'attack';
        p.side = first && p[other] == null ? other : side;
        App.saveStore(); return rerender();
      }
      if (name === 'pvp-flip') {
        const guide = currentGuide(), p = pvpState(guide);
        const r = analyzed(guide, 'pvp').results.find(x => x.index === Number(act.dataset.index));
        if (r) { p.flip[r.index] = !flipOf(p, r); App.saveStore(); }
        return rerender();
      }
      if (name === 'pvp-apply') return void applyPvp(currentGuide());
      if (name === 'tactic-sync') { tacticError = ''; return void syncTactic(currentGuide(), false); }
      if (name === 'tactic-flip') { const t = tacticState(); t.flip = !t.flip; App.saveStore(); return rerender(); }
      if (name === 'apply') {
        const guide = currentGuide();
        const result = analyzed(guide, st.mode).results.find(r => r.index === Number(act.dataset.index));
        if (result) apply(guide, result);
      }
    },
  });
  function currentGuide() { const st = ui(); const list = guidesOf(st.mode); return list.find(g => g.id === st.guide[st.mode]) ?? list[0]; }
  function rerender() { App.dirty.add('axes'); App.keepScroll = true; App.render(); }
  document.addEventListener('change', event => {
    const sel = event.target.closest('[data-act="guide"]');
    if (!sel || App.view !== 'axes') return;
    ui().guide[ui().mode] = Number(sel.value);
    App.saveStore();
    rerender();
  });
})();
