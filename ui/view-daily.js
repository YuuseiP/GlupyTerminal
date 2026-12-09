// 「日常」页：一键清日常 / 活动（F10 助手 0.4.0 起在游戏里执行，按游戏自己的「全部领取」「扫荡」函数逐项做）
// 助手 0.4.2 起每项带 ready；0.6.0 起再带 untested（新做 · 待测试）和 defaultOn（默认开关，与分类无关）。页面只分两个选项卡「待测试 | 已实现」：
// 待测试每项右边有「已实现」按钮，点了记进 daily-plan.json 的 tested、移到已实现（可改回）；未实现（ready 为假）折在待测试页底下；
// 重复执行时助手先查游戏状态，已经做过的标 already（已做过，自动跳过）；lastAt / lastResult 是上次真正做了的时间和结果。
// 项目清单和每项状态来自助手写的 captures/account/daily-status.json（经 /api/app-status 的 daily 字段）；
// 开关写 daily-plan.json（/api/daily-plan，只记与默认不同的项，连同 options 选项一起写），「开始 / 停止」写 daily-run.json（/api/daily-run，nonce 区分每次点击）。
// 开关和选项都以 captures/account/daily-plan.json 为准：页面打开时读一次，改了就整份写回（助手 3 秒内读到，下一轮生效）。
// 页面上的开关不照助手报来的 enabled 显示：助手 3 秒读一次计划、平时 5 秒才写一次状态，页面 3 秒拉一次状态，
// 照它显示的话刚拨的开关会被旧状态弹回去，这时再拨别的项还会按旧状态整份重写计划、把前一次改动冲掉（12-04 修）。
// 助手报来的和计划不一样时，在那一项旁边标「游戏里现在：开 / 关」（助手还没读到，或在 F10 里临时改过）。
// 助手 0.6.4 起 daily-status.json 多 events / eventsAt（「活动一览 / 活动收尾」两项写），页面显示「活动一览」卡片。
(function () {
  'use strict';
  const h = App.h;
  const { esc, when } = h;
  const STATE = {
    run: ['进行中', 'warn'], done: ['完成', 'good'], already: ['已做过，跳过', ''], none: ['没有可做的', ''], skip: ['跳过', ''], fail: ['失败', 'bad'],
  };
  let lastKey = '';
  let pending = null; // 刚点了开始 / 停止，等助手接手
  let pendingAt = 0, pendingStarted = null; // 点的时候的时刻、助手上一轮的开始时间

  const daily = () => App.status?.daily ?? null;

  // ---- daily-plan.json：开关（off / on，只记与默认不同的项）和选项（options）----
  let planOptions = null, planOff = null, planOn = null, planOrder = null, planTested = null, planLoad = null, planSeq = 0;
  // 0.6.11：「活动小游戏」「活动兑换（箱子）」合成「活动兑换 / 小游戏」（eventspend）。旧计划的开关迁过来（和助手读计划的规则相同）：
  // 兑换的开关给合并项；小游戏的开关给选项 eventSpendGames（没设过才迁）；旧 id 迁完就去掉
  function migrateEventSpend(off, on, options) {
    const legacy = ['eventexchange', 'eventgame'];
    if (!legacy.some(id => off.has(id) || on.has(id))) return;
    if (!off.has('eventspend') && !on.has('eventspend')) {
      if (off.has('eventexchange')) off.add('eventspend');
      else if (on.has('eventexchange')) on.add('eventspend');
    }
    if (!('eventSpendGames' in options)) {
      if (on.has('eventgame')) options.eventSpendGames = true;
      else if (off.has('eventgame')) options.eventSpendGames = false;
    }
    legacy.forEach(id => { off.delete(id); on.delete(id); });
  }
  async function readPlan() {
    const seq = planSeq;
    try {
      const r = await fetch(`/captures/account/daily-plan.json?at=${Date.now()}`, { cache: 'no-store' });
      const plan = r.ok ? await r.json() : null;
      if (seq !== planSeq) return; // 读的时候页面又存过一次：以刚存的为准
      planOptions = plan && typeof plan.options === 'object' && plan.options ? plan.options : {};
      planOff = new Set(Array.isArray(plan?.off) ? plan.off : []);
      planOn = new Set(Array.isArray(plan?.on) ? plan.on : []);
      migrateEventSpend(planOff, planOn, planOptions);
      planOrder = Array.isArray(plan?.order) ? plan.order.map(String) : null; // 0.6.11：执行顺序，没存过就是 null（助手报来的默认顺序）
      planTested = new Set(Array.isArray(plan?.tested) ? plan.tested.map(String) : []); // 待测试页点过「已实现」的项（只页面用，助手不读）
    } catch { planOptions = planOptions ?? {}; }
  }
  // 同时有几处要读时共用一次（以前第二处直接返回，存的时候选项可能还没读到）
  function loadPlan() {
    if (!planLoad) planLoad = readPlan().finally(() => { planLoad = null; });
    return planLoad;
  }
  const opt = (key, def) => (planOptions && key in planOptions ? planOptions[key] : def);
  // 选项的当前值：没设过时看旧键（autoBattleMode 是 0.6.3 前镜中之战 / 竞技场共用的场数模式，助手也照样回退）
  const optOf = o => (o.legacy && planOptions && !(o.key in planOptions) && o.legacy in planOptions ? planOptions[o.legacy] : opt(o.key, o.def));
  const BATTLE_MODES = [[0, '只打够今天每日 / 每周任务要的场数'], [1, '免费票全部打完'], [2, '自定义场数（填在下一行）']];
  const battleInfo = () => daily()?.battle ?? null; // 助手 0.6.3 起报：加速上限、每场张数、现有免费票
  const pvpMode = () => Number(optOf(OPTIONS.find(o => o.key === 'pvpMode')));
  const pvpBoostOf = b => { const v = Number(opt('pvpBoost', 1)); return v > 0 ? v : (b?.pvpBoostGame ?? 1); };
  function pvpBoostHint() {
    const b = battleInfo();
    const base = '与游戏自动战斗弹窗里的「加速」相同：每场扣「倍率 × 每场张数」张免费票（如 20 倍 × 2 场 = 40 张）；超过游戏上限按上限打';
    if (!b) return `${base}。加速上限、现有免费票要游戏里的助手（0.6.3 起）跑过一次一键日常后才报上来`;
    const per = b.pvpTicketsPerBattle * pvpBoostOf(b);
    const free = b.pvpFree ?? null;
    return `${base}。游戏上限 ${b.pvpBoostMax} 倍${free != null ? `；现在免费票 ${free} 张，按当前倍率最多打 ${Math.floor(free / per)} 场` : ''}`;
  }
  // 每个选项挂在一项任务上：那项不在助手清单里（旧版助手）就不显示
  const OPTIONS = [
    { key: 'trapAutoSell', task: 'trap', def: false, label: '渔笼收获时自动卖鱼', hint: '关着时鱼篓满了就收不了（与游戏每日结算的「自动出售」相同）' },
    { key: 'myroomScene', task: 'myroom', def: true, label: '「进入小屋」服务器没计数时，真的进一次小屋场景', hint: '先只发进小屋的请求；任务没涨才切进小屋、停 3 秒再关掉回大厅' },
    { key: 'pvpMode', legacy: 'autoBattleMode', task: 'pvpauto', def: 0, label: '镜中之战：打多少场', hint: '游戏自带的后台自动战斗，只用免费票；场数超过免费票够打的就打到免费票用完；输赢不管；兜底一轮最多 40 场，付费票 / 钻石一少、免费票多扣立刻取消并醒目提醒', choices: BATTLE_MODES },
    { key: 'pvpCount', task: 'pvpauto', def: 5, min: 1, max: 40, unit: '场', mode: 'pvpMode', label: '镜中之战：自定义场数', hint: '填了就自动切到「自定义场数」；最多 40 场（兜底），免费票不够时打到用完为止', active: () => pvpMode() === 2 },
    { key: 'pvpBoost', task: 'pvpauto', def: 1, min: 1, max: 999, unit: '倍', label: '镜中之战：每场消耗几倍门票', hint: pvpBoostHint },
    { key: 'colosseumMode', legacy: 'autoBattleMode', task: 'colosseumauto', def: 0, label: '黄金竞技场：打多少场', hint: '同镜中之战，每场 1 张免费票（竞技场没有加速）；本赛季不限次数时「免费票全部打完」按任务场数算；输赢不管，兜底一轮最多 100 场', choices: BATTLE_MODES },
    { key: 'colosseumCount', task: 'colosseumauto', def: 5, min: 1, max: 100, unit: '场', mode: 'colosseumMode', label: '黄金竞技场：自定义场数', hint: '填了就自动切到「自定义场数」；最多 100 场（兜底）', active: () => Number(optOf(OPTIONS.find(o => o.key === 'colosseumMode'))) === 2 },
    { key: 'eventSpendGames', task: 'eventspend', def: false, label: '领取活动兑换奖励：也玩活动小游戏', hint: '关（默认）：只兑换，不花背包里的活动道具；开：先玩开放中的骰子盘、宾果、拼图等（花活动道具，轮盘只转免费次数，竞速 / 跑酷 / 躲避领每天一次的快速完成），玩完再兑（0.6.11 起，原「活动小游戏」一项）' },
    { key: 'exchangeAll', task: 'eventspend', def: false, label: '活动兑换：代币全部换完', hint: '开：不给活动商店的限购商品留代币，能兑的全部兑完（翻页上限放宽到 200 页）；关（默认）：先给活动商店里还没买满的限购商品留够代币；兑换剩不到 24 小时、商店也不比它晚结束时不再留，全部兑掉（助手 0.6.4 起）' },
    { key: 'eventGameMax', task: 'eventspend', def: 100, label: '活动小游戏：每个小游戏最多玩几次', hint: '骰子盘一次 = 掷一次；宾果 / 拼图一次就把道具全用掉（与游戏的「全部」相同）；只花背包里的活动道具', choices: [[10, '最多 10 次'], [30, '最多 30 次'], [100, '最多 100 次（默认）'], [300, '最多 300 次']] },
  ];
  const COUNSEL_MODES = [[0, '自动：挑还能涨的，离升级最近的先做'], [1, '按名单：只咨询下面勾进名单的，按名单顺序']];
  const counselList = () => (Array.isArray(opt('counselList', [])) ? opt('counselList', []) : []).map(Number).filter(Boolean);

  // 好感（助手 0.5.4）：游戏里的助手用游戏自己的判断函数统计每件好感服装能不能涨，写 captures/account/friendship.json
  // （进游戏约 20 秒后、每 10 分钟、一键日常每轮跑完后更新）；页面直接读这个文件，15 秒最多读一次
  let friend = null, friendReadAt = 0, friendLoading = false;
  const foldOpen = new Set(['grow']); // 展开着的折叠块（好感各段、待测试页底下的「未实现」）；重画时保留
  async function loadFriend(force) {
    if (friendLoading || (!force && Date.now() - friendReadAt < 15000)) return;
    friendLoading = true;
    try {
      const r = await fetch(`/captures/account/friendship.json?at=${Date.now()}`, { cache: 'no-store' });
      friend = r.ok ? await r.json() : null;
    } catch { /* 本地服务没响应：保留上次读到的 */ }
    friendLoading = false;
    friendReadAt = Date.now();
  }
  document.addEventListener('toggle', e => {
    const id = e.target?.dataset?.fs;
    if (id) e.target.open ? foldOpen.add(id) : foldOpen.delete(id);
  }, true);

  function friendHtml() {
    if (!friend || friend.kind !== 'friendship' || !Array.isArray(friend.items)) {
      return `<section class="card" style="margin-top:16px"><header><h2>好感（还能不能涨）</h2></header>
        <div class="list"><div class="muted">还没有好感统计：需要游戏内助手 0.5.4 起，进游戏约 20 秒后会写 <code>captures/account/friendship.json</code>。</div></div></section>`;
    }
    const [cap1, cap2, cap3] = Array.isArray(friend.caps) && friend.caps.length === 3 ? friend.caps : [null, null, null];
    const items = friend.items;
    const by = block => items.filter(x => x.block === block);
    const name = x => `${x.char ? `<b>${esc(x.char)}</b> · ` : ''}${esc(x.costume || `服装 ${x.costumeId}`)}`;
    const grow = by('grow').sort((a, b) => (b.canQuick - a.canQuick) || ((a.need ? a.need - a.exp : 1e9) - (b.need ? b.need - b.exp : 1e9)) || (b.level - a.level));
    const awake = by('awake'), potential = by('potential'), max = by('max'), unowned = by('unowned');
    const quickToday = grow.filter(x => x.canQuick).length;
    const todayDone = grow.filter(x => !x.todayLeft).length;
    // 还能涨的：之后会卡在哪（上限低于最终上限时）
    const nextBlock = x => x.cap >= cap3 ? '' : !x.awake ? `到 Lv${x.cap} 后要觉醒角色` : !x.potentialFull ? `到 Lv${x.cap} 后要服装潜能全开` : '';
    const todayText = x => x.canQuick ? '<span class="tag good">今天能快速咨询</span>'
      : !x.todayLeft ? '<span class="tag">今天已咨询</span>'
      : !x.quickUnlocked ? `<span class="tag warn">快速咨询没解锁（普通咨询 ${x.sessions}/${friend.quickUnlock || '?'} 段）</span>`
      : '<span class="tag">咨询次数用完</span>';
    const listIds = counselList();
    const inList = new Set(listIds);
    const mode = Number(opt('counselMode', 0)) === 1 ? 1 : 0;
    const pick = x => `<label class="switch"><input type="checkbox" data-act="counsel-pick" data-id="${x.id}" ${inList.has(x.id) ? 'checked' : ''}><i></i><span>${inList.has(x.id) ? `第 ${listIds.indexOf(x.id) + 1}` : '—'}</span></label>`;
    const byId = new Map(items.map(x => [x.id, x]));
    const counselTask = (daily()?.tasks ?? []).find(t => t.id === 'counsel');
    const counselHtml = `<div class="note" style="margin-top:12px"><b>一键日常「快速咨询」</b>：${counselTask ? (isOn(counselTask) ? '<span class="tag good">开着</span>' : '<span class="tag">关着（留给你自己咨询）</span>') : '<span class="tag">助手清单里还没有这一项</span>'}
      · 挑法 <select data-optsel="counselMode">${COUNSEL_MODES.map(([v, text]) => `<option value="${v}" ${mode === v ? 'selected' : ''}>${esc(text)}</option>`).join('')}</select>
      <br><small>名单（${listIds.length} 件，按勾选先后排）：${listIds.length ? listIds.map((id, i) => `${i + 1}. ${byId.get(id) ? name(byId.get(id)) : `好感服装 ${id}`} <a href="javascript:void 0" data-act="counsel-drop" data-id="${id}">移出</a>`).join(' · ') : '还没有：在下面「还能涨」表格的「名单」列勾选'}。名单里卡上限 / 今天咨询过 / 没解锁快速咨询的照样跳过。</small></div>`;
    const growRows = grow.map(x => `<tr><td class="nowrap">${pick(x)}</td><td>${name(x)}</td><td class="nowrap">Lv${x.level} / ${x.cap}</td>
      <td class="nowrap">${x.need ? `${x.exp} / ${x.need}` : x.exp}</td><td>${todayText(x)}</td><td class="muted"><small>${esc(nextBlock(x))}</small></td></tr>`).join('');
    const blockedRows = list => list.map(x => `<tr><td>${name(x)}</td><td class="nowrap">Lv${x.level} / ${x.cap}</td><td class="muted"><small>${x.need ? `经验 ${x.exp} / ${x.need}（满了也进不去）` : ''}</small></td></tr>`).join('');
    const section = (id, title, sub, list, head, rows) => list.length === 0 ? '' : `<details class="more-list" data-fs="${id}" ${foldOpen.has(id) ? 'open' : ''}>
      <summary>${esc(title)}（${list.length} 件）${sub ? ` · ${esc(sub)}` : ''}</summary>
      <div class="table-wrap"><table class="t"><thead><tr>${head.map(c => `<th>${c}</th>`).join('')}</tr></thead><tbody>${rows}</tbody></table></div></details>`;
    return `<section class="card" style="margin-top:16px"><header><h2>好感（还能不能涨）</h2><span class="muted">游戏里的助手 ${esc(when(friend.at))} 用游戏自己的判断统计；进游戏约 20 秒后、每 10 分钟、一键日常跑完后更新</span></header>
      <div class="kpis">
        <div class="kpi good"><b>${grow.length}</b><span>件还能涨（今天能快速咨询 ${quickToday}，已咨询 ${todayDone}）</span></div>
        <div class="kpi ${awake.length ? 'warn' : ''}"><b>${awake.length}</b><span>件卡在 Lv${cap1 ?? '?'}：要觉醒角色</span></div>
        <div class="kpi ${potential.length ? 'warn' : ''}"><b>${potential.length}</b><span>件卡在 Lv${cap2 ?? '?'}：要服装潜能全开</span></div>
        <div class="kpi"><b>${max.length}</b><span>件已满级 Lv${cap3 ?? '?'}</span></div>
        <div class="kpi"><b>${friend.ap >= 0 ? friend.ap : '?'}${friend.maxAp ? ` / ${friend.maxAp}` : ''}</b><span>今天咨询次数还剩</span></div>
      </div>
      <div class="note" style="margin-top:12px">好感按服装算，上限分三段：拥有服装 → Lv${cap1 ?? '?'}；角色觉醒后 → Lv${cap2 ?? '?'}；这件服装潜能节点全开后 → Lv${cap3 ?? '?'}。等级到了当前上限，咨询和送礼的经验都进不去。每件服装每天只能咨询 ${friend.perCostume || 1} 次，快速咨询要先普通咨询 ${friend.quickUnlock || '?'} 段。没拥有的服装 ${unowned.length} 件不列。</div>
      ${counselHtml}
      ${section('grow', '还能涨', '今天能快速咨询的排前面，其余按离升级最近排', grow, ['名单', '角色 · 服装', '等级 / 当前上限', '经验', '今天', '之后'], growRows)}
      ${section('awake', '要觉醒角色才能继续涨', `卡在 Lv${cap1 ?? '?'}`, awake, ['角色 · 服装', '等级 / 上限', ''], blockedRows(awake))}
      ${section('potential', '要服装潜能全开才能继续涨', `卡在 Lv${cap2 ?? '?'}`, potential, ['角色 · 服装', '等级 / 上限', ''], blockedRows(potential))}
      ${section('max', '已满级', `Lv${cap3 ?? '?'}`, max, ['角色 · 服装', '等级 / 上限', ''], blockedRows(max))}
    </section>`;
  }
  // 安装记录（0.6.12）：一键安装插件时写的 captures/build/installed-plugin.json（哈希 + 时间）；每 15 秒最多读一次
  let installed = null, installedReadAt = 0;
  async function loadInstalled() {
    if (Date.now() - installedReadAt < 15000) return;
    installedReadAt = Date.now();
    try {
      const r = await fetch(`/captures/build/installed-plugin.json?at=${Date.now()}`, { cache: 'no-store' });
      installed = r.ok ? await r.json() : null;
    } catch { /* 本地服务没响应：保留上次读到的 */ }
  }
  // 装的版本和游戏里跑的不一样（游戏没开，或开着但还没重开）：清单还是旧的，提示进一次游戏
  function buildNoteHtml(d) {
    const want = typeof installed?.hash === 'string' ? installed.hash.slice(0, 16) : '';
    if (!want || !d) return '';
    if (d.build === want) return '';
    const have = d.build ? `游戏里跑的是另一版（${esc(d.build)}）` : '游戏里跑的插件没报版本（是旧版）';
    return `<div class="note warn-note" style="margin-top:16px">★ 插件已装新版（${esc(want)}，记录于 ${esc(when(installed.at))}），${have}：下面的清单和结果还是旧的，进一次游戏让助手重新报清单。</div>`;
  }
  const pluginBlocked = () => (App.status?.plugin?.name ?? '').includes('未适配'); // 助手 0.4.3：客户端没适配时插件已停用
  const pluginOn = () => App.status?.plugin?.state === 'on' && !pluginBlocked();
  const nonce = () => `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`;

  async function post(path, body) {
    try {
      const r = await fetch(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(x => x.json());
      if (!r.ok) App.toast(r.error || '保存失败');
      return r.ok;
    } catch { App.toast('本地服务没有响应'); return false; }
  }

  // 只记和助手默认不同的开关（默认 = 助手报来的 defaultOn；0.6.0 前的助手没有它，按 ready 算）：以后某项改了默认，
  // 没动过它的会跟着新默认走，不会被以前存下的「关」压住。选项 options 整份一起写
  const defaultOf = t => ('defaultOn' in t ? t.defaultOn === true : t.ready === true);
  // 这一项按计划开着没有：与助手读计划的算法相同（off 优先，再 on，都没有就按默认）；计划还没读到时先照助手报来的
  const isOn = t => (planOff === null ? t.enabled === true : planOff.has(t.id) ? false : planOn.has(t.id) ? true : defaultOf(t));
  // 执行顺序（0.6.11）：「↑ ↓」存进 daily-plan.json 的 order（全部项目的 id，按先后）；没存过（null）就是助手报来的默认顺序。
  // 页面先按它排、不等助手回报；没列进 order 的（助手新加的项）接在后面
  function orderTasks(list) {
    if (!planOrder) return list;
    const rank = new Map(planOrder.map((id, i) => [id, i]));
    return list.map((t, i) => ({ t, k: rank.has(t.id) ? rank.get(t.id) : planOrder.length + i }))
      .sort((a, b) => a.k - b.k).map(x => x.t);
  }
  // 分组（0.6.12）：两个选项卡「待测试 | 已实现」。待测试 = 助手标了 untested、还没点「已实现」的项；已实现 = 其余 ready 的项；
  // 未实现（ready 为假）折在待测试页底下。活动项在两页里各分「能直接领 / 需要兑换」两段。抓手拖动只在同一段（group）里互换位置
  const isAct = t => t.group === '活动';
  const testing = t => t.ready === true && t.untested === true && !planTested?.has(t.id);
  const tabOf = t => (t.ready !== true ? 'todo' : testing(t) ? 'new' : 'done');
  // 活动不单独成段（用户 12-07 定）：和别的项一样，只按待测试 / 已实现分组，活动项显示「活动」标签
  const groupOf = t => tabOf(t);
  const SECTION_DEFS = {
    'act-claim': { title: '活动 · 能直接领', sub: '满足条件点一下就拿到：「领取奖励和代币」（活动一览、烟花、商店免费、活动任务，邮件后面还会再补领一遍；没有的那段不显示）' },
    'act-spend': { title: '活动 · 需要兑换', sub: '用背包里的免费道具 / 活动代币兑换：「领取活动兑换奖励」（小游戏要在选项里打开，会花道具）' },
    'new': { title: '新做 · 待测试', sub: '助手 0.6.0 新做或按你的要求改过、还没在游戏里实机跑过的；在游戏里跑过、确认没问题后点右边的「已实现」，移到已实现页。花行动力 / 门票、要你决定的默认关，其余默认开', cls: 'warn' },
    'done': { title: '已实现', sub: '做好并在游戏里实机跑过的；点「改回待测试」可以放回去重测。重复执行时先查游戏状态，已经做过的自动跳过' },
    'todo': { title: '未实现', sub: '旧做法，还没按你的要求逐项改好，默认关闭（可以手动打开试）' },
  };
  const TABS = [['new', '待测试'], ['done', '已实现']];
  let dailyTab = 'new'; // 当前选项卡（只影响页面显示，不影响助手）；重画时保留
  // 选项卡条：待测试 | 已实现，右边的数字是这一页的项目数（未实现不算，折在待测试页底下）
  function tabBarHtml(tasks) {
    const count = k => tasks.filter(t => tabOf(t) === k).length;
    const empty = !tasks.some(t => tabOf(t) === dailyTab);
    return `<div class="tabs" style="margin-top:16px">${TABS.map(([k, label]) => `<a href="javascript:void 0" data-act="daily-tab" data-tab="${k}" class="${dailyTab === k ? 'on' : ''}">${esc(label)}<span class="count">${count(k)}</span></a>`).join('')}</div>${empty ? '<div class="note">这一页现在没有项目</div>' : ''}`;
  }
  async function savePlan(d, changedId, on, optionPatch, orderIds, testedPatch) {
    if (planOff === null) await loadPlan();
    if (planOff === null) { // 读不到计划文件（本地服务没响应）：退回按助手报来的开关算
      planOff = new Set(); planOn = new Set();
      for (const t of d?.tasks ?? []) if ((t.enabled === true) !== defaultOf(t)) (t.enabled ? planOn : planOff).add(t.id);
    }
    const off = new Set(planOff), onSet = new Set(planOn);
    if (changedId) {
      const task = (d?.tasks ?? []).find(t => t.id === changedId);
      off.delete(changedId); onSet.delete(changedId);
      if (!task || on !== defaultOf(task)) (on ? onSet : off).add(changedId);
    }
    const options = { ...(planOptions ?? {}), ...(optionPatch ?? {}) };
    // 「已实现」（0.6.12）：testedPatch = { id, on }。每次存都整份带上 tested，免得别的开关存的时候把它冲掉
    const tested = new Set(planTested ?? []);
    if (testedPatch) { if (testedPatch.on) tested.add(testedPatch.id); else tested.delete(testedPatch.id); }
    // 先改页面上的，连着拨几项时后一次在前一次的基础上改；没存上再按文件读回来
    if (orderIds !== undefined) planOrder = orderIds; // undefined = 不改顺序；null = 恢复默认
    planOff = off; planOn = onSet; planOptions = options; planTested = tested; planSeq++;
    const ok = await post('/api/daily-plan', { kind: 'daily-plan', at: new Date().toISOString(), off: [...off], on: [...onSet], options, order: planOrder, tested: [...tested] });
    if (!ok) await loadPlan();
    return ok;
  }

  const lastText = t => {
    if (!t.lastAt) return '';
    const at = new Date(t.lastAt);
    const pad = n => String(n).padStart(2, '0');
    return `上次 ${pad(at.getMonth() + 1)}-${pad(at.getDate())} ${pad(at.getHours())}:${pad(at.getMinutes())}：${t.lastResult ?? ''}`;
  };

  // 抓手（0.6.11）：按住拖到同一组的别的项上放下；一键日常在跑时不能拖
  const gripHtml = (t, move) => (move ? `<span class="grip" data-grip="${esc(t.id)}" draggable="${move.can ? 'true' : 'false'}" title="${move.can ? '按住拖动，只能拖到同一组里放下（一键日常按这个顺序做）' : '一键日常在跑，先停下再拖'}">⠿</span>` : '');
  // 「已实现」按钮（0.6.12）：待测试的项在游戏里跑过、确认没问题后点，移到已实现页；已实现页里点过的可以改回待测试
  function confirmHtml(t) {
    if (tabOf(t) === 'new') return `<br><button class="btn sm" data-act="daily-confirm" data-id="${esc(t.id)}" data-on="1" title="在游戏里实机跑过、确认没问题后点，移到「已实现」页">已实现</button>`;
    if (planTested?.has(t.id)) return `<br><button class="btn sm" data-act="daily-confirm" data-id="${esc(t.id)}" data-on="0" title="点错了或要重测，放回「待测试」页">改回待测试</button>`;
    return '';
  }
  function taskRow(t, running, showGroup, canRun, move) {
    const [label, cls] = STATE[t.state] ?? ['', ''];
    // 正在做：显示助手报的实时进度（0.6.6 起，如后台战斗第几场、预计几点结束），没有就写「正在做…」
    const result = t.state === 'run' ? `<span class="warn-text">${esc(t.live || t.result || '正在做…')}</span>`
      : t.state ? esc(t.result ?? '') : `<span class="faint">${esc(lastText(t))}</span>`;
    const on = isOn(t);
    // 游戏开着、助手报来的和计划不一样：刚改的助手还没读到（3 秒读、5 秒报），或在 F10 里临时改过（只管本次游戏）
    const live = pluginOn() && planOff !== null && (t.enabled === true) !== on
      ? ` <span class="tag warn" title="刚改的设置助手 3 秒内读到、5 秒内报上来；一直不变多半是在游戏 F10 里临时改过（只管本次游戏）">游戏里现在：${t.enabled ? '开' : '关'}</span>` : '';
    return `<tr class="${on ? '' : 'faint'}" data-row="${esc(t.id)}" data-group="${groupOf(t)}">
      <td><label class="switch"><input type="checkbox" data-act="daily-toggle" data-id="${esc(t.id)}" ${on ? 'checked' : ''} ${running ? 'disabled' : ''}><i></i><span>${on ? '开' : '关'}</span></label></td>
      <td>${running && t.state === 'run'
        ? '<button class="btn sm danger" data-act="daily-stop" title="中断正在做的这一项并停下这一轮（后台战斗会调游戏自己的取消）">中断</button>'
        : `<button class="btn sm" data-act="daily-one" data-id="${esc(t.id)}" ${canRun ? '' : 'disabled'} title="只做这一项（关着的也做），用来单独测试">执行</button>`}</td>
      <td class="nowrap">${gripHtml(t, move)}</td>
      <td><b>${esc(t.name)}</b>${showGroup && t.group ? ` <span class="tag">${esc(t.group)}</span>` : ''}${t.spends ? ' <span class="tag warn">花行动力 / 门票</span>' : ''}${'defaultOn' in t && !t.defaultOn ? ' <span class="tag">默认关</span>' : ''}${live}<br><small class="faint">${esc(t.desc ?? '')}</small></td>
      <td class="nowrap">${label ? `<span class="tag ${cls}">${label}</span>` : '<span class="faint">—</span>'}${confirmHtml(t)}</td>
      <td><small>${result}</small>${t.alert ? `<div class="daily-alert">★ ${esc(t.alert)}</div>` : ''}</td></tr>`;
  }

  // 「活动一览」卡片（助手 0.6.4 起）：daily-status.json 的 events，由游戏里的「活动一览 / 活动收尾」两项写；
  // 剩余时间按 endsAt 现算（助手报的 hoursLeft 是它跑的那一刻），3 天内结束的标红，快结束还有剩的（leftover）单独一行提醒。
  const WARN_HOURS = 72;
  function leftText(hours) {
    if (!(hours > 0)) return '已结束';
    if (hours < 1) return '剩不到 1 小时';
    const total = Math.floor(hours), days = Math.floor(total / 24), rest = total % 24;
    return days ? `剩 ${days} 天${rest ? ` ${rest} 小时` : ''}` : `剩 ${rest} 小时`;
  }
  function eventsHtml(d) {
    const list = Array.isArray(d?.events) ? d.events : null;
    if (list === null) return '';
    const now = Date.now();
    const hoursOf = e => { const t = Date.parse(e.endsAt); return Number.isFinite(t) ? (t - now) / 3600000 : Number(e.hoursLeft); };
    const rows = list.map(e => ({ ...e, hours: hoursOf(e) })).filter(e => e.hours > 0).sort((a, b) => a.hours - b.hours);
    const soonLeft = rows.filter(e => e.hours <= WARN_HOURS && e.leftover);
    const head = `<header><h2>活动一览${rows.length ? ` <span class="tag">${rows.length} 个</span>` : ''}</h2><span class="muted">${d?.eventsAt ? `游戏里的助手在 ${esc(when(d.eventsAt))} 列的` : '游戏里的助手列的'}（和游戏「活动」界面同一份清单，一键日常先列活动 → 再领取 → 再兑换，邮件之后「活动收尾」再补一遍）；剩余时间按现在算，要进游戏跑一次才会刷新进度</span></header>`;
    if (!rows.length) return `<section class="card" style="margin-top:16px">${head}<div class="list"><div class="muted">现在没有开放中的活动</div></div></section>`;
    return `<section class="card" style="margin-top:16px">${head}
      ${soonLeft.length ? `<div class="daily-alert" style="margin:0 0 8px">★ ${soonLeft.length} 个活动 3 天内结束还有剩：${soonLeft.map(e => `${esc(e.name)}（${esc(leftText(e.hours))}）${esc(e.leftover)}`).join('；')}</div>` : ''}
      <div class="table-wrap"><table class="t"><thead><tr><th>活动</th><th style="width:96px">类型</th><th style="width:120px">还剩</th><th>谁来做</th><th>现在</th></tr></thead><tbody>${rows.map(e => {
        const soon = e.hours <= WARN_HOURS;
        const who = e.task
          ? `${esc(e.taskName || e.task)}${e.taskOn ? '' : ' <span class="tag">这项关着</span>'}`
          : '<span class="faint">助手不处理</span>';
        const banner = e.banner && e.banner !== e.name ? `<br><small class="faint">${esc(e.banner)}</small>` : '';
        return `<tr><td><b>${esc(e.name || `活动 ${e.eventId}`)}</b>${banner}</td><td><span class="tag">${esc(e.typeName || '')}</span></td>
          <td class="nowrap">${soon ? `<span class="tag bad">${esc(leftText(e.hours))}</span>` : esc(leftText(e.hours))}</td>
          <td>${who}${e.note ? `<br><small class="faint">${esc(e.note)}</small>` : ''}</td>
          <td><small>${esc(e.state || '')}</small>${e.leftover ? `<br><small ${soon ? 'style="color:var(--bad)"' : 'class="muted"'}>${soon ? '★ ' : ''}${esc(e.leftover)}</small>` : ''}</td></tr>`;
      }).join('')}</tbody></table></div></section>`;
  }

  function optionsHtml(tasks, running) {
    const ids = new Set(tasks.map(t => t.id));
    const list = OPTIONS.filter(o => ids.has(o.task));
    if (!list.length) return '';
    const taskName = id => tasks.find(t => t.id === id)?.name ?? id;
    const rows = list.map(o => {
      const v = optOf(o);
      const choices = typeof o.choices === 'function' ? o.choices() : o.choices;
      const active = o.active ? o.active() : true;
      const control = choices
        ? `<select data-optsel="${esc(o.key)}" ${running ? 'disabled' : ''}>${choices.map(([val, text]) => `<option value="${val}" ${Number(v) === val ? 'selected' : ''}>${esc(text)}</option>`).join('')}</select>`
        : o.max
          ? `<input type="number" data-optnum="${esc(o.key)}" min="${o.min}" max="${o.max}" step="1" value="${Number(v) || o.def}" ${running ? 'disabled' : ''}> ${esc(o.unit ?? '')}`
          : `<label class="switch"><input type="checkbox" data-act="daily-opt" data-key="${esc(o.key)}" data-type="bool" ${v ? 'checked' : ''} ${running ? 'disabled' : ''}><i></i><span>${v ? '开' : '关'}</span></label>`;
      const hint = typeof o.hint === 'function' ? o.hint() : o.hint;
      return `<tr class="${active ? '' : 'faint'}"><td class="nowrap">${control}</td><td><b>${esc(o.label)}</b> <span class="tag">${esc(taskName(o.task))}</span><br><small class="faint">${esc(hint)}</small></td></tr>`;
    }).join('');
    return `<section class="card" style="margin-top:16px"><header><h2>选项</h2><span class="muted">写进 daily-plan.json，游戏里的助手 3 秒内读到、下一轮生效${planOptions === null ? '（正在读当前设置…）' : ''}</span></header>
      <div class="table-wrap"><table class="t"><tbody>${rows}</tbody></table></div></section>`;
  }

  function render(el) {
    const d = daily();
    const on = pluginOn();
    const running = !!d?.running;
    // 隐藏项（0.6.12：「活动收尾」并入「领取奖励和代币」，只是邮件后面还跑一遍）：排序要存它的位置，显示只用 tasks
    const allTasks = orderTasks(d?.tasks ?? []);
    const tasks = allTasks.filter(t => t.hidden !== true);
    // 旧版助手（0.4.1 及之前）写的清单没有 ready：全部按「未实现」显示，并提示换装新版
    const oldPlugin = tasks.length > 0 && !tasks.some(t => 'ready' in t);
    // 0.6.0 前的助手不带 untested / defaultOn：新做的十几项（小屋、活动商店、自动战斗…）要装上 0.6.0 进一次游戏才会出现
    const before060 = !oldPlugin && tasks.length > 0 && !tasks.some(t => 'untested' in t);
    const sections = [dailyTab].map(k => ({ ...SECTION_DEFS[k], key: k, group: true, list: tasks.filter(t => tabOf(t) === k) })).filter(x => x.list.length);
    const remainGroups = [
      { kind: 'settle', label: '每日结算还剩' },
      { kind: 'content', label: '内容捷径' },
      { kind: 'mission', label: '每日·每周任务' },
      { kind: 'ticket', label: '免费票和行动力' },
    ];
    const remainItems = Array.isArray(d?.remain) ? d.remain : null;
    const remainHtml = remainItems === null ? '' : `<section class="card" style="margin-top:16px"><header><h2>今天还剩</h2><span class="muted">${d?.remainAt ? `游戏里的助手在 ${esc(when(d.remainAt))} 最后一次跑一键日常时查的；要进游戏跑一次才会刷新` : '游戏里的助手最后一次跑一键日常时查的；要进游戏跑一次才会刷新'}</span></header>
      ${remainItems.length === 0
        ? '<div class="list"><div class="muted">今天的都做完了</div></div>'
        : `<div class="table-wrap"><table class="t"><thead><tr><th style="width:140px">分类</th><th>项目</th><th>详情</th></tr></thead><tbody>${remainGroups.map(rg => {
            const list = remainItems.filter(x => x && x.kind === rg.kind);
            return list.map(item => `<tr><td><span class="tag">${esc(rg.label)}</span></td><td>${esc(item.name || '')}</td><td class="muted">${esc(item.detail || '')}</td></tr>`).join('');
          }).join('')}</tbody></table></div>`}
    </section>`;
    const done = tasks.filter(t => t.state === 'done').length, already = tasks.filter(t => t.state === 'already').length, failed = tasks.filter(t => t.state === 'fail').length;
    const enabled = tasks.filter(isOn).length;
    const block = d?.block ?? '';
    const canStart = on && !running && !block && enabled > 0;
    const startHint = !on && pluginBlocked() ? '游戏客户端已更新，助手还没适配这个版本，已自动停用：适配新版后重新安装插件才能用'
      : !on ? '游戏没开或助手没连上：先启动游戏（总览页可一键启动），进到大厅后再点'
      : !d ? '还没有收到游戏里助手的日常清单：关游戏后安装新版助手（见下方说明）'
      : block ? `现在不能开始：${block}` : running ? '助手正在游戏里逐项做，可以随时停止' : `会按顺序做 ${enabled} 项；游戏里按 F7 也能开始 / 停止`;
    // 未实现（0.6.12）：不再是选项卡，折在待测试页底下，展开才看得到（默认收起）
    const todoList = tasks.filter(t => tabOf(t) === 'todo');
    const todoHtml = dailyTab !== 'new' || !todoList.length ? '' : `<section class="card" style="margin-top:16px"><header><h2>未实现 <span class="tag">${todoList.length} 项</span></h2><span class="muted">${todoList.filter(isOn).length} / ${todoList.length} 项开着 · ${esc(SECTION_DEFS.todo.sub)}</span></header>
      <details class="more-list" data-fs="todo" ${foldOpen.has('todo') ? 'open' : ''}><summary>展开 / 收起（${todoList.length} 项）</summary>
      <div class="table-wrap"><table class="t"><thead><tr><th style="width:84px">开关</th><th style="width:64px">单项</th><th style="width:76px">顺序</th><th>项目</th><th>状态</th><th>结果</th></tr></thead>
      <tbody>${todoList.map(t => taskRow(t, running, true, on && !running && !block && !pending, { can: !running })).join('')}</tbody></table></div></details></section>`;
    el.innerHTML = `<div class="page-head"><div class="titles"><div class="eyebrow">自动化 · 日常</div><h1>一键日常</h1>
        <p class="lede">像自动钓鱼一样：助手在游戏里按顺序调用游戏自己的「全部领取」「扫荡」等函数，把每日 / 每周 / 活动能点的都点完。不花钻石、抽卡只用每日免费次数、不伪造战斗结果；断线、进战斗时自动停。</p></div></div>
      <div class="toolbar">
        ${running
          ? '<button class="btn lg danger" data-act="daily-stop">中断</button>'
          : `<button class="btn primary lg" data-act="daily-start" ${canStart ? '' : 'disabled'}>一键清日常</button>`}
        <small>${esc(pending && !running ? pending : startHint)}</small>
        <button class="btn" data-act="daily-order-reset" ${running || !planOrder ? 'disabled' : ''} title="去掉手动排的顺序，恢复助手默认的先后">恢复默认顺序</button>
      </div>
      ${d ? `<div class="kpis">
        <div class="kpi ${running ? 'accent' : d.level >= 2 ? 'bad' : d.level === 1 ? 'warn' : ''}"><b>${running ? '进行中' : esc(d.status || '待命')}</b><span>${d.endedAt && !running ? `上一轮结束于 ${esc(when(d.endedAt))}` : d.startedAt ? `开始于 ${esc(when(d.startedAt))}` : '还没跑过'}</span></div>
        <div class="kpi good"><b>${done}</b><span>项完成</span></div>
        ${already ? `<div class="kpi"><b>${already}</b><span>项已做过，自动跳过</span></div>` : ''}
        ${failed ? `<div class="kpi bad"><b>${failed}</b><span>项失败（看下方日志）</span></div>` : ''}
        <div class="kpi"><b>${enabled} / ${tasks.length}</b><span>项开着</span></div>
      </div>` : ''}
      ${!d ? `<div class="empty-state">还没有收到助手的日常清单：需要游戏内助手 0.4.0 起（关游戏后用 <code>tools/snapshot.ps1 -Action Install</code> 安装），进游戏后这里会列出全部项目。</div>`
        : `${buildNoteHtml(d)}${before060 ? '<div class="note warn-note" style="margin-top:16px">这份清单来自 0.6.0 之前的助手：「新做 · 待测试」那批（小屋、活动任务 / 商店 / 兑换 / 小游戏、自动战斗、好感名单等）要关游戏装上助手 0.6.0、进一次游戏后才会出现在这里。</div>' : ''}${oldPlugin ? '<div class="note warn-note" style="margin-top:16px">这份清单来自旧版助手（0.4.1 及之前），还没分「已实现 / 未实现」：关游戏装上助手 0.4.2、进游戏后，这里会换成新清单，默认只开「随从奖励」。</div>' : ''}
          ${!on && !oldPlugin ? `<div class="note" style="margin-top:16px">下面是游戏里助手上次报来的清单${App.status?.plugin?.name ? `（${esc(App.status.plugin.name)}${App.status.plugin.at ? `，${esc(when(App.status.plugin.at))}` : ''}）` : ''}。清单由游戏里的助手提供，终端只是照着显示：装了新版助手后，要进一次游戏这里才会换成新清单。</div>` : ''}
          ${remainHtml}
          ${eventsHtml(d)}
          ${friendHtml()}
          ${optionsHtml(tasks, running)}
          ${tasks.length ? tabBarHtml(tasks) : ''}
          ${tasks.length ? `<div class="note" style="margin-top:16px">执行顺序：按住每项左边的 ⠿ 拖到同一组的别的项上放下（只能在同组里拖），一键日常和单独「执行」都按这个顺序做，存在 daily-plan.json 的 order 里，助手 3 秒内读到。依赖别的项的挪错会出错（例如「领取活动兑换奖励」要在「领取奖励和代币」后面；邮件后面的活动收尾跟着「领取奖励和代币」走），拿不准就点「恢复默认顺序」。</div>` : ''}
          ${sections.map(g => `<section class="card" style="margin-top:16px"><header><h2>${esc(g.title)}${g.cls ? ` <span class="tag ${g.cls}">${g.list.length} 项</span>` : ''}</h2><span class="muted">${g.list.filter(isOn).length} / ${g.list.length} 项开着 · ${esc(g.sub)}</span></header>
          <div class="table-wrap"><table class="t"><thead><tr><th style="width:84px">开关</th><th style="width:64px">单项</th><th style="width:76px">顺序</th><th>项目</th><th>状态</th><th>结果</th></tr></thead>
          <tbody>${g.list.map(t => taskRow(t, running, g.group, on && !running && !block && !pending, { can: !running })).join('')}</tbody></table></div></section>`).join('')}${todoHtml}`}
      ${tasks.some(t => t.id === 'dailyrefine' || t.id === 'dailymelt') ? `<div class="note" style="margin-top:16px">「每日精炼 / 每日分解」（通行证要的）用「养成」页同步给助手的清单${App.store.gearOpsPushed ? `，上次同步 ${esc(when(App.store.gearOpsPushed))}` : '（还没同步过）'}${App.gearOpsOutdated?.() ? '；账号快照比它新，几秒内会自动重新同步' : '；账号快照一更新就自动重新同步'}。分解只分规划器判定没用的装备。每日免费招募刚抽到的装备（助手 0.6.9 起）：抽完助手让采集器马上出快照，本页按新快照重算并自动重新同步，「每日分解」等清单更新（最多 90 秒）后连新抽的一起分——<b>所以跑一键日常时这个终端要开着</b>；没开就只分清单里已有的，新抽的留到下次。</div>` : ''}
      ${d?.log?.length ? `<section class="card" style="margin-top:16px"><header><h2>最近日志</h2><span class="muted">完整记录 captures/account/daily.log</span></header>
        <div class="list">${d.log.slice(-20).reverse().map(line => `<div><small>${esc(line)}</small></div>`).join('')}</div></section>` : ''}
      <div class="note tip" style="margin-top:16px">扫荡只做游戏界面上本来就有「扫荡 / 快速通关」按钮的（活动关卡、救赎之塔），而且只花免费行动力 / 免费门票。镜中之战、黄金竞技场用游戏自带的「后台自动战斗」打（只用免费票，助手 0.6.0 起；场数和每场消耗几倍门票在「选项」里设，助手 0.6.3 起）；冒险航线（天空之路：哥布林遗迹 / 史莱姆王国 / 圣石洞穴）就是「狩猎」项的后三行，按每日结算扫荡。末日之书、恶魔城、魔兽讨伐 / 公会会战打新分没有可用的扫荡，放在「今天还剩」卡片里列出今天还能打多少，进战斗后 F10「战斗」页照旧按攻略帮你摆位。</div>`;
  }

  App.register('daily', {
    render(el) {
      lastKey = keyOf(); render(el);
      if (planOptions === null && !planLoad) loadPlan().then(() => { if (App.view === 'daily') { App.dirty.add('daily'); App.keepScroll = true; App.render(); } });
      if (!friendReadAt) loadFriend(true).then(() => { if (App.view === 'daily' && friend) { App.dirty.add('daily'); App.keepScroll = true; App.render(); } });
    },
    async action(name, act) {
      const d = daily();
      if (name === 'daily-start') {
        act.disabled = true;
        // 每日精炼 / 每日分解要用养成页的清单：快照更新过就先自动重新同步给助手
        const gearTasks = (d?.tasks ?? []).filter(t => (t.id === 'dailyrefine' || t.id === 'dailymelt') && isOn(t));
        let synced = '';
        if (gearTasks.length && App.gearOpsOutdated?.() && await App.pushGearOps?.({ quiet: true })) synced = '（已按最新快照重新同步精炼 / 分解清单）';
        pendingAt = Date.now(); pendingStarted = d?.startedAt ?? null;
        pending = `已通知助手开始，几秒内会在游戏里动起来…${synced}`;
        if (!await post('/api/daily-run', { kind: 'daily-run', action: 'start', nonce: nonce(), at: new Date().toISOString() })) pending = null;
        App.keepScroll = true; App.render();
      }
      if (name === 'daily-one') {
        // 单项执行：daily-run.json 带 only，助手只做这一项（关着的也做），其他项的上次结果不动
        const id = act.dataset.id;
        const task = (d?.tasks ?? []).find(t => t.id === id);
        act.disabled = true;
        let synced = '';
        if ((id === 'dailyrefine' || id === 'dailymelt') && App.gearOpsOutdated?.() && await App.pushGearOps?.({ quiet: true })) synced = '（已按最新快照重新同步精炼 / 分解清单）';
        pendingAt = Date.now(); pendingStarted = d?.startedAt ?? null;
        pending = `已通知助手只做「${task?.name ?? id}」，几秒内会在游戏里动起来…${synced}`;
        if (!await post('/api/daily-run', { kind: 'daily-run', action: 'start', only: [id], nonce: nonce(), at: new Date().toISOString() })) pending = null;
        App.keepScroll = true; App.render();
      }
      if (name === 'daily-stop') {
        pending = '已通知助手中断：后台战斗会马上调游戏自己的取消，其他项做完当前这一步就停';
        await post('/api/daily-run', { kind: 'daily-run', action: 'stop', nonce: nonce(), at: new Date().toISOString() });
        App.keepScroll = true; App.render();
      }
      if (name === 'daily-toggle' && d) {
        await savePlan(d, act.dataset.id, act.checked);
        App.keepScroll = true; App.render();
      }
      if (name === 'daily-opt') {
        const key = act.dataset.key;
        const value = act.dataset.type === 'bool' ? act.checked : Number(act.value);
        if (await savePlan(d, null, null, { [key]: value })) App.toast('已保存，助手下一轮按新设置做');
        App.dirty.add('daily'); App.keepScroll = true; App.render();
      }
      if (name === 'counsel-pick' || name === 'counsel-drop') {
        const id = Number(act.dataset.id);
        let list = counselList().filter(x => x !== id);
        if (name === 'counsel-pick' && act.checked) list = [...list, id];
        await savePlan(d, null, null, { counselList: list });
        App.dirty.add('daily'); App.keepScroll = true; App.render();
      }
      if (name === 'daily-tab') {
        dailyTab = act.dataset.tab;
        App.dirty.add('daily'); App.keepScroll = true; App.render();
      }
      if (name === 'daily-confirm' && d) {
        // 「已实现」（0.6.12）：待测试的项点了移到已实现；已实现页里点「改回待测试」放回去
        const on = act.dataset.on === '1';
        if (await savePlan(d, null, null, null, undefined, { id: act.dataset.id, on })) App.toast(on ? '已移到「已实现」' : '已放回「待测试」');
        App.dirty.add('daily'); App.keepScroll = true; App.render();
      }
      if (name === 'daily-order-reset') {
        await savePlan(d, null, null, null, null);
        App.toast('已恢复默认顺序');
        App.dirty.add('daily'); App.keepScroll = true; App.render();
      }
    },
  });

  // 执行顺序的抓手拖动（0.6.11）：只能拖到同一组里；拖着的那行叠成一摞，别组的行变淡，放下处画线标出位置
  // 放下时把整份顺序（全部项目的编号，按先后）写进 daily-plan.json 的 order
  async function moveInOrder(d, dragId, targetId, before) {
    const ids = orderTasks(d?.tasks ?? []).map(t => t.id).filter(id => id !== dragId);
    const at = ids.indexOf(targetId);
    if (at < 0) return false;
    ids.splice(before ? at : at + 1, 0, dragId);
    return savePlan(d, null, null, null, ids);
  }
  let drag = null; // { id, group, dropId, before }
  const clearDnd = () => {
    document.querySelectorAll('tr.dnd-lift, tr.dnd-off, tr.dnd-before, tr.dnd-after').forEach(tr => tr.classList.remove('dnd-lift', 'dnd-off', 'dnd-before', 'dnd-after'));
    drag = null;
  };
  document.addEventListener('dragstart', e => {
    const grip = e.target.closest?.('[data-grip]');
    if (!grip || App.view !== 'daily' || grip.getAttribute('draggable') !== 'true') return;
    const row = grip.closest('tr[data-row]');
    if (!row) return;
    drag = { id: row.dataset.row, group: row.dataset.group, dropId: null, before: false };
    e.dataTransfer.effectAllowed = 'move';
    e.dataTransfer.setData('text/plain', drag.id);
    setTimeout(() => {
      if (!drag) return;
      row.classList.add('dnd-lift');
      document.querySelectorAll('tr[data-row]').forEach(tr => { if (tr.dataset.group !== drag.group) tr.classList.add('dnd-off'); });
    }, 0);
  });
  document.addEventListener('dragover', e => {
    if (!drag) return;
    const tr = e.target.closest?.('tr[data-row]');
    if (!tr || tr.dataset.group !== drag.group || tr.dataset.row === drag.id) return; // 别组 / 自己：不接
    e.preventDefault();
    e.dataTransfer.dropEffect = 'move';
    const r = tr.getBoundingClientRect();
    const before = e.clientY < r.top + r.height / 2;
    if (drag.dropId !== tr.dataset.row || drag.before !== before) {
      document.querySelectorAll('tr.dnd-before, tr.dnd-after').forEach(x => x.classList.remove('dnd-before', 'dnd-after'));
      tr.classList.add(before ? 'dnd-before' : 'dnd-after');
      drag.dropId = tr.dataset.row; drag.before = before;
    }
  });
  document.addEventListener('drop', async e => {
    if (!drag) return;
    e.preventDefault();
    const { id, dropId, before } = drag;
    clearDnd();
    if (!dropId || dropId === id) return;
    if (await moveInOrder(daily(), id, dropId, before)) App.toast('已保存新的执行顺序');
    App.dirty.add('daily'); App.keepScroll = true; App.render();
  });
  document.addEventListener('dragend', () => { if (drag) clearDnd(); });

  // 下拉框只在 change 时保存（全局 click 分发会在点开下拉框时就触发，重画会把它关掉）
  // 数字框（自定义场数）也在 change 时保存（回车或离开输入框），超出范围按上下限存
  document.addEventListener('change', async event => {
    if (App.view !== 'daily') return;
    const sel = event.target.closest('select[data-optsel]');
    const num = event.target.closest('input[data-optnum]');
    let patch = null;
    if (sel) patch = { [sel.dataset.optsel]: Number(sel.value) };
    if (num) {
      const min = Number(num.min) || 1, max = Number(num.max) || 999;
      const def = OPTIONS.find(o => o.key === num.dataset.optnum)?.def ?? min;
      const n = Math.round(Number(num.value));
      patch = { [num.dataset.optnum]: Number.isFinite(n) && num.value !== '' ? Math.min(max, Math.max(min, n)) : def };
      const mode = OPTIONS.find(o => o.key === num.dataset.optnum)?.mode;
      if (mode) patch[mode] = 2; // 填了场数就是要自定义场数
    }
    if (!patch) return;
    if (await savePlan(daily(), null, null, patch)) App.toast('已保存，助手下一轮按新设置做');
    App.dirty.add('daily'); App.keepScroll = true; App.render();
  });

  // 状态变了（助手每秒写一次）才重画，避免打断勾选
  function keyOf() {
    const d = daily();
    return JSON.stringify([pluginOn(), d?.running, d?.status, d?.block, d?.remainAt, d?.remain?.length, d?.eventsAt, JSON.stringify(d?.events ?? null), d?.build, JSON.stringify(installed), Math.floor(Date.now() / 600000), JSON.stringify(d?.battle ?? null), d?.log?.length, d?.log?.at?.(-1), (d?.tasks ?? []).map(t => [t.id, t.ready, t.untested, t.defaultOn, t.enabled, t.state, t.result, t.live, t.lastAt]), friend?.at, JSON.stringify(planOptions), [...(planOff ?? [])].join(), [...(planOn ?? [])].join(), JSON.stringify(planOrder), [...(planTested ?? [])].join()]);
  }
  setInterval(() => {
    if (App.view !== 'daily') return;
    loadFriend();
    loadInstalled();
    if (document.activeElement?.matches?.('input[data-optnum]')) return; // 正在填数字：重画会把没存的输入冲掉，等离开输入框
    const key = keyOf();
    if (key === lastKey) return;
    // 助手接手（在跑，或开始时间变了 = 单项很快就做完了）或 15 秒没动静，就不再挡着按钮
    if (pending && (daily()?.running || daily()?.startedAt !== pendingStarted || Date.now() - pendingAt > 15000)) pending = null;
    App.dirty.add('daily');
    App.keepScroll = true;
    App.render();
  }, 1000);
})();
