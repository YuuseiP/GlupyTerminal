// 「末日之书」页：一键穿戴（doomLoadout → doom-plan.json，F10 助手穿）、锻造清单（bd2-craft.js）、上场阵容与规则（bd2-axis.js）
// 原 v5「装备 → 末日之书」与「配队 → 末日之书」合并成一页，子标签：#doom（穿戴计划）/ #doom/craft / #doom/lineup
(function () {
  'use strict';
  const h = App.h;
  const { esc, big } = h;
  const Craft = globalThis.BD2Craft;
  const Axis = globalThis.BD2Axis;
  const GK = id => `https://www.gamekee.com/zsca2/${id}.html`;
  const ui = { basis: 'mean', fillGrade: 3 };

  function craftPlan(a) {
    const key = `${ui.basis}|${ui.fillGrade}`;
    if (App._craftFor !== a || App._craftKey !== key) {
      App._craftFor = a; App._craftKey = key;
      App._craft = Craft.plan(App.snapshot, a.doom, { basis: ui.basis, fillGrade: ui.fillGrade });
    }
    return App._craft;
  }

  // ---------- 骨架件 ----------
  const sec = (title, hint, body, { tools = '', flush = false } = {}) => `<section class="sec"><div class="sec-head"><h2>${title}</h2>${hint ? `<span class="sec-hint">${hint}</span>` : ''}${tools ? `<span class="sec-tools">${tools}</span>` : ''}</div><div class="sec-body${flush ? ' flush' : ''}">${body}</div></section>`;
  const fold = (title, body) => `<details class="sec sec-fold"><summary>${title}</summary><div class="doom-scroll">${body}</div></details>`;
  const table = (head, rows) => `<div class="doom-scroll"><table class="t"><thead><tr>${head}</tr></thead><tbody>${rows}</tbody></table></div>`;
  const empty = (title, text) => `<div><div class="empty"><b>${title}</b>${text}</div></div>`;
  const fig = (label, value, unit = '', cls = '', note = '') => `<div class="fig ${cls}"><span>${label}</span><b>${value}${unit ? `<small>${unit}</small>` : ''}</b>${note ? `<small class="fig-note">${note}</small>` : ''}</div>`;
  const foot = (summary, body) => `<footer class="page-foot"><details><summary>${summary}</summary><div class="foot-body">${body}</div></details></footer>`;
  const head = (sub, actions = '') => `<div class="ph"><div class="ph-titles"><h1>末日之书</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${actions}</div></div>`;

  function tabs(active, a) {
    let crafts = '';
    try { const p = craftPlan(a); crafts = p.totals.crafts ? big(p.totals.crafts) : ''; } catch { }
    const list = [['plan', '穿戴计划', a.doom.short || ''], ['craft', '锻造清单', crafts], ['lineup', '上场阵容与规则', '']];
    return `<nav class="subtabs">${list.map(([key, label, n]) => `<a role="tab" tabindex="0" href="#doom${key === 'plan' ? '' : `/${key}`}" class="${key === active ? 'on' : ''}">${label}<span class="count">${n}</span></a>`).join('')}</nav>`;
  }

  // ---------- 穿戴计划 ----------
  function plan(a) {
    const d = a.doom;
    const pushed = App.store.doomPushed;
    const slotsCell = slots => `<span class="slots">${slots.map(item => `<span class="slot-cell">${h.gi(item, 'sm')}<span class="mark ${item ? '' : 'none'}">${item ? (item.Grade <= 2 ? '低' : '') : '缺'}</span></span>`).join('')}</span>`;
    const rest = d.members.filter(m => !m.carry);
    const lacking = rest.filter(m => m.empty).sort((x, y) => y.empty - x.empty);
    const carryNote = c => {
      const worn = (App.snapshot.gear ?? []).filter(g => g.owner === c.instance).length;
      const parts = [c.costume ? `「${esc(c.costume)}」 +${c.level}` : '', c.doomTier ? `末日 ${esc(c.doomTier)}` : '', c.role === 'magic' ? '魔法' : c.role === 'hp' ? '生命 c' : c.role ? '物理' : ''];
      return parts.filter(Boolean).join(' · ') + (c.exact && worn >= 3 && c.gain != null ? `<br><span class="doom-gain">比外面穿的那套伤害 ${c.gain >= 0 ? '+' : ''}${Math.round(c.gain * 100)}%</span>` : '');
    };
    const sub = pushed ? `已于 ${h.when(pushed)}同步给 F10 助手；进游戏先进一次末日之书界面，再按 F10 →「穿戴」页确认。` : '全员穿满拿支援 bonus，4 个 C 位按伤害精配，同步给 F10 助手穿上。';
    const actions = `<button class="btn primary" data-act="doom-push">${pushed ? '重新同步末日穿戴给 F10 助手' : '一键穿戴：同步给 F10 助手'}</button>`;
    const answer = `<div class="answer">${fig('需要锻造', d.craft, '件', d.craft ? 'warn' : 'good', '缺口')}${fig('全员穿满', d.characters, '名')}${fig('C 位精配', d.carries.length, '名')}${fig('N / R 格', d.lowGrade, '格', d.lowGrade ? 'warn' : 'good', '可换锻造 SR')}${d.support != null ? fig('支援 bonus', `+${d.support.toFixed(2)}%`, '', '', '装备那部分') : ''}</div>`;
    const alerts = lacking.length ? `<div class="alert warn"><b>还有 ${lacking.length} 人没穿满</b><span>${lacking.slice(0, 16).map(m => `${esc(m.name)}（缺 ${m.empty}）`).join('、')}${lacking.length > 16 ? ' 等' : ''}</span></div>` : '';
    const main = `${sec('要造多少件', '每部位：角色数 − 能穿的装备（本人专武 + 通用装备）', table('<th>部位</th><th class="num">需要锻造</th><th class="num">主 C</th><th class="num">本人专武</th><th class="num">通用装备</th><th class="num">N / R</th><th class="num">库存</th><th class="num">没用上</th><th class="num">留作垫位</th>',
      d.perSlot.map(s => `<tr><td><b>${esc(s.slot)}</b></td>
        <td class="num">${s.short ? `<span class="tag bad">${s.short} 件</span>` : '<span class="tag good">0</span>'}</td>
        <td class="num">${s.carry}</td><td class="num">${s.exclusive}</td><td class="num">${s.generic}</td><td class="num">${s.lowGrade || '<span class="faint">0</span>'}</td>
        <td class="num">${s.pool}</td><td class="num">${s.spare}</td><td class="num">${s.reserve ?? '<span class="faint">—</span>'}</td></tr>`).join('')), { flush: true, tools: '<a class="btn sm" href="#doom/craft">看锻造清单</a>' })}
      ${sec('C 位 · 伤害最大化', '第三排 4C，先于其他人从全部装备里挑', table('<th>角色</th><th>武器 · 盔甲 · 头盔 · 饰品 · 手部</th><th class="num">伤害指数</th>',
      d.carries.map(c => `<tr><td>${h.who(c.uid, carryNote(c))}</td><td>${slotsCell(c.gear)}</td>
        <td class="num">${c.exact ? big(Math.round(c.dmg)) : '<small class="faint">缺面板，按评分</small>'}</td></tr>`).join('') || '<tr><td colspan="3" class="faint">没有拥有的输出服装</td></tr>'), { flush: true })}
      ${fold(`其余 ${rest.length} 人 · 全员配对明细`, table('<th>角色</th><th class="num">服装</th><th>武器 · 盔甲 · 头盔 · 饰品 · 手部</th><th class="num">装备分</th>',
      rest.map(m => `<tr><td>${h.who(m.uid)}</td><td class="num">${m.costumes}</td><td>${slotsCell(m.slots)}</td><td class="num">${d.realScore ? m.score.toLocaleString() : '<small class="faint">—</small>'}</td></tr>`).join('')))}`;
    return `${head(sub, actions)}${tabs('plan', a)}${answer}${alerts}<div class="layout single"><div class="layout-main">${main}</div></div>
      ${foot('得分规则与说明', `<div>末日之书得分 = 实际伤害 ×（1 + 支援 bonus）。支援 bonus 算<b>所有角色</b>（含没上场的）：每套支援服装计一次该角色的战力 × 0.001%，装备在战力里只看装备分，所以每人每部位都要穿一件，服装多的人穿好的；末日里的穿戴和外面互相独立，随便穿不影响外面。</div>
        <div>缺口建议锻造 SR 强化到 +9 垫上（609881）；按配方算次数和材料见「锻造清单」。C 位挑第三排 4C（wiki 末日梯度最高的输出服装）；其余人专武给本人，评分高的通用装备给先挑的人。</div>
        <div>C 位伤害按末日规则估算：boss 无抗性、不吃属性伤害，按满暴击（含海伦娜暴击 ${d.critBuff}%，末日减半）算攻击 / 魔法力 × 爆伤，暴击溢出按游戏规则转爆伤。</div>
        <div>${d.realScore ? '装备分照游戏战力公式算：强化等级查强化表、每个精炼位查精炼表（快照 economy），强化和精炼占比很大，+9 的 SR 顶级（343）就高过没强化的 UR 高级（321）。' : '这份快照没有强化 / 精炼表（采集器太旧），其余角色先用 品阶 › 品质 › 专武 › 强化等级 › 精炼分 排序代替。'}「没用上」主要是别人的专武（只有本人能穿）；没用上的 SR 以上通用装备按装备分每部位留前 ${a.settings.doomSpare} 件作「留作垫位」（设置里可改），新角色来了直接穿，只留不投入，其余才进分解。</div>`)}`;
  }

  const n = v => Number.isFinite(v) ? big(v) : '—';
  const pct = p => `${p >= .1 ? Math.round(p * 100) : +(p * 100).toFixed(p >= .01 ? 1 : 2)}%`;
  const QCLS = ['', 'info', 'accent', 'warn'];
  const craftIcon = r => {
    const w = r.items[0] ?? r.unknownItems[0] ?? r.recipe.rewards.slice().sort((x, y) => x.quality - y.quality)[0];
    return w ? h.gi({ Id: w.refId ?? w.Id, name: w.name, Grade: w.grade ?? r.grade, QualityType: Math.max(0, w.quality ?? 0), PrivateUniqueCharId: w.exclusive ?? 0 }, 'sm', { click: false }) : '';
  };

  // 制作进度：F10 助手写 captures/account/craft-status.json；进这页读一次，停留时 5 秒一次
  let cstat = null, cstatLoading = false;
  async function loadCraftStatus() {
    if (cstatLoading) return;
    cstatLoading = true;
    try {
      const r = await fetch(`/captures/account/craft-status.json?at=${Date.now()}`, { cache: 'no-store' });
      cstat = r.ok ? await r.json() : null;
    } catch { /* 本地服务没响应：保留上次读到的 */ }
    cstatLoading = false;
  }
  let cstatAt = 0;
  async function refreshCraftStatus() {
    const before = JSON.stringify(cstat);
    cstatAt = Date.now();
    await loadCraftStatus();
    if (JSON.stringify(cstat) !== before && App.view === 'doom' && App.param === 'craft') { App.dirty.add('doom'); App.keepScroll = true; App.render(); }
  }
  setInterval(() => { if (App.view === 'doom' && App.param === 'craft') refreshCraftStatus(); }, 5000);
  function craftStatusSec() {
    const s = cstat;
    if (!s || s.kind !== 'craft-status') return '';
    // 助手手上是「珍藏集 → 补装备图鉴」的计划：进度在那一页看，在这里同步会换成锻造清单
    if (s.mode === 'codex') return sec('制作进度', '', '<p class="doom-state">游戏里现在是<a href="#collection/craft">补装备图鉴</a>的计划；在这里同步会换成锻造清单。</p>');
    const items = Array.isArray(s.items) ? s.items : [];
    const log = Array.isArray(s.log) ? s.log.slice(-10).reverse() : [];
    const state = s.running ? '<span class="tag info">进行中</span>' : `<span class="tag ${s.level === 2 ? 'bad' : s.level === 1 ? 'warn' : ''}">${esc(s.message || '未在制作')}</span>`;
    const msg = s.running && s.message ? ` <small class="${s.level === 2 ? 'bad-text' : 'faint'}">${esc(s.message)}</small>` : '';
    const cp = App.store.craftPushed;
    const stale = s.planCreatedAt && cp && s.planCreatedAt !== cp
      ? `<div class="alert warn"><b>计划已过期</b><span>游戏里助手用的是旧计划（同步于 ${h.when(s.planCreatedAt)}），重新同步后它下次开始时按新计划从头算。</span></div>` : '';
    return `${stale}${sec('制作进度', `F10 助手更新于 ${h.when(s.at)}`, `<p class="doom-state">${state}${msg}</p>
      ${items.length ? `<table class="t"><thead><tr><th>配方</th><th class="num">已做 / 计划</th></tr></thead><tbody>${items.map(i => `<tr><td><b>${esc(i.name ?? i.recipeId)}</b></td><td class="num">${esc(i.made ?? 0)} / ${esc(i.want ?? 0)}</td></tr>`).join('')}</tbody></table>` : ''}
      ${log.length ? `<details class="doom-log" open><summary>最近日志（${log.length} 行）</summary><ul class="side-list">${log.map(l => `<li>${esc(typeof l === 'string' ? l : JSON.stringify(l))}</li>`).join('')}</ul></details>` : ''}`)}`;
  }
  async function pushCraft() {
    const a = App.analysis;
    if (!a) return App.toast('还没有分析结果');
    if (await App.staleBlock('同步锻造清单')) return;
    const p = craftPlan(a);
    const items = p.rows.filter(r => r.crafts > 0 && Number.isFinite(r.crafts)).map(r => ({ recipeId: r.recipe.id, name: r.name, grade: r.grade, slot: r.slot, crafts: r.crafts }));
    if (!items.length) return App.toast('没有要做的锻造');
    try {
      const body = { kind: 'craft-plan', createdAt: new Date().toISOString(), basis: p.basis, items };
      const reply = await fetch('/api/craft-plan', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json());
      if (!reply.ok) throw new Error(reply.error);
      App.store.craftPushed = body.createdAt; App.store.craftMode = 'plan';
      App.saveStore();
      App.toast('已同步：进游戏在 F10「养成」页点「开始制作」');
      App.dirty.add('doom'); App.keepScroll = true; App.render();
    } catch (error) { App.toast(`锻造清单同步失败：${error.message}（格鲁菲终端需更新）`); }
  }

  function craft(a) {
    const p = craftPlan(a);
    const t = p.totals;
    const seg = (act, cur, list) => `<span class="doom-seg">${list.map(([v, label]) => `<button class="btn sm" data-act="${act}" data-v="${v}" aria-pressed="${String(cur) === String(v)}">${label}</button>`).join('')}</span>`;
    const basisCtl = `<div class="fgroup"><header><h3>计算口径</h3><small>改了立刻重算</small></header>
        <div class="frow"><div class="f-label">次数按</div><div class="f-ctl">${seg('craft-basis', ui.basis, Object.entries(Craft.BASIS))}</div></div>
        <div class="frow"><div class="f-label">末日空格补位用</div><div class="f-ctl">${seg('craft-fill', ui.fillGrade, [[3, 'SR'], [4, 'UR']])}</div></div></div>`;
    const cpushed = App.store.craftMode === 'codex' ? '' : App.store.craftPushed;
    const pushItems = p.rows.filter(r => r.crafts > 0 && Number.isFinite(r.crafts));
    const actions = `<button class="btn primary" data-act="craft-push" ${pushItems.length ? '' : 'disabled title="没有要做的锻造"'}>${cpushed ? '重新同步给 F10 助手制作' : '同步给 F10 助手制作'}</button>`;
    const sub = cpushed ? `已于 ${h.when(cpushed)}同步；F10 助手按计划逐个点游戏制作界面的「制作」，材料不够就停。` : '珍藏集缺口 + 末日空格，算每件装备至少搓几次，材料对比库存。';
    if (!p.rows.length && !p.uncraftable.length) return `${head(sub, actions)}${tabs('craft', a)}<div class="layout single"><div class="layout-main">${sec('锻造清单', '', empty(esc(p.reason || '没有要锻造的。'), '珍藏集装备已收齐、末日之书也全员穿满了。'), { flush: true })}</div></div>`;
    const alerts = p.full ? '' : `<div class="alert warn"><b>出率没采全</b><span>当前快照（采集器 ${esc(p.generator || '旧版')}）只带了 UR 传说的出率（5%），其他缺口先列在下面不计次数；采集器 1.3.4 会导出全部配方，装好新插件后重开游戏会自动补全。</span></div>`;
    const answer = `<div class="answer">${fig('锻造', n(t.crafts), '次', t.crafts ? 'warn' : 'good', esc(p.basisName))}${fig('补珍藏集', n(t.collect), '次', '', `缺 ${t.craftable} 件`)}${fig('补末日空格', n(t.doom), '次', '', `共 ${t.doomShort} 格`)}${fig('材料', t.short ? `${t.short} 种不够` : '够', '', t.short ? 'bad' : 'good', `够计划的 ${Math.floor(t.coverage * 100)}%`)}${t.partial ? fig('概率待采集', t.partial, '件', 'warn') : ''}${t.uncraftable ? fig('不能锻造', t.uncraftable, '件') : ''}</div>`;

    const qChip = (i, known = true) => `<span class="opt ${known ? '' : 'empty'}" title="${esc(i.name)}"><span class="tag ${QCLS[i.quality] ?? ''} doom-q">${esc(Craft.QUALITY[i.quality] ?? '?')}</span>${known ? pct(i.prob) : '?'}</span>`;
    const recipeRow = r => `<tr>
        <td><span class="who">${craftIcon(r)}<span><b>${esc(r.name)}</b><br><small>${esc(Craft.GRADE[r.grade] ?? '?')} · ${esc(Craft.SLOT[r.slot] ?? '?')}${r.recipe.talentLevel ? ` · 锻造天赋 ${r.recipe.talentLevel}` : ''}</small></span></span></td>
        <td><span class="opts">${r.items.map(i => qChip(i)).join('')}${r.unknownItems.map(i => qChip(i, false)).join('')}${!r.items.length && !r.unknownItems.length ? '<small class="faint">珍藏集已齐</small>' : ''}</span></td>
        <td class="num">${r.items.length || r.unknownItems.length ? n(r.min) : '<span class="faint">—</span>'}</td>
        <td class="num">${r.items.length ? `${n(r.mean)}${r.partial ? '+' : ''}` : '<span class="faint">—</span>'}</td>
        <td class="num">${r.items.length ? n(r.p90) : '<span class="faint">—</span>'}</td>
        <td class="num">${r.doom ? `<span class="tag warn">+${r.doom}</span>` : '<span class="faint">0</span>'}</td>
        <td class="num">${r.crafts ? `<b>${n(r.crafts)}</b>` : '<small class="faint">待采集</small>'}</td>
        <td><small>${r.crafts ? r.recipe.costs.map(c => `${esc(c.name)}×${big(c.Count * r.crafts)}`).join('<br>') : `单次：${r.recipe.costs.map(c => `${esc(c.name)}×${c.Count}`).join('、')}`}</small></td></tr>`;

    const slotRows = p.slots.filter(s => s.short || s.fromCollect).map(s => `<tr><td><b>${esc(s.slot)}</b></td><td class="num">${s.short || '<span class="faint">0</span>'}</td>
        <td class="num">${n(s.fromCollect)}</td><td class="num">${s.extra ? `<span class="tag warn">${s.extra}</span>` : '<span class="tag good">0</span>'}</td>
        <td>${s.filler ? esc(s.filler) : s.extra ? '<span class="tag bad">找不到补位配方</span>' : '<span class="faint">—</span>'}</td></tr>`).join('');

    const matRow = m => {
      const al = m.alchemy;
      const alText = !m.short ? '<span class="faint">—</span>' : !p.hasAlchemy ? '<small class="faint">旧快照没有炼金表</small>' : !al?.possible ? '<small class="faint">没有炼金配方</small>'
        : al.made ? `<span class="tag good">${big(al.made)}</span><br><small>${al.steps.map(s => `${esc(s.result)} 炼 ${big(s.runs)} 次（${s.costs.map(c => `${esc(c.name)}×${big(c.Count)}`).join('、')}）`).join('<br>')}</small>` : '<small class="faint">原料也不够</small>';
      return `<tr><td><b>${esc(m.name)}</b></td>
        <td class="num">${big(m.need)}<br><small class="faint">珍藏集 ${big(m.collect)} · 末日 ${big(m.doom)}</small></td>
        <td class="num">${big(m.have)}</td>
        <td class="num">${m.short ? `<span class="tag warn">缺 ${big(m.short)}</span>` : '<span class="tag good">够</span>'}</td>
        <td>${alText}</td>
        <td class="num">${m.deficit ? `<span class="tag bad">${big(m.deficit)}</span>` : m.short ? '<span class="tag good">补得上</span>' : '<span class="faint">0</span>'}</td></tr>`;
    };

    const unknown = p.unknown.length ? fold(`概率待采集的锻造缺口 ${p.unknown.length} 件（旧快照没有这些配方）`, `<div class="doom-chips">${p.unknown.map(i => `<span class="tag">${esc(Craft.GRADE[i.grade] ?? '')} ${esc(i.name)}</span>`).join('')}</div>`) : '';
    const bySource = new Map();
    for (const i of p.uncraftable) { const k = i.sources[0] ?? '途径不明'; if (!bySource.has(k)) bySource.set(k, []); bySource.get(k).push(i); }
    const uncraftable = p.uncraftable.length ? fold(`不能锻造的缺口 ${p.uncraftable.length} 件（${[...bySource].map(([k, v]) => `${esc(k)} ${v.length}`).join('、')}）`,
      [...bySource].map(([k, v]) => `<h3>${esc(k)} <span class="sec-hint">${v.length} 件</span></h3><div class="doom-chips">${v.map(i => h.gi({ Id: i.refId, name: i.name, Grade: i.grade, QualityType: Math.max(0, i.quality ?? 0), PrivateUniqueCharId: i.exclusive }, 'sm', { click: false })).join('')}</div>`).join('')) : '';

    const main = `${sec('每件装备至少搓几次', '「保底」= 缺几种就至少几次；「期望」「九成把握」按不等概率集卡算', table('<th>装备（配方）</th><th>珍藏集缺的品质 · 出率</th><th class="num">保底</th><th class="num">期望</th><th class="num">九成把握</th><th class="num">末日补位</th><th class="num">计划搓</th><th>材料</th>',
        p.rows.map(recipeRow).join('') || '<tr><td colspan="8" class="faint">没有能锻造补上的缺口</td></tr>'), { flush: true })}
      ${unknown}
      ${slotRows ? sec('末日之书空格', `每部位空格 − 补珍藏集顺带搓出的同部位装备 = 还要另搓；补位按 ${ui.fillGrade === 4 ? 'UR（评分更高但更贵）' : 'SR（〔609881〕强化到 +9 垫上）'}`, table('<th>部位</th><th class="num">空格</th><th class="num">补珍藏集顺带</th><th class="num">还要另搓</th><th>补位配方</th>', slotRows), { flush: true }) : ''}
      ${sec('材料对比库存', '需要 = 计划搓的次数 × 单次材料；不够的先看能不能用现有原料炼金补', p.materials.length ? table('<th>材料</th><th class="num">需要</th><th class="num">库存</th><th class="num">差额</th><th>炼金可补</th><th class="num">仍缺</th>', p.materials.map(matRow).join('')) : empty('不需要任何材料。', ''), { flush: true })}
      ${uncraftable}`;
    const side = `${basisCtl}${craftStatusSec()}`;
    return `${head(sub, actions)}${tabs('craft', a)}${answer}${alerts}<div class="layout"><div class="layout-main">${main}</div><div class="layout-side">${side}</div></div>
      ${foot('说明与数据来源', `<div>F10 助手按这份计划调游戏制作界面自己的「制作」按钮逐个做，只花材料，材料不够就停；炼金不会自动做，「炼金可补」的要先自己炼。</div>
        <div>珍藏集装备拿到一次就登记（只增不减），补珍藏集搓出来的重复件可以分解；末日空格要的那几件留着、强化到 +9 再穿。「期望」是平均要搓的次数，运气差时会多不少，想稳一点切到「九成把握」。锻造天赋没到传说的配方出不了传说，表里按已解锁算。</div>
        <div>配方 / 出率 / 材料都来自游戏表（采集器 ${esc(p.generator || '?')}，${p.full ? '全部锻造配方' : '只有 UR 传说'}）。${p.errors.length ? `采集时的问题：${esc(p.errors.join('；'))}` : ''}${!p.hasAlchemy ? '快照里还没有炼金表（采集器 1.3.4 起），「仍缺」暂时没扣掉能用原料炼出来的部分。' : ''}</div>`)}`;
  }

  // ---------- 上场阵容与规则（wiki 末日梯度 + 攻略规则） ----------
  function lineup(a) {
    const ctx = App.axisContext?.();
    if (!Axis || !ctx) return `${head('第三排 4C、第二排 7 连击位、第一排 9 辅助。')}${tabs('lineup', a)}<div class="layout single"><div class="layout-main">${sec('上场阵容', '', empty('还没有选轴数据（captures/guides/axes.js）。', '先在「配队」页点「立即同步」。'), { flush: true })}</div></div>`;
    const r = Axis.RULES.doom;
    const line = c => {
      const ch = ctx.chars.get(String(c.row[15]));
      return `<li>${ch ? h.pt(ch.UniqueCharId, 'sm') : '<span></span>'}<div><span class="r-title">${esc(c.who)} 「${esc(c.skin)}」 +${c.level}</span><span class="r-sub">末日 ${esc(c.row[8] || '—')} · ${esc(globalThis.BD2Outfit?.cLabel ? globalThis.BD2Outfit.cLabel(c.row) : c.row[3])}${globalThis.BD2Outfit?.hasCOverride?.(c.row) ? '（服装 → C 设定改过）' : ''}${c.comboTag ? ` · wiki 写了连击：${esc(c.comboTag)}` : ''}</span></div></li>`;
    };
    const p = Axis.doomPlan(ctx);
    const wearing = new Set((App.snapshot.gear ?? []).map(g => g.owner).filter(Boolean));
    const bare = (App.snapshot.characters ?? []).filter(c => !wearing.has(c.instance));
    const rowSec = (title, hint, list) => sec(title, hint, `<ul class="rows doom-lines">${list.map(line).join('')}</ul>`, { flush: true });
    const main = `${rowSec('第三排 · 4 C', '末日梯度最高的 C 服装，可在「服装 → C 设定」逐套改', p.carry)}
      ${rowSec('第二排 · 7 连击位', `${esc(p.comboMissing || '缺连击数据')}${p.comboTagged ? `；wiki 定位写了连击的 ${p.comboTagged} 人排在前面` : ''}`, p.combo)}
      ${rowSec('第一排 · 9 辅助', '辅助 / 生命 c 优先', p.support)}
      ${sec(`${esc(r.name)} 规则`, '', `<ol class="side-list">${r.lines.map(l => `<li>${esc(l)}</li>`).join('')}</ol>`, { tools: `<a class="btn sm" href="${GK(r.src)}" target="_blank">来源攻略</a>` })}`;
    const side = sec('支援 bonus', '', `<dl class="kv"><dt>外面没穿装备</dt><dd>${bare.length}<small>名</small></dd><dt>可上场</dt><dd>${p.total}<small>人（上限 20）</small></dd></dl>
      ${bare.length ? `<p class="doom-note">${bare.slice(0, 12).map(c => esc(c.name)).join('、')}${bare.length > 12 ? ' 等' : ''}</p>` : ''}`);
    return `${head('第三排 4C、第二排 7 连击位、第一排 9 辅助，按 wiki 末日梯度排。')}${tabs('lineup', a)}<div class="layout"><div class="layout-main">${main}</div><div class="layout-side">${side}</div></div>
      ${foot('说明', '<div>支援 bonus 计入所有角色（含未上场），只看装备评分；末日里的穿戴由「穿戴计划」一键完成。没有 UR 时可以锻造 SR 装备强化到 +9 先垫着（609881）。</div>')}`;
  }

  const BODY = { plan, craft, lineup };

  App.register('doom', {
    render(el, param) {
      const a = App.analysis;
      const tab = BODY[param] ? param : 'plan';
      if (!a) { el.innerHTML = `${head('还没有账号分析结果。')}${empty('缺账号快照。', '进游戏出一次快照后，这里会算好穿戴计划。')}`; return; }
      if (tab === 'craft' && Date.now() - cstatAt > 4000) refreshCraftStatus();
      el.innerHTML = BODY[tab](a);
    },
    action(name, el) {
      const v = el.dataset.v;
      if (name === 'doom-push') return void App.pushDoomPlan();
      if (name === 'craft-push') return void pushCraft();
      if (name === 'craft-basis') ui.basis = v;
      else if (name === 'craft-fill') ui.fillGrade = Number(v);
      else return;
      App.dirty.add('doom'); App.keepScroll = true; App.render();
    },
  });
})();
