// 「末日之书」页：一键穿戴（doomLoadout → doom-plan.json，F10 助手穿）、上场阵容与规则（bd2-axis.js）
// 锻造清单已迁至「装备分析 → 装备制作」（#gear/craft）。子标签：#doom（穿戴计划）/ #doom/lineup
(function () {
  'use strict';
  const h = App.h;
  const { esc, big } = h;
  const Axis = globalThis.BD2Axis;
  const GK = id => `https://www.gamekee.com/zsca2/${id}.html`;

  // ---------- 骨架件 ----------
  const sec = (title, hint, body, { tools = '', flush = false } = {}) => `<section class="sec"><div class="sec-head"><h2>${title}</h2>${hint ? `<span class="sec-hint">${hint}</span>` : ''}${tools ? `<span class="sec-tools">${tools}</span>` : ''}</div><div class="sec-body${flush ? ' flush' : ''}">${body}</div></section>`;
  const fold = (title, body) => `<details class="sec sec-fold"><summary>${title}</summary><div class="doom-scroll">${body}</div></details>`;
  const table = (head, rows) => `<div class="doom-scroll"><table class="t"><thead><tr>${head}</tr></thead><tbody>${rows}</tbody></table></div>`;
  const empty = (title, text) => `<div><div class="empty"><b>${title}</b>${text}</div></div>`;
  const fig = (label, value, unit = '', cls = '', note = '') => `<div class="fig ${cls}"><span>${label}</span><b>${value}${unit ? `<small>${unit}</small>` : ''}</b>${note ? `<small class="fig-note">${note}</small>` : ''}</div>`;
  const foot = (summary, body) => `<footer class="page-foot"><details><summary>${summary}</summary><div class="foot-body">${body}</div></details></footer>`;
  const head = (sub, actions = '') => `<div class="ph"><div class="ph-titles"><h1>末日之书</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${actions}</div></div>`;

  function tabs(active, a) {
    const list = [['plan', '穿戴计划', a.doom.short || ''], ['lineup', '上场阵容与规则', '']];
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
        <td class="num">${s.pool}</td><td class="num">${s.spare}</td><td class="num">${s.reserve ?? '<span class="faint">—</span>'}</td></tr>`).join('')), { flush: true, tools: '<a class="btn sm" href="#gear/craft">去装备制作</a>' })}
      ${sec('C 位 · 伤害最大化', '第三排 4C，先于其他人从全部装备里挑', table('<th>角色</th><th>武器 · 盔甲 · 头盔 · 饰品 · 手部</th><th class="num">伤害指数</th>',
      d.carries.map(c => `<tr><td>${h.who(c.uid, carryNote(c))}</td><td>${slotsCell(c.gear)}</td>
        <td class="num">${c.exact ? big(Math.round(c.dmg)) : '<small class="faint">缺面板，按评分</small>'}</td></tr>`).join('') || '<tr><td colspan="3" class="faint">没有拥有的输出服装</td></tr>'), { flush: true })}
      ${fold(`其余 ${rest.length} 人 · 全员配对明细`, table('<th>角色</th><th class="num">服装</th><th>武器 · 盔甲 · 头盔 · 饰品 · 手部</th><th class="num">装备分</th>',
      rest.map(m => `<tr><td>${h.who(m.uid)}</td><td class="num">${m.costumes}</td><td>${slotsCell(m.slots)}</td><td class="num">${d.realScore ? m.score.toLocaleString() : '<small class="faint">—</small>'}</td></tr>`).join('')))}`;
    return `${head(sub, actions)}${tabs('plan', a)}${answer}${alerts}<div class="layout single"><div class="layout-main">${main}</div></div>
      ${foot('得分规则与说明', `<div>末日之书得分 = 实际伤害 ×（1 + 支援 bonus）。支援 bonus 算<b>所有角色</b>（含没上场的）：每套支援服装计一次该角色的战力 × 0.001%，装备在战力里只看装备分，所以每人每部位都要穿一件，服装多的人穿好的；末日里的穿戴和外面互相独立，随便穿不影响外面。</div>
        <div>缺口建议锻造 SR 强化到 +9 垫上（609881）；按配方算次数和材料请前往「装备分析 → 装备制作」。C 位挑第三排 4C（wiki 末日梯度最高的输出服装）；其余人专武给本人，评分高的通用装备给先挑的人。</div>
        <div>C 位伤害按末日规则估算：boss 无抗性、不吃属性伤害，按满暴击（含海伦娜暴击 ${d.critBuff}%，末日减半）算攻击 / 魔法力 × 爆伤，暴击溢出按游戏规则转爆伤。</div>
        <div>${d.realScore ? '装备分照游戏战力公式算：强化等级查强化表、每个精炼位查精炼表（快照 economy），强化和精炼占比很大，+9 的 SR 顶级（343）就高过没强化的 UR 高级（321）。' : '这份快照没有强化 / 精炼表（采集器太旧），其余角色先用 品阶 › 品质 › 专武 › 强化等级 › 精炼分 排序代替。'}「没用上」主要是别人的专武（只有本人能穿）；没用上的 SR 以上通用装备按装备分每部位留前 ${a.settings.doomSpare} 件作「留作垫位」（设置里可改），新角色来了直接穿，只留不投入，其余才进分解。</div>`)}`;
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

  const BODY = { plan, lineup };

  App.register('doom', {
    render(el, param) {
      const a = App.analysis;
      const tab = BODY[param] ? param : 'plan';
      if (!a) { el.innerHTML = `${head('还没有账号分析结果。')}${empty('缺账号快照。', '进游戏出一次快照后，这里会算好穿戴计划。')}`; return; }
      el.innerHTML = BODY[tab](a);
    },
    action(name) {
      if (name === 'doom-push') return void App.pushDoomPlan();
    },
  });
})();
