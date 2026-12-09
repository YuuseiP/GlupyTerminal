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

  function tabs(active, a) {
    const p = App.gearOps?.();
    const count = { ops: p ? p.counts.useful + p.counts.dismantle : 0, lock: a.counts.lockSuggest, wash: a.counts.wash, dismantle: a.counts.dismantle };
    return `<nav class="tabs">${TABS.map(([key, label]) => `<a href="#grow${key === 'ops' ? '' : `/${key}`}" class="${key === active ? 'on' : ''}">${label}<span class="count">${count[key] || ''}</span></a>`).join('')}</nav>`;
  }

  // ---------- 一键升级 / 精炼 / 分解：同步给 F10 助手按顺序执行 ----------
  function ops(a) {
    const p = App.gearOps?.();
    if (!p) return '<div class="empty-state">还没有装备分析（缺账号快照）。</div>';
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
    return `<div class="toolbar">
        <button class="btn primary lg" data-act="ops-push">${pushed ? '重新同步给 F10 助手' : '一键同步给 F10 助手'}</button>
        <small>${pushed ? `已于 ${h.when(pushed)}同步 · ` : ''}进游戏按 F10 →「养成」页，先确认「强化 + 精炼」；分解要在游戏里另点一次确认才会发出，游戏锁 / 本地锁 / 穿戴中的绝不分解</small>
      </div>
      <div class="kpis">
        <div class="kpi accent"><b>${c.useful}</b><span>件有用的要处理（强化 ${c.upgrade} · 精炼 ${c.refine}）</span></div>
        <div class="kpi good"><b>${c.done}</b><span>件有用的已到位</span></div>
        ${c.hold ? `<div class="kpi"><b>${c.hold}</b><span>件保留不投入（普通 / 高级占位、末日垫位）</span></div>` : ''}
        <div class="kpi ${fitN < c.useful ? 'warn' : 'good'}"><b>${fitN} / ${c.useful}</b><span>件按期望库存够</span></div>
        <div class="kpi"><b>${c.dismantle}</b><span>件分解（${c.melt} 件先强化）</span></div>
        ${gold ? `<div class="kpi ${gold.short ? 'bad' : ''}"><b>${big(Math.round(gold.need))}</b><span>金币 / 库存 ${big(gold.stock)}</span></div>` : ''}
        ${powder ? `<div class="kpi ${powder.short ? 'bad' : ''}"><b>${big(Math.round(powder.need))}</b><span>精炼粉末 / 库存 ${big(powder.stock)}</span></div>` : ''}
      </div>
      <div class="note tip">有用的强化到满级，再精炼到毕业面板的精炼档${cap > 0 ? `，但最多 ${cap} 分（在「设置 → 精炼目标上限」改）` : ''}，没有面板就 B/B/S 18 分；没用的强化到分解档位再分解；普通 / 高级品质的占位装备和末日垫位只保留不投入。</div>
      ${stopRow ? `<div class="note warn-note">按期望，做到第 ${p.stopAt + 1} 件「${esc(stopRow.item.name)}」时缺 ${esc(stopRow.lack.join('、'))}，助手会在那里停下；补够资源（或先分解回收精炼粉末）后再点一次，会从游戏里的实际状态接着做。</div>` : ''}
      ${p.parked?.length ? `<details class="more-list"><summary>材料绝版、停着 ${p.parked.length} 件：强化要的专用材料（魔兽 / 活动道具）没了，活动不复刻就拿不到，不再提示</summary>
        <div class="table-wrap"><table class="t"><thead><tr><th>装备</th><th>保留理由</th><th>现在</th><th>缺的材料</th></tr></thead><tbody>${p.parked.map(x => `<tr data-item="${esc(x.item.instance)}"><td>${itemCell(x.item)}</td><td>${reasonTags(x.reasons)}</td><td class="nowrap">+${x.level} · ${x.score} 分</td><td><small class="faint">${esc(x.gone.join('、'))}</small></td></tr>`).join('')}</tbody></table></div></details>` : ''}
      ${p.refused.length ? `<div class="note bad">${p.refused.length} 件被分析列进分解、但有游戏锁 / 本地锁 / 穿戴中，已从分解清单剔除：${p.refused.slice(0, 8).map(r => `${esc(r.item.name)}（${esc(r.why.join('、'))}）`).join('、')}</div>` : ''}
      ${p.hasEconomy ? '' : '<div class="note">快照里没有经济表（成长 / 精炼概率），消耗估不出来；采集器 1.2 以上会带。</div>'}
      ${p.resources.some(r => r.need || r.returns) ? `<div class="section-title"><h2>资源消耗</h2><span class="muted">期望值，按执行顺序对库存</span></div>
      <div class="table-wrap"><table class="t"><thead><tr><th>资源</th><th>强化</th><th>精炼</th><th>分解前强化</th><th>合计</th><th>库存</th><th>分解返还</th></tr></thead><tbody>
      ${p.resources.filter(r => r.need || r.returns).map(r => `<tr><td><b>${esc(r.name)}</b></td>
        <td class="num">${r.upgrade ? big(Math.round(r.upgrade)) : '<span class="faint">—</span>'}</td><td class="num">${r.refine ? big(Math.round(r.refine)) : '<span class="faint">—</span>'}</td>
        <td class="num">${r.melt ? big(Math.round(r.melt)) : '<span class="faint">—</span>'}</td>
        <td class="num">${r.short ? `<span class="tag bad">${big(Math.round(r.need))}</span>` : big(Math.round(r.need))}</td>
        <td class="num">${big(r.stock)}</td><td class="num">${r.returns ? `+${big(Math.round(r.returns))}` : '<span class="faint">—</span>'}</td></tr>`).join('')}
      </tbody></table></div>` : ''}
      <details class="more-list"><summary>有用的 ${c.useful} 件：强化 / 精炼清单（按 主C › 锁定 / 穿戴 › 魔兽 › 专武 › 末日支援 的顺序执行）</summary>
        <div class="table-wrap"><table class="t"><thead><tr><th>#</th><th>装备</th><th>保留理由</th><th>强化</th><th>精炼</th><th>预计消耗</th><th>库存</th></tr></thead><tbody>${p.useful.map(usefulRow).join('')}</tbody></table></div></details>
      ${p.hold?.length ? `<details class="more-list"><summary>保留不投入 ${c.hold} 件：普通 / 高级品质只为末日之书支援位或魔兽抗性套占位的，以及末日里没穿上、留给以后新角色的垫位——不强化、不精炼，也不分解</summary>
        <div class="table-wrap"><table class="t"><thead><tr><th>装备</th><th>保留理由</th><th>现在</th></tr></thead><tbody>${p.hold.map(holdRow).join('')}</tbody></table></div></details>` : ''}
      <details class="more-list"><summary>分解 ${c.dismantle} 件：先强化到档位再分解（档位：${esc(p.tier?.why ?? '—')}）</summary>
        <div class="table-wrap"><table class="t"><thead><tr><th>装备</th><th>做什么</th><th>预计消耗</th><th>分解返还</th><th>库存</th></tr></thead><tbody>${p.dismantle.map(meltRow).join('')}</tbody></table></div></details>
      <div class="note">消耗是期望值：强化每级按成功率算，精炼每点一次全部重随，到目标分的次数是几何分布，实际可能比期望多一倍。助手每件都按游戏里的实际状态发请求（游戏自带的连续强化 / 连续精炼），缺金币或精炼粉末就整段停下；魔兽 / 活动专用材料不够的装备归「材料绝版、停着」，不强化也不提示；每步记日志。分解前会再核对一遍游戏锁、本地锁、穿戴中和保护名单。</div>`;
  }

  // ---------- 建议锁定 ----------
  function lock(a) {
    return `<div class="toolbar">
        ${a.lockSuggest.length ? `<button class="btn primary" data-act="lock-all">全部锁定（${a.lockSuggest.length} 件）</button>` : ''}
        <small>副词条全对、品质够用的装备，锁给对应角色后不再洗、不再分给别人；F10 助手会拦截对它的洗词条 / 分解</small></div>
      ${a.lockSuggest.length ? `<div class="table-wrap"><table class="t"><thead><tr><th>装备</th><th>锁给</th><th>副词条</th><th>依据</th><th></th></tr></thead><tbody>
        ${a.lockSuggest.map(s => `<tr data-item="${esc(s.item.instance)}">
          <td><span class="who">${h.gi(s.item, 'sm')}<span><b>${esc(s.item.name)}</b><br><small>${esc(AI.tierName(s.item))} · ${esc(AI.SLOT[s.item.SlotType])}${s.item.Level ? ` · +${s.item.Level}` : ''}</small></span></span></td>
          <td>${h.who(s.uid)}</td><td>${h.subs(s.item, s.want.ids)}</td><td>${h.source(s.want)}</td>
          <td style="text-align:right"><button class="btn sm primary" data-act="lock" data-instance="${esc(s.item.instance)}" data-uid="${s.uid}">锁给 ${esc(s.name)}</button></td></tr>`).join('')}
        </tbody></table></div>` : '<div class="empty-state">没有新的完美适配装备需要锁定。</div>'}
      <div class="note">已锁 ${a.counts.locked} 件（本地锁存在 <code>captures/account/gear-locks.json</code>）。点任意装备可在右侧详情里单独锁定或解锁。</div>`;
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
    const head = '<thead><tr><th>#</th><th>装备</th><th>给谁</th><th>现在</th><th>目标</th><th>方案</th><th>期望消耗</th></tr></thead>';
    const b = a.washBudget;
    return `<div class="kpis">
        <div class="kpi warn"><b>${go.length}</b><span>件本期该洗</span></div>
        <div class="kpi"><b>${big(b.spend)}</b><span>计划花的精炼水晶</span></div>
        <div class="kpi"><b>${big(b.budget)}</b><span>本期上限（现有的 ${Math.round(a.settings.washBudgetShare * 100)}%）</span></div>
        <div class="kpi"><b>${big(b.crystals)}</b><span>现有精炼水晶</span></div>
      </div>
      <div class="note tip">按「收益 ÷ 期望水晶」排序；只洗传说和专武，顺序 毒蛇 &gt; 手部 &gt; 武器 &gt; 防具。洗词条在游戏里手动做，F10 助手会在洗出目标词条时提醒停手。</div>
      ${go.length ? `<div class="table-wrap" style="margin-top:12px"><table class="t">${head}<tbody>${go.map(washRow).join('')}</tbody></table></div>` : '<div class="empty-state" style="margin-top:12px">本期没有值得洗的装备。</div>'}
      ${later.length ? `<details class="more-list"><summary>超出本期预算的 ${later.length} 件（水晶攒够再洗）</summary>
        <div class="table-wrap"><table class="t">${head}<tbody>${later.map((w, i) => washRow(w, go.length + i)).join('')}</tbody></table></div></details>` : ''}`;
  }

  // ---------- 可分解 ----------
  function dismantle(a) {
    const groups = new Map();
    for (const d of a.dismantle) {
      if (!groups.has(d.action)) groups.set(d.action, []);
      groups.get(d.action).push(d);
    }
    const order = [...groups.keys()].sort((x, y) => (x === '直接分解' ? -1 : y === '直接分解' ? 1 : x.localeCompare(y, 'zh', { numeric: true })));
    return `<div class="kpis">
        <div class="kpi"><b>${a.dismantle.length}</b><span>件可分解</span></div>
        <div class="kpi"><b>${big(a.tier.gold)}</b><span>金币</span></div>
        <div class="kpi"><b>${big(a.tier.talent)}</b><span>天赋药</span></div>
        <div class="kpi"><b>${big(a.tier.rice)}</b><span>米饭</span></div>
      </div>
      <div class="note tip">档位：${esc(a.tier.why)}。「融」= 先强化到 +N 再分解，返还更多。要一次做完，去 <a href="#grow">一键升级 / 精炼 / 分解</a> 同步给 F10 助手。</div>
      ${a.dismantle.length ? order.map(key => `<div class="card" style="margin-top:12px;padding:12px 16px">
          <header style="margin-bottom:8px"><h2 style="font-size:14px">${esc(key)}</h2><small>${groups.get(key).length} 件</small></header>
          <div class="chips">${groups.get(key).sort((x, y) => y.item.Grade - x.item.Grade || x.item.SlotType - y.item.SlotType).map(d => h.gi(d.item, 'sm')).join('')}</div></div>`).join('')
        : '<div class="empty-state" style="margin-top:12px">所有装备都有用处（主 C、魔兽双抗或末日之书支援），先全员穿满再谈分解。</div>'}
      <div class="note">保留顺序：游戏锁 / 本地锁 / 正在穿 → 主 C 适配（已拥有的输出服装每人一套）→ 魔兽常规 ${a.settings.monsterCount} 人物抗、魔抗各一套 → 末日之书全员支援穿戴 → 末日垫位（没穿上的 SR 以上通用装备每部位留 ${a.settings.doomSpare} 件，给以后的新角色）→ 专武每种留一件。都用不上的才进分解。</div>`;
  }

  const BODY = { ops, lock, wash, dismantle };

  App.register('grow', {
    render(el, param) {
      const a = App.analysis;
      const tab = BODY[param] ? param : 'ops';
      el.innerHTML = `<div class="page-head"><div class="titles"><div class="eyebrow">自动化 · 养成</div><h1>装备养成</h1>
        <p class="lede">强化、精炼、分解一次算好交给游戏内助手执行；锁定、洗词条、分解的依据都按 GameKee 毕业面板。</p></div></div>
        ${tabs(tab, a)}${BODY[tab](a)}`;
    },
    action(name) {
      if (name === 'ops-push') return void App.pushGearOps();
      if (name === 'lock-all') return void App.lockAll();
    },
  });
})();
