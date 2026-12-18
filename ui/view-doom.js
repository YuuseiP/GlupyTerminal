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

  function tabs(active, a) {
    let crafts = '';
    try { const p = craftPlan(a); crafts = p.totals.crafts ? big(p.totals.crafts) : ''; } catch { }
    const list = [['plan', '穿戴计划', a.doom.short || ''], ['craft', '锻造清单', crafts], ['lineup', '上场阵容与规则', '']];
    return `<nav class="tabs">${list.map(([key, label, n]) => `<a href="#doom${key === 'plan' ? '' : `/${key}`}" class="${key === active ? 'on' : ''}">${label}<span class="count">${n}</span></a>`).join('')}</nav>`;
  }

  // ---------- 穿戴计划：换装按钮放最前面，说明放最后 ----------
  function plan(a) {
    const d = a.doom;
    const pushed = App.store.doomPushed;
    const slotsCell = slots => `<span class="slots">${slots.map(item => `<span class="slot-cell">${h.gi(item, 'sm')}<span class="mark ${item ? '' : 'none'}">${item ? (item.Grade <= 2 ? '低' : '') : '缺'}</span></span>`).join('')}</span>`;
    const rest = d.members.filter(m => !m.carry);
    const lacking = rest.filter(m => m.empty).sort((x, y) => y.empty - x.empty);
    const carryNote = c => {
      const worn = (App.snapshot.gear ?? []).filter(g => g.owner === c.instance).length;
      const parts = [c.costume ? `「${esc(c.costume)}」 +${c.level}` : '', c.doomTier ? `末日 ${esc(c.doomTier)}` : '', c.role === 'magic' ? '魔法' : c.role === 'hp' ? '生命 c' : c.role ? '物理' : ''];
      return parts.filter(Boolean).join(' · ') + (c.exact && worn >= 3 && c.gain != null ? `<br><span style="color:var(--good)">比外面穿的那套伤害 ${c.gain >= 0 ? '+' : ''}${Math.round(c.gain * 100)}%</span>` : '');
    };
    return `<div class="toolbar">
        <button class="btn primary lg" data-act="doom-push">${pushed ? '重新同步末日穿戴给 F10 助手' : '一键穿戴：同步给 F10 助手'}</button>
        <small>${pushed ? `已于 ${h.when(pushed)}同步 · ` : ''}进游戏先进一次末日之书界面，再按 F10 →「穿戴」页确认即可（只改末日里的穿戴，不动外面）</small>
      </div>
      <div class="kpis">
        <div class="kpi ${d.craft ? 'warn' : 'good'}"><b>${d.craft}</b><span>件需要锻造（缺口）</span></div>
        <div class="kpi"><b>${d.characters}</b><span>名角色全员穿满</span></div>
        <div class="kpi"><b>${d.carries.length}</b><span>名 C 位按伤害精配</span></div>
        <div class="kpi ${d.lowGrade ? 'warn' : 'good'}"><b>${d.lowGrade}</b><span>格穿的是 N / R（可换锻造 SR）</span></div>
        ${d.support != null ? `<div class="kpi accent"><b>+${d.support.toFixed(2)}%</b><span>支援 bonus 里装备那部分</span></div>` : ''}
      </div>

      <div class="section-title"><h2>要造多少件</h2><span class="muted">每部位：角色数 − 能穿的装备（本人专武 + 通用装备）；缺口建议锻造 SR 强化到 +9 垫上（609881）；按配方算次数和材料见 <a href="#doom/craft">锻造清单</a></span></div>
      <div class="table-wrap"><table class="t"><thead><tr><th>部位</th><th>需要锻造</th><th>主 C</th><th>本人专武</th><th>通用装备</th><th>N / R</th><th>库存</th><th>没用上</th><th>留作垫位</th></tr></thead><tbody>
      ${d.perSlot.map(s => `<tr><td><b>${esc(s.slot)}</b></td>
        <td class="num">${s.short ? `<span class="tag bad">${s.short} 件</span>` : '<span class="tag good">0</span>'}</td>
        <td class="num">${s.carry}</td><td class="num">${s.exclusive}</td><td class="num">${s.generic}</td><td class="num">${s.lowGrade || '<span class="faint">0</span>'}</td>
        <td class="num">${s.pool}</td><td class="num">${s.spare}</td><td class="num">${s.reserve ?? '<span class="faint">—</span>'}</td></tr>`).join('')}
      </tbody></table></div>

      <div class="section-title"><h2>C 位 · 伤害最大化</h2><span class="muted">第三排 4C（wiki 末日梯度最高的输出服装），先于其他人从全部装备里挑</span></div>
      <div class="table-wrap"><table class="t"><thead><tr><th>角色</th><th>武器 · 盔甲 · 头盔 · 饰品 · 手部</th><th>伤害指数</th></tr></thead><tbody>
      ${d.carries.map(c => `<tr><td>${h.who(c.uid, carryNote(c))}</td><td>${slotsCell(c.gear)}</td>
        <td class="num">${c.exact ? big(Math.round(c.dmg)) : '<small class="faint">缺面板，按评分</small>'}</td></tr>`).join('') || '<tr><td colspan="3" class="muted">没有拥有的输出服装</td></tr>'}
      </tbody></table></div>

      <div class="section-title"><h2>其余 ${rest.length} 人 · 按装备评分穿满</h2><span class="muted">服装多的角色先挑；专武给本人，评分高的通用装备给先挑的人</span></div>
      ${lacking.length ? `<div class="note warn-note">还有 ${lacking.length} 人没穿满：${lacking.slice(0, 16).map(m => `${esc(m.name)}（缺 ${m.empty}）`).join('、')}${lacking.length > 16 ? ' 等' : ''}</div>` : ''}
      <details class="more-list"><summary>全员配对明细（${rest.length} 人）</summary>
        <div class="table-wrap"><table class="t"><thead><tr><th>角色</th><th>服装</th><th>武器 · 盔甲 · 头盔 · 饰品 · 手部</th><th>装备分</th></tr></thead><tbody>
        ${rest.map(m => `<tr><td>${h.who(m.uid)}</td><td class="num">${m.costumes}</td><td>${slotsCell(m.slots)}</td><td class="num">${d.realScore ? m.score.toLocaleString() : '<small class="faint">—</small>'}</td></tr>`).join('')}
        </tbody></table></div></details>

      <div class="note">末日之书得分 = 实际伤害 ×（1 + 支援 bonus）。支援 bonus 算<b>所有角色</b>（含没上场的）：每套支援服装计一次该角色的战力 × 0.001%，装备在战力里只看装备分，所以每人每部位都要穿一件，服装多的人穿好的；末日里的穿戴和外面互相独立，随便穿不影响外面。
        C 位伤害按末日规则估算：boss 无抗性、不吃属性伤害，按满暴击（含海伦娜暴击 ${d.critBuff}%，末日减半）算攻击 / 魔法力 × 爆伤，暴击溢出按游戏规则转爆伤。
        ${d.realScore ? '装备分照游戏战力公式算：强化等级查强化表、每个精炼位查精炼表（快照 economy），强化和精炼占比很大，+9 的 SR 顶级（343）就高过没强化的 UR 高级（321）。' : '这份快照没有强化 / 精炼表（采集器太旧），其余角色先用 品阶 › 品质 › 专武 › 强化等级 › 精炼分 排序代替。'}「没用上」主要是别人的专武（只有本人能穿）；没用上的 SR 以上通用装备按装备分每部位留前 ${a.settings.doomSpare} 件作「留作垫位」（设置里可改），新角色来了直接穿，只留不投入，其余才进分解。</div>`;
  }

  // ---------- 锻造清单：珍藏集缺口 + 末日空格 → 每件装备至少搓几次 → 材料对比库存 ----------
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
  function craftStatusHtml() {
    const s = cstat;
    if (!s || s.kind !== 'craft-status') return '';
    const items = Array.isArray(s.items) ? s.items : [];
    const log = Array.isArray(s.log) ? s.log.slice(-10).reverse() : [];
    const state = s.running ? '<span class="tag info">进行中</span>' : `<span class="tag ${s.level === 2 ? 'bad' : s.level === 1 ? 'warn' : ''}">${esc(s.message || '未在制作')}</span>`;
    const msg = s.running && s.message ? ` <small class="${s.level === 2 ? 'bad' : s.level === 1 ? 'warn' : 'muted'}">${esc(s.message)}</small>` : '';
    const cp = App.store.craftPushed;
    const stale = s.planCreatedAt && cp && s.planCreatedAt !== cp
      ? `<div class="note warn-note">游戏里助手用的是旧计划（同步于 ${h.when(s.planCreatedAt)}），重新同步后它下次开始时按新计划从头算。</div>` : '';
    return `<div class="section-title"><h2>制作进度</h2><span class="muted">F10 助手更新于 ${h.when(s.at)}</span></div>
      ${stale}
      <div class="note">${state}${msg}</div>
      ${items.length ? `<div class="table-wrap"><table class="t"><thead><tr><th>配方</th><th>已做 / 计划</th></tr></thead><tbody>
        ${items.map(i => `<tr><td><b>${esc(i.name ?? i.recipeId)}</b></td><td class="num">${esc(i.made ?? 0)} / ${esc(i.want ?? 0)}</td></tr>`).join('')}
      </tbody></table></div>` : ''}
      ${log.length ? `<details class="more-list" open><summary>最近日志（${log.length} 行）</summary><ul class="list">${log.map(l => `<li><div class="grow"><small style="white-space:normal">${esc(typeof l === 'string' ? l : JSON.stringify(l))}</small></div></li>`).join('')}</ul></details>` : ''}`;
  }
  async function pushCraft() {
    const a = App.analysis;
    if (!a) return App.toast('还没有分析结果');
    const p = craftPlan(a);
    const items = p.rows.filter(r => r.crafts > 0 && Number.isFinite(r.crafts)).map(r => ({ recipeId: r.recipe.id, name: r.name, grade: r.grade, slot: r.slot, crafts: r.crafts }));
    if (!items.length) return App.toast('没有要做的锻造');
    try {
      const body = { kind: 'craft-plan', createdAt: new Date().toISOString(), basis: p.basis, items };
      const reply = await fetch('/api/craft-plan', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json());
      if (!reply.ok) throw new Error(reply.error);
      App.store.craftPushed = body.createdAt;
      App.saveStore();
      App.toast('已同步：进游戏在 F10「养成」页点「开始制作」');
      App.dirty.add('doom'); App.keepScroll = true; App.render();
    } catch (error) { App.toast(`锻造清单同步失败：${error.message}（格鲁菲终端需更新）`); }
  }

  function craft(a) {
    const p = craftPlan(a);
    const t = p.totals;
    const seg = (act, cur, list) => `<span class="seg">${list.map(([v, label]) => `<button data-act="${act}" data-v="${v}" class="${String(cur) === String(v) ? 'on' : ''}">${label}</button>`).join('')}</span>`;
    const head = `<div class="toolbar">
        <small class="muted">次数按</small>${seg('craft-basis', ui.basis, Object.entries(Craft.BASIS))}
        <small class="muted" style="margin-left:10px">末日空格补位用</small>${seg('craft-fill', ui.fillGrade, [[3, 'SR'], [4, 'UR']])}
      </div>`;
    if (!p.rows.length && !p.uncraftable.length) return `${head}<div class="empty-state">${esc(p.reason || '没有要锻造的：珍藏集装备已收齐、末日之书也全员穿满了。')}</div>`;
    const partialNote = p.full ? '' : `<div class="note warn-note">当前快照（采集器 ${esc(p.generator || '旧版')}）只带了 UR 传说的出率（5%），其他品阶 / 品质的出率和配方还没采到，这些缺口先列在下面不计次数。
      采集器 1.3.4 会导出全部锻造配方、各品质出率和炼金表：装好新插件后重开游戏，这页会自动补全。</div>`;
    const kpis = `<div class="kpis">
        <div class="kpi ${t.crafts ? 'warn' : 'good'}"><b>${n(t.crafts)}</b><span>次锻造（${esc(p.basisName)}）</span></div>
        <div class="kpi"><b>${n(t.collect)}</b><span>次补珍藏集 · 缺 ${t.craftable} 件</span></div>
        <div class="kpi"><b>${n(t.doom)}</b><span>次补末日空格（共 ${t.doomShort} 格）</span></div>
        <div class="kpi ${t.short ? 'bad' : 'good'}"><b>${t.short ? `${t.short} 种` : '够'}</b><span>材料${t.short ? '不够' : '（含炼金）'} · 够计划的 ${Math.floor(t.coverage * 100)}%</span></div>
        ${t.partial ? `<div class="kpi warn"><b>${t.partial}</b><span>件缺口概率待采集</span></div>` : ''}
        ${t.uncraftable ? `<div class="kpi"><b>${t.uncraftable}</b><span>件不能锻造</span></div>` : ''}
      </div>`;

    const qChip = (i, known = true) => `<span class="opt ${known ? '' : 'empty'}" title="${esc(i.name)}"><span class="tag ${QCLS[i.quality] ?? ''}" style="padding:0 4px;margin-right:3px">${esc(Craft.QUALITY[i.quality] ?? '?')}</span>${known ? pct(i.prob) : '?'}</span>`;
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
        : al.made ? `<span class="tag good">${big(al.made)}</span><br><small>${al.steps.map(s => `${esc(s.result)} 炼 ${big(s.runs)} 次（${s.costs.map(c => `${esc(c.name)}×${big(c.Count)}`).join('、')}）`).join('<br>')}</small>` : '<small class="muted">原料也不够</small>';
      return `<tr><td><b>${esc(m.name)}</b></td>
        <td class="num">${big(m.need)}<br><small class="faint">珍藏集 ${big(m.collect)} · 末日 ${big(m.doom)}</small></td>
        <td class="num">${big(m.have)}</td>
        <td class="num">${m.short ? `<span class="tag warn">缺 ${big(m.short)}</span>` : '<span class="tag good">够</span>'}</td>
        <td>${alText}</td>
        <td class="num">${m.deficit ? `<span class="tag bad">${big(m.deficit)}</span>` : m.short ? '<span class="tag good">补得上</span>' : '<span class="faint">0</span>'}</td></tr>`;
    };

    const unknown = p.unknown.length ? `<details class="more-list"><summary>概率待采集的锻造缺口 ${p.unknown.length} 件（旧快照没有这些配方）</summary>
        <div class="chips" style="margin:8px 0">${p.unknown.map(i => `<span class="tag">${esc(Craft.GRADE[i.grade] ?? '')} ${esc(i.name)}</span>`).join('')}</div></details>` : '';
    const bySource = new Map();
    for (const i of p.uncraftable) { const k = i.sources[0] ?? '途径不明'; if (!bySource.has(k)) bySource.set(k, []); bySource.get(k).push(i); }
    const uncraftable = p.uncraftable.length ? `<details class="more-list"><summary>不能锻造的缺口 ${p.uncraftable.length} 件（${[...bySource].map(([k, v]) => `${esc(k)} ${v.length}`).join('、')}）</summary>
        ${[...bySource].map(([k, v]) => `<div class="note" style="margin:8px 0 4px"><b>${esc(k)}</b> ${v.length} 件</div><div class="chips">${v.map(i => h.gi({ Id: i.refId, name: i.name, Grade: i.grade, QualityType: Math.max(0, i.quality ?? 0), PrivateUniqueCharId: i.exclusive }, 'sm', { click: false })).join('')}</div>`).join('')}
      </details>` : '';

    const pushItems = p.rows.filter(r => r.crafts > 0 && Number.isFinite(r.crafts));
    const cpushed = App.store.craftPushed;
    const push = `<div class="toolbar">
        <button class="btn primary" data-act="craft-push" ${pushItems.length ? '' : 'disabled'}>${cpushed ? '重新同步给 F10 助手制作' : '同步给 F10 助手制作'}</button>
        <small>${cpushed ? `已于 ${h.when(cpushed)}同步 · ` : ''}F10 助手按这份计划调游戏制作界面自己的「制作」按钮逐个做，只花材料，材料不够就停；炼金不会自动做，「炼金可补」的要先自己炼</small>
      </div>${craftStatusHtml()}`;
    return `${head}${partialNote}${kpis}${push}
      <div class="section-title"><h2>每件装备至少搓几次</h2><span class="muted">按配方列出珍藏集还缺的品质和单次出率；「保底」= 缺几种就至少几次，「期望」「九成把握」按不等概率集卡算；末日空格先用这些顺带搓出的同部位装备填</span></div>
      <div class="table-wrap"><table class="t"><thead><tr><th>装备（配方）</th><th>珍藏集缺的品质 · 出率</th><th>保底</th><th>期望</th><th>九成把握</th><th>末日补位</th><th>计划搓</th><th>材料</th></tr></thead><tbody>
        ${p.rows.map(recipeRow).join('') || '<tr><td colspan="8" class="muted">没有能锻造补上的缺口</td></tr>'}
      </tbody></table></div>
      ${unknown}

      ${slotRows ? `<div class="section-title"><h2>末日之书空格</h2><span class="muted">每部位空格 − 补珍藏集顺带搓出的同部位装备 = 还要另搓；补位按 ${ui.fillGrade === 4 ? 'UR' : 'SR'} 配方（${ui.fillGrade === 4 ? 'UR 装备评分更高但更贵' : '〔609881〕SR 强化到 +9 垫上'}）</span></div>
      <div class="table-wrap"><table class="t"><thead><tr><th>部位</th><th>空格</th><th>补珍藏集顺带</th><th>还要另搓</th><th>补位配方</th></tr></thead><tbody>${slotRows}</tbody></table></div>` : ''}

      <div class="section-title"><h2>材料对比库存</h2><span class="muted">需要 = 计划搓的次数 × 单次材料；库存不够的先看能不能用现有原料炼金补（按炼金表逐层往下拆，原料按缺口从大到小依次占用）</span></div>
      ${p.materials.length ? `<div class="table-wrap"><table class="t"><thead><tr><th>材料</th><th>需要</th><th>库存</th><th>差额</th><th>炼金可补</th><th>仍缺</th></tr></thead><tbody>${p.materials.map(matRow).join('')}</tbody></table></div>` : '<div class="note">不需要任何材料。</div>'}
      ${!p.hasAlchemy ? '<div class="note">快照里还没有炼金表（采集器 1.3.4 起），「仍缺」暂时没扣掉能用原料炼出来的部分。</div>' : ''}
      ${uncraftable}

      <div class="note">珍藏集装备拿到一次就登记（只增不减），补珍藏集搓出来的重复件可以分解；末日空格要的那几件留着、强化到 +9 再穿。
        「期望」是平均要搓的次数，运气差时会多不少，想稳一点切到「九成把握」。锻造天赋没到传说的配方出不了传说，表里按已解锁算。
        配方 / 出率 / 材料都来自游戏表（采集器 ${esc(p.generator || '?')}，${p.full ? '全部锻造配方' : '只有 UR 传说'}）。${p.errors.length ? `采集时的问题：${esc(p.errors.join('；'))}` : ''}</div>`;
  }

  // ---------- 上场阵容与规则（wiki 末日梯度 + 攻略规则） ----------
  function lineup() {
    const ctx = App.axisContext?.();
    if (!Axis || !ctx) return '<div class="empty-state">还没有选轴数据（captures/guides/axes.js），先在「配队」页点「立即同步」。</div>';
    const r = Axis.RULES.doom;
    const line = c => {
      const ch = ctx.chars.get(String(c.row[15]));
      return `<li>${ch ? h.pt(ch.UniqueCharId, 'sm') : ''}<div class="grow"><div><b>${esc(c.who)}</b> 「${esc(c.skin)}」 +${c.level}</div><small>末日 ${esc(c.row[8] || '—')} · ${esc(globalThis.BD2Outfit?.cLabel ? globalThis.BD2Outfit.cLabel(c.row) : c.row[3])}${globalThis.BD2Outfit?.hasCOverride?.(c.row) ? '（服装 → C 设定改过）' : ''}${c.comboTag ? ` · <b>wiki 写了连击：${esc(c.comboTag)}</b>` : ''}</small></div></li>`;
    };
    const p = Axis.doomPlan(ctx);
    const wearing = new Set((App.snapshot.gear ?? []).map(g => g.owner).filter(Boolean));
    const bare = (App.snapshot.characters ?? []).filter(c => !wearing.has(c.instance));
    return `<div class="grid2">
        <section class="card"><header><h2>第三排 · 4 C</h2><small>末日梯度最高的 C 服装（<a href="#outfits/c">服装 → C 设定</a>可逐套改）</small></header><ul class="list">${p.carry.map(c => line(c)).join('')}</ul></section>
        <section class="card"><header><h2>第二排 · 7 连击位</h2><small>${esc(p.comboMissing || '缺连击数据')}${p.comboTagged ? `；wiki 定位写了连击的 ${p.comboTagged} 人排在前面` : ''}</small></header><ul class="list">${p.combo.map(c => line(c)).join('')}</ul></section>
        <section class="card"><header><h2>第一排 · 9 辅助</h2><small>辅助 / 生命 c 优先</small></header><ul class="list">${p.support.map(c => line(c)).join('')}</ul></section>
        <section class="card"><header><h2>支援 bonus</h2></header>
          <div class="kpis"><div class="kpi ${bare.length ? 'warn' : 'good'}"><b>${bare.length}</b><span>名角色外面没穿装备</span></div><div class="kpi"><b>${p.total}</b><span>人可上场（上限 20）</span></div></div>
          <div class="note">支援 bonus 计入所有角色（含未上场），只看装备评分；末日里的穿戴由「穿戴计划」一键完成。没有 UR 时可以锻造 SR 装备强化到 +9 先垫着（609881）。${bare.length ? `外面没穿装备的：${bare.slice(0, 12).map(c => esc(c.name)).join('、')}${bare.length > 12 ? ' 等' : ''}` : ''}</div></section>
      </div>
      <section class="card" style="margin-top:16px"><header><h2>${esc(r.name)} 规则</h2><a class="more" href="${GK(r.src)}" target="_blank">来源攻略 →</a></header>
        <ul class="list">${r.lines.map(l => `<li><div class="grow"><small style="white-space:normal">${esc(l)}</small></div></li>`).join('')}</ul></section>`;
  }

  const BODY = { plan, craft, lineup };

  App.register('doom', {
    render(el, param) {
      const a = App.analysis;
      const tab = BODY[param] ? param : 'plan';
      if (!a) { el.innerHTML = '<div class="empty-state">还没有账号分析结果（缺账号快照）。</div>'; return; }
      if (tab === 'craft' && Date.now() - cstatAt > 4000) refreshCraftStatus();
      el.innerHTML = `<div class="page-head"><div class="titles"><div class="eyebrow">自动化 · 末日之书</div><h1>末日之书</h1>
        <p class="lede">全员穿满拿支援 bonus、4 个 C 位按伤害精配，一键同步给游戏内助手穿上；缺的装备按配方算锻造次数和材料。</p></div></div>
        ${tabs(tab, a)}${BODY[tab](a)}`;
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
