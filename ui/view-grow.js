// 「养成」页：一键升级 / 精炼 / 分解（bd2-gearops.js，同步给 F10 助手执行）、完美适配锁定、本期洗词条、可分解装备
// 原 v5「装备 → 处理队列」拆出来单独成页，子标签：#grow（一键升级）/ #grow/lock / #grow/wash / #grow/dismantle
(function () {
  'use strict';
  const h = App.h;
  const { esc, big } = h;
  const AI = globalThis.BD2GearAI;
  const TABS = [['ops', '一键升级 / 精炼 / 分解'], ['lock', '建议锁定'], ['wash', '本期洗词条'], ['dismantle', '可分解']];

  const costText = list => list?.length ? list.map(c => `${big(Math.round(c.Count))} ${esc(c.name)}`).join('<br>') : '<span class="faint">—</span>';
  const itemCell = item => `<span class="who">${h.gi(item, 'sm')}<span><b>${esc(item.name)}</b><br><small>${esc(AI.tierName(item))} · ${esc(AI.SLOT[item.SlotType])}</small></span></span>`;
  const fitTag = e => e.fits ? '<span class="tag good">够</span>' : `<span class="tag bad">${e.lack?.length ? `缺${esc(e.lack.join('、'))}` : '前面已停'}</span>`;
  const reasonTags = list => `<span class="chips">${list.map(k => `<span class="tag">${esc(h.KEEP[k.kind] ?? k.kind)}</span>`).join('')}</span>`;

  // ---------- 骨架件 ----------
  const sec = (title, hint, body, { tools = '', flush = false } = {}) => `<section class="sec"><div class="sec-head"><h2>${title}</h2>${hint ? `<span class="sec-hint">${hint}</span>` : ''}${tools ? `<span class="sec-tools">${tools}</span>` : ''}</div><div class="sec-body${flush ? ' flush' : ''}">${body}</div></section>`;
  const fold = (title, body) => `<details class="sec sec-fold"><summary>${title}</summary><div class="grow-scroll">${body}</div></details>`;
  const table = (head, rows) => `<div class="grow-scroll"><table class="t"><thead><tr>${head}</tr></thead><tbody>${rows}</tbody></table></div>`;
  const empty = (title, text) => `<div><div class="empty"><b>${title}</b>${text}</div></div>`;
  const fig = (label, value, unit = '', cls = '', note = '') => `<div class="fig ${cls}"><span>${label}</span><b>${value}${unit ? `<small>${unit}</small>` : ''}</b>${note ? `<small class="fig-note">${note}</small>` : ''}</div>`;
  const foot = (summary, body) => `<footer class="page-foot"><details><summary>${summary}</summary><div class="foot-body">${body}</div></details></footer>`;
  const head = (sub, actions = '') => `<div class="ph"><div class="ph-titles"><h1>养成</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${actions}</div></div>`;

  function tabs(active, a) {
    const p = App.gearOps?.();
    const count = { ops: p ? p.counts.useful + p.counts.dismantle : 0, lock: a.counts.lockSuggest, wash: a.counts.wash, dismantle: a.counts.dismantle };
    return `<nav class="subtabs">${TABS.map(([key, label]) => `<a role="tab" tabindex="0" href="#grow${key === 'ops' ? '' : `/${key}`}" class="${key === active ? 'on' : ''}">${label}<span class="count">${count[key] || ''}</span></a>`).join('')}</nav>`;
  }

  // ---------- 一键升级 / 精炼 / 分解：同步给 F10 助手按顺序执行 ----------
  function ops(a) {
    const p = App.gearOps?.();
    if (!p) return `${head('还没有装备分析。')}${empty('缺账号快照。', '进游戏出一次快照后，这里会算好强化、精炼和分解清单。')}`;
    const pushed = App.store.gearOpsPushed;
    const c = p.counts;
    const res = key => p.resources.find(r => r.key === key);
    const gold = res('4:0'), powder = res('8:10');
    const fitN = p.useful.filter(u => u.fits).length;
    const stopRow = p.stopAt >= 0 ? p.useful[p.stopAt] : null;
    const cap = a.settings?.refineCap ?? 18;
    const usefulRow = (u, i) => `<tr data-item="${esc(u.item.instance)}">
      <td class="num faint">${i + 1}</td><td>${itemCell(u.item)}</td><td>${reasonTags(u.reasons)}</td>
      <td class="nowrap">${u.upgradeTo > u.level ? `+${u.level} → <b>+${u.upgradeTo}</b>` : `<span class="faint">+${u.level} 已满</span>`}</td>
      <td class="nowrap">${u.refineTo ? `${u.score} → <b>${u.refineTo}</b> 分<br><small>${u.goal.from === 'grad' ? `${esc(u.goal.who ?? '')} 毕业面板` : u.goal.from === 'cap' ? `${esc(u.goal.who ?? '')} 毕业面板 ${u.goal.panel} 分，按上限只到 ${u.refineTo}` : '默认 B/B/S'}</small>` : `<small class="faint">${esc(u.refineNote || `${u.score} 分已达标`)}</small>`}</td>
      <td class="num nowrap">${costText(u.costs)}</td><td>${fitTag(u)}</td></tr>`;
    const holdRow = x => `<tr data-item="${esc(x.item.instance)}"><td>${itemCell(x.item)}</td>
      <td>${reasonTags(x.reasons)}<br><small class="faint">${esc(x.why.join('；'))}</small></td>
      <td class="nowrap">+${x.level} · ${x.score} 分</td></tr>`;
    const meltRow = d => `<tr data-item="${esc(d.item.instance)}"><td>${itemCell(d.item)}</td>
      <td class="nowrap">${d.melt ? `+${d.level} → <b>+${d.to}</b> 再分解` : `+${d.level} 直接分解`}</td>
      <td class="num nowrap">${costText(d.costs)}</td><td class="num nowrap">${costText(d.returns)}</td><td>${fitTag(d)}</td></tr>`;
    const sub = pushed ? `已于 ${h.when(pushed)}同步给 F10 助手；装备或库存变了可以重新同步。` : '算好强化、精炼、分解，同步给 F10 助手按顺序执行。';
    const actions = `<button class="btn primary" data-act="ops-push">${pushed ? '重新同步给 F10 助手' : '一键同步给 F10 助手'}</button>`;
    const alerts = (stopRow ? `<div class="alert warn"><b>会在第 ${p.stopAt + 1} 件停下</b><span>「${esc(stopRow.item.name)}」缺 ${esc(stopRow.lack.join('、'))}。补够资源（或先分解回收精炼粉末）后再点一次，会从游戏里的实际状态接着做。</span></div>` : '')
      + (p.refused.length ? `<div class="alert bad"><b>${p.refused.length} 件已剔出分解</b><span>有游戏锁 / 本地锁 / 穿戴中：${p.refused.slice(0, 8).map(r => `${esc(r.item.name)}（${esc(r.why.join('、'))}）`).join('、')}</span></div>` : '')
      + (p.hasEconomy ? '' : '<div class="alert info"><b>消耗估不出来</b><span>快照里没有经济表（成长 / 精炼概率），采集器 1.2 以上会带。</span></div>');
    const answer = `<div class="answer">${fig('要处理', c.useful, '件', '', `强化 ${c.upgrade} · 精炼 ${c.refine}`)}${fig('已到位', c.done, '件')}${fig('分解', c.dismantle, '件', '', `${c.melt} 件先强化`)}${c.hold ? fig('保留不投入', c.hold, '件') : ''}${fig('库存够', `${fitN} / ${c.useful}`, '件', fitN < c.useful ? 'warn' : 'good')}${gold ? fig('金币需要', big(Math.round(gold.need)), '', gold.short ? 'bad' : '', `库存 ${big(gold.stock)}`) : ''}${powder ? fig('精炼粉末需要', big(Math.round(powder.need)), '', powder.short ? 'bad' : '', `库存 ${big(powder.stock)}`) : ''}</div>`;
    const resRows = p.resources.filter(r => r.need || r.returns);
    const resTable = resRows.length ? sec('资源消耗', '期望值，按执行顺序对库存', table('<th>资源</th><th class="num">强化</th><th class="num">精炼</th><th class="num">分解前强化</th><th class="num">合计</th><th class="num">库存</th><th class="num">分解返还</th>',
      resRows.map(r => `<tr><td><b>${esc(r.name)}</b></td>
        <td class="num">${r.upgrade ? big(Math.round(r.upgrade)) : '<span class="faint">—</span>'}</td><td class="num">${r.refine ? big(Math.round(r.refine)) : '<span class="faint">—</span>'}</td>
        <td class="num">${r.melt ? big(Math.round(r.melt)) : '<span class="faint">—</span>'}</td>
        <td class="num">${r.short ? `<span class="tag bad">${big(Math.round(r.need))}</span>` : big(Math.round(r.need))}</td>
        <td class="num">${big(r.stock)}</td><td class="num">${r.returns ? `+${big(Math.round(r.returns))}` : '<span class="faint">—</span>'}</td></tr>`).join('')), { flush: true }) : '';
    const parked = p.parked?.length ? fold(`材料绝版、停着 ${p.parked.length} 件`, table('<th>装备</th><th>保留理由</th><th>现在</th><th>缺的材料</th>',
      p.parked.map(x => `<tr data-item="${esc(x.item.instance)}"><td>${itemCell(x.item)}</td><td>${reasonTags(x.reasons)}</td><td class="nowrap">+${x.level} · ${x.score} 分</td><td><small class="faint">${esc(x.gone.join('、'))}</small></td></tr>`).join(''))) : '';
    const main = `${resTable}
      ${fold(`有用的 ${c.useful} 件：强化 / 精炼清单`, table('<th class="num">#</th><th>装备</th><th>保留理由</th><th>强化</th><th>精炼</th><th class="num">预计消耗</th><th>库存</th>', p.useful.map(usefulRow).join('')))}
      ${fold(`分解 ${c.dismantle} 件：先强化到档位再分解`, table('<th>装备</th><th>做什么</th><th class="num">预计消耗</th><th class="num">分解返还</th><th>库存</th>', p.dismantle.map(meltRow).join('')))}
      ${p.hold?.length ? fold(`保留不投入 ${c.hold} 件`, table('<th>装备</th><th>保留理由</th><th>现在</th>', p.hold.map(holdRow).join(''))) : ''}
      ${parked}`;
    const side = `${sec('执行顺序', '', '<ol class="side-list"><li>主 C</li><li>锁定 / 穿戴</li><li>魔兽</li><li>专武</li><li>末日支援</li></ol>')}
      ${sec('分解档位', '', `<p class="grow-note">${esc(p.tier?.why ?? '—')}</p>`)}`;
    return `${head(sub, actions)}${tabs('ops', a)}${answer}${alerts}<div class="layout"><div class="layout-main">${main}</div><div class="layout-side">${side}</div></div>
      ${foot('规则与说明', `<div>有用的强化到满级，再精炼到毕业面板的精炼档${cap > 0 ? `，但最多 ${cap} 分（在「设置 → 精炼目标上限」改）` : ''}，没有面板就 B/B/S 18 分；没用的强化到分解档位再分解；普通 / 高级品质的占位装备和末日垫位只保留不投入。</div>
        <div>进游戏按 F10 →「养成」页，先确认「强化 + 精炼」；分解要在游戏里另点一次确认才会发出，游戏锁 / 本地锁 / 穿戴中的绝不分解。</div>
        <div>材料绝版：强化要的专用材料（魔兽 / 活动道具）没了，活动不复刻就拿不到，不再提示。保留不投入：普通 / 高级品质只为末日之书支援位或魔兽抗性套占位的，以及末日里没穿上、留给以后新角色的垫位，不强化、不精炼，也不分解。</div>
        <div>消耗是期望值：强化每级按成功率算，精炼每点一次全部重随，到目标分的次数是几何分布，实际可能比期望多一倍。助手每件都按游戏里的实际状态发请求（游戏自带的连续强化 / 连续精炼），缺金币或精炼粉末就整段停下；每步记日志。分解前会再核对一遍游戏锁、本地锁、穿戴中和保护名单。</div>`)}`;
  }

  // ---------- 建议锁定 ----------
  function lock(a) {
    const n = a.lockSuggest.length;
    const sub = n ? '副词条全对的装备，锁给对应角色后不再洗、不再分给别人。' : '没有新的完美适配装备需要锁定。';
    const actions = n ? `<button class="btn primary" data-act="lock-all">全部锁定（${n} 件）</button>` : '';
    const body = n ? table('<th>装备</th><th>锁给</th><th>副词条</th><th>依据</th><th></th>', a.lockSuggest.map(s => `<tr data-item="${esc(s.item.instance)}">
          <td><span class="who">${h.gi(s.item, 'sm')}<span><b>${esc(s.item.name)}</b><br><small>${esc(AI.tierName(s.item))} · ${esc(AI.SLOT[s.item.SlotType])}${s.item.Level ? ` · +${s.item.Level}` : ''}</small></span></span></td>
          <td>${h.who(s.uid)}</td><td>${h.subs(s.item, s.want.ids)}</td><td>${h.source(s.want)}</td>
          <td class="num"><button class="btn sm" data-act="lock" data-instance="${esc(s.item.instance)}" data-uid="${s.uid}">锁给 ${esc(s.name)}</button></td></tr>`).join(''))
      : empty('没有要锁的。', '洗出副词条全对的装备后会出现在这里。');
    return `${head(sub, actions)}${tabs('lock', a)}
      <div class="layout"><div class="layout-main">${sec('建议锁定', '副词条全对、品质够用', body, { flush: true })}</div>
      <div class="layout-side">${sec('已锁定', '', `<dl class="kv"><dt>本地锁</dt><dd>${a.counts.locked}<small>件</small></dd></dl>`)}</div></div>
      ${foot('说明', '<div>F10 助手会拦截对已锁装备的洗词条 / 分解。</div><div>本地锁存在 <code>captures/account/gear-locks.json</code>。点任意装备可在右侧详情里单独锁定或解锁。</div>')}`;
  }

  // ---------- 本期洗词条 ----------
  function wash(a) {
    const go = a.wash.filter(w => w.go), later = a.wash.filter(w => !w.go);
    const washRow = (w, i) => `<tr data-item="${esc(w.item.instance)}">
      <td class="num faint">${i + 1}</td>
      <td>${itemCell(w.item)}</td>
      <td>${w.target.uid ? h.who(w.target.uid, w.core ? '主C' : '') : esc(w.target.name ?? '—')}</td>
      <td>${h.subs(w.item, w.target.want.ids)}</td>
      <td>${h.want(w.target.want, w.item)}<br>${h.source(w.target.want)}</td>
      <td class="nowrap"><b>${esc(w.plan)}</b><br><small>保留 ${w.keepIds.map(h.optName).join('、') || '无'}</small></td>
      <td class="num nowrap">${big(w.expected)} 水晶<br><small>${big(w.gold)} 金币</small></td></tr>`;
    const th = '<th class="num">#</th><th>装备</th><th>给谁</th><th>现在</th><th>目标</th><th>方案</th><th class="num">期望消耗</th>';
    const b = a.washBudget;
    const answer = `<div class="answer">${fig('本期该洗', go.length, '件', go.length ? 'warn' : '')}${fig('计划花', big(b.spend), '水晶')}${fig('本期上限', big(b.budget), '水晶', '', `现有的 ${Math.round(a.settings.washBudgetShare * 100)}%`)}${fig('现有水晶', big(b.crystals))}</div>`;
    const main = (go.length ? sec('本期该洗', '按「收益 ÷ 期望水晶」排序；在游戏里手动做，洗出目标词条时 F10 助手会提醒停手', table(th, go.map(washRow).join('')), { flush: true }) : sec('本期该洗', '', empty('本期没有值得洗的装备。', '攒够精炼水晶或出了新装备后再看。'), { flush: true }))
      + (later.length ? fold(`超出本期预算的 ${later.length} 件（水晶攒够再洗）`, table(th, later.map((w, i) => washRow(w, go.length + i)).join(''))) : '');
    return `${head('只洗传说和专武，顺序 毒蛇 &gt; 手部 &gt; 武器 &gt; 防具。')}${tabs('wash', a)}${answer}<div class="layout single"><div class="layout-main">${main}</div></div>`;
  }

  // ---------- 可分解 ----------
  function dismantle(a) {
    const groups = new Map();
    for (const d of a.dismantle) {
      if (!groups.has(d.action)) groups.set(d.action, []);
      groups.get(d.action).push(d);
    }
    const order = [...groups.keys()].sort((x, y) => (x === '直接分解' ? -1 : y === '直接分解' ? 1 : x.localeCompare(y, 'zh', { numeric: true })));
    const answer = `<div class="answer">${fig('可分解', a.dismantle.length, '件', '', `档位：${esc(a.tier.why)}`)}${fig('金币', big(a.tier.gold), '', '', `低于 ${big(a.tier.goldLow)} 算缺`)}${fig('天赋神药', big(a.tier.talent), '', '', `低于 ${big(a.tier.talentLow)} 算缺`)}</div>`;
    const body = order.map(key => `<h3>${esc(key)} <span class="sec-hint">${groups.get(key).length} 件</span></h3>
          <div class="chips">${groups.get(key).sort((x, y) => y.item.Grade - x.item.Grade || x.item.SlotType - y.item.SlotType).map(d => h.gi(d.item, 'sm')).join('')}</div>`).join('');
    const main = a.dismantle.length ? sec('按做法分组', '「融」= 先强化到 +N 再分解，返还更多', body)
      : sec('按做法分组', '', empty('所有装备都有用处。', '主 C、魔兽双抗或末日之书支援，先全员穿满再谈分解。'), { flush: true });
    return `${head('用不上的装备按做法分组；要一次做完，去「一键升级 / 精炼 / 分解」同步给 F10 助手。', '<a class="btn" href="#settings">改「缺」的线</a><a class="btn" href="#grow">去同步给 F10 助手</a>')}${tabs('dismantle', a)}${answer}
      <div class="layout single"><div class="layout-main">${main}</div></div>
      ${foot('保留顺序', `<div>游戏锁 / 本地锁 / 正在穿 → 主 C 适配（已拥有的输出服装每人一套）→ 魔兽常规 ${a.settings.monsterCount} 人物抗、魔抗各一套 → 末日之书全员支援穿戴 → 末日垫位（没穿上的 SR 以上通用装备每部位留 ${a.settings.doomSpare} 件，给以后的新角色）→ 专武每种留一件。都用不上的才进分解。</div>`)}`;
  }

  const BODY = { ops, lock, wash, dismantle };

  App.register('grow', {
    render(el, param) {
      const a = App.analysis;
      const tab = BODY[param] ? param : 'ops';
      el.innerHTML = BODY[tab](a);
    },
    action(name) {
      if (name === 'ops-push') return void App.pushGearOps();
      if (name === 'lock-all') return void App.lockAll();
    },
  });
})();
