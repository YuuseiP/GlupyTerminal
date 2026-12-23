// 「日常」页：一键清日常 / 活动（F10 助手 0.4.0 起在游戏里执行，按游戏自己的「全部领取」「扫荡」函数逐项做）
// 助手 0.4.2 起每项带 ready；0.6.0 起再带 untested 和 defaultOn（默认开关，与分类无关）。12-09 起页面不再分「待测试 | 已实现」：
// ready 的项合成一张「日常项目」卡片（daily-plan.json 里以前点过的 tested 照样整份带上，只是不再显示）；未实现（ready 为假）单独一张卡片，默认收起；
// 每张卡片点标题可以收起 / 展开（ui/app.js 的通用卡片收起，状态存 App.store.cardFold 的 daily:卡片键）；
// 重复执行时助手先查游戏状态，已经做过的标 already（已做过，自动跳过）；lastAt / lastResult 是上次真正做了的时间和结果。
// 项目清单和每项状态来自助手写的 captures/account/daily-status.json（经 /api/app-status 的 daily 字段）；
// 开关写 daily-plan.json（/api/daily-plan，只记与默认不同的项，连同 options 选项一起写），「开始 / 停止」写 daily-run.json（/api/daily-run，nonce 区分每次点击）。
// 开关和选项都以 captures/account/daily-plan.json 为准：页面打开时读一次，改了就整份写回（助手 3 秒内读到，下一轮生效）。
// 页面上的开关不照助手报来的 enabled 显示：助手 3 秒读一次计划、平时 5 秒才写一次状态，页面 3 秒拉一次状态，
// 照它显示的话刚拨的开关会被旧状态弹回去，这时再拨别的项还会按旧状态整份重写计划、把前一次改动冲掉（12-04 修）。
// 0.1.19 起两边同步、只有一份真相：F10 里拨开关也写回 daily-plan.json，计划带 rev（终端和 F10 每写一次 +1），助手在状态里报 planRev。
// 页面发现 planRev 比自己读到的新就重读计划；存的时候先读最新的再改（排队，一次一份），不会冲掉 F10 刚改的。
// 助手报来的和计划不一样、且助手还没读到这一版（planRev 小于页面的；旧助手没有 planRev 时按存完 8 秒内算）时标「同步中」，其余时候不标。
// 助手 0.6.4 起 daily-status.json 多 events / eventsAt（「活动一览 / 活动收尾」两项写），页面显示「活动一览」卡片。
// 助手 0.1.17 起：顶部有「卡住 / 意外中断」警示条（daily-status.json 的 stuck / interrupted），并有「今日报表」卡片：
// 按天、按轮列每项的结果、耗时和当时的日志，保留最近 7 天，数据来自助手写的 captures/account/daily-report.json（页面直接读，运行中 15 秒、平时 60 秒最多读一次）。
(function () {
  'use strict';
  const h = App.h;
  const { esc, when } = h;
  const STATE = {
    run: ['进行中', 'warn'], bg: ['后台进行中', 'warn'], done: ['完成', 'good'], already: ['已做过，跳过', ''], none: ['没有可做的', ''], skip: ['跳过', ''], fail: ['失败', 'bad'],
  };
  let lastKey = '';
  let pending = null; // 刚点了开始 / 停止，等助手接手
  let pendingAt = 0, pendingStarted = null; // 点的时候的时刻、助手上一轮的开始时间

  const daily = () => App.status?.daily ?? null;

  // ---- daily-plan.json：开关（off / on，只记与默认不同的项）和选项（options）----
  let planOptions = null, planOff = null, planOn = null, planOrder = null, planTested = null, planLoad = null, planSeq = 0;
  let planRev = 0, planSavedAt = 0, saveChain = Promise.resolve(); // 0.1.19：计划版本号、上次存的时间、存盘排队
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
      planRev = Number.isInteger(plan?.rev) ? plan.rev : 0;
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
  // 默认 20 倍（12-09 起，和助手 DailyBattle 的兜底值一致）
  const pvpBoostOf = b => { const v = Number(opt('pvpBoost', 20)); return v > 0 ? v : (b?.pvpBoostGame ?? 1); };
  function pvpBoostHint() {
    const b = battleInfo();
    const base = '与游戏自动战斗弹窗里的「加速」相同：每场扣「倍率 × 每场张数」张免费票（如 20 倍 × 2 场 = 40 张）；超过游戏上限按上限打；剩的票不够这个倍率一场时，降倍率再打一场把零头用完';
    if (!b) return `${base}。加速上限、现有免费票要游戏里的助手（0.6.3 起）跑过一次一键日常后才报上来`;
    const per = b.pvpTicketsPerBattle * pvpBoostOf(b);
    const free = b.pvpFree ?? null;
    const rest = free != null ? free % per : 0;
    const tail = free != null && per > b.pvpTicketsPerBattle && rest >= b.pvpTicketsPerBattle ? `，剩的 ${rest} 张降到 ${Math.floor(rest / b.pvpTicketsPerBattle)} 倍再打 1 场` : '';
    return `${base}。游戏上限 ${b.pvpBoostMax} 倍${free != null ? `；现在免费票 ${free} 张，按当前倍率最多打 ${Math.floor(free / per)} 场${tail}` : ''}`;
  }
  // 每个选项挂在一项任务上：那项不在助手清单里（旧版助手）就不显示。def 要和助手里 DailyOption / DailyFlag 的兜底值一致
  // （12-09 起 = 作者在用的一套：打满免费票、20 倍、卖鱼、代币换完、玩小游戏、每个 300 次）
  const OPTIONS = [
    { key: 'trapAutoSell', task: 'trap', def: true, label: '渔笼收获时自动卖鱼', hint: '关着时鱼篓满了就收不了（与游戏每日结算的「自动出售」相同）' },
    { key: 'myroomScene', task: 'myroom', def: true, label: '「进入小屋」服务器没计数时，真的进一次小屋场景', hint: '先只发进小屋的请求；任务没涨才切进小屋、停 3 秒再关掉回大厅' },
    { key: 'pvpMode', legacy: 'autoBattleMode', task: 'pvpauto', def: 1, label: '镜中之战：打多少场', hint: '游戏自带的后台自动战斗，只用免费票；场数超过免费票够打的就打到免费票用完；选「免费票全部打完」时，一键日常领完任务 / 通行证 / 邮件后又有新到的免费票，会在邮件后面再补打一轮；输赢不管；兜底一轮最多 40 场，付费票 / 钻石一少、免费票多扣立刻取消并醒目提醒', choices: BATTLE_MODES },
    { key: 'pvpCount', task: 'pvpauto', def: 5, min: 1, max: 40, unit: '场', mode: 'pvpMode', label: '镜中之战：自定义场数', hint: '填了就自动切到「自定义场数」；最多 40 场（兜底），免费票不够时打到用完为止', active: () => pvpMode() === 2 },
    { key: 'pvpBoost', task: 'pvpauto', def: 20, min: 1, max: 999, unit: '倍', label: '镜中之战：每场消耗几倍门票', hint: pvpBoostHint },
    { key: 'colosseumMode', legacy: 'autoBattleMode', task: 'colosseumauto', def: 1, label: '黄金竞技场：打多少场', hint: '同镜中之战，每场 1 张免费票（竞技场没有加速）；「免费票全部打完」时领奖后新到的票同样补打；本赛季不限次数时「免费票全部打完」按任务场数算；输赢不管，兜底一轮最多 100 场', choices: BATTLE_MODES },
    { key: 'colosseumCount', task: 'colosseumauto', def: 5, min: 1, max: 100, unit: '场', mode: 'colosseumMode', label: '黄金竞技场：自定义场数', hint: '填了就自动切到「自定义场数」；最多 100 场（兜底）', active: () => Number(optOf(OPTIONS.find(o => o.key === 'colosseumMode'))) === 2 },
    { key: 'eventSpendGames', task: 'eventspend', def: true, label: '领取活动兑换奖励：也玩活动小游戏', hint: '关：只兑换，不花背包里的活动道具；开（默认）：先玩开放中的骰子盘、宾果、拼图等（花活动道具，轮盘只转免费次数，竞速 / 跑酷 / 躲避领每天一次的快速完成），玩完再兑（0.6.11 起，原「活动小游戏」一项）' },
    { key: 'exchangeAll', task: 'eventspend', def: true, label: '活动兑换：代币全部换完', hint: '开（默认）：不给活动商店的限购商品留代币，能兑的全部兑完（翻页上限放宽到 200 页）；关：先给活动商店里还没买满的限购商品留够代币；兑换剩不到 24 小时、商店也不比它晚结束时不再留，全部兑掉（助手 0.6.4 起）' },
    { key: 'eventGameMax', task: 'eventspend', def: 300, label: '活动小游戏：每个小游戏最多玩几次', hint: '骰子盘一次 = 掷一次；宾果 / 拼图一次就把道具全用掉（与游戏的「全部」相同）；只花背包里的活动道具', choices: [[10, '最多 10 次'], [30, '最多 30 次'], [100, '最多 100 次'], [300, '最多 300 次（默认）']] },
  ];
  const COUNSEL_MODES = [[0, '自动：挑还能涨的，离升级最近的先做'], [1, '按名单：只咨询下面勾进名单的，按名单顺序']];
  const counselList = () => (Array.isArray(opt('counselList', [])) ? opt('counselList', []) : []).map(Number).filter(Boolean);

  // 好感（助手 0.5.4）：游戏里的助手用游戏自己的判断函数统计每件好感服装能不能涨，写 captures/account/friendship.json
  // （进游戏约 20 秒后、每 10 分钟、一键日常每轮跑完后更新）；页面直接读这个文件，15 秒最多读一次
  let friend = null, friendReadAt = 0, friendLoading = false;
  const foldOpen = new Set(['grow']); // 展开着的折叠块（好感卡片里的各段）；重画时保留
  // 卡片（12-09）：点标题收起 / 展开由 ui/app.js 统一处理（App.toggleFold，状态存 App.store.cardFold）；这里只给固定的卡片键、
  // 先按存下的状态画好（不等通用处理补 class）。没点过的按 FOLD_DEFAULT（只有「未实现」默认收起）
  const FOLD_DEFAULT = { todo: true };
  const foldCard = (key, header, body) => `<section class="card fold-card${App.isFolded('daily', key, FOLD_DEFAULT[key] === true) ? ' folded' : ''}" data-fold="${key}"${FOLD_DEFAULT[key] ? ' data-fold-default="1"' : ''}>
      <header title="点标题收起 / 展开">${header}</header>${body}</section>`;
  const help2 = text => ` <span class="help" title="${esc(text)}">?</span>`;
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

  // 返回 { card: 主栏的好感卡片, counsel: 侧栏的快速咨询名单（好感数据没读到时为空） }
  function friendParts() {
    if (!friend || friend.kind !== 'friendship' || !Array.isArray(friend.items)) {
      return { counsel: '', card: foldCard('friend', '<h2>好感（还能不能涨）</h2>',
        '<div class="empty">还没有好感统计：需要游戏内助手 0.5.4 起，进游戏约 20 秒后会写 <code>captures/account/friendship.json</code>。</div>') };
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
    const counselSec = `<section class="sec"><div class="sec-head"><h2>快速咨询</h2><span class="sec-hint">一键日常「快速咨询」</span></div>
      <div class="frow"><div class="f-label">这一项</div><div class="f-ctl">${counselTask ? (isOn(counselTask) ? '<span class="tag good">开着</span>' : '<span class="tag">关着（留给你自己咨询）</span>') : '<span class="tag">助手清单里还没有这一项</span>'}</div></div>
      <div class="frow"><div class="f-label">挑法</div><div class="f-ctl"><select data-optsel="counselMode">${COUNSEL_MODES.map(([v, text]) => `<option value="${v}" ${mode === v ? 'selected' : ''}>${esc(text)}</option>`).join('')}</select></div></div>
      <div class="sec-body"><div class="r-sub">名单（${listIds.length} 件，按勾选先后排）${help2('名单里卡上限 / 今天咨询过 / 没解锁快速咨询的照样跳过')}</div>
        ${listIds.length ? `<ol class="counsel-list">${listIds.map(id => `<li>${byId.get(id) ? name(byId.get(id)) : `好感服装 ${id}`} <a href="javascript:void 0" data-act="counsel-drop" data-id="${id}">移出</a></li>`).join('')}</ol>` : '<div class="r-sub">还没有：在「好感」卡片的「还能涨」表格的「名单」列勾选</div>'}</div></section>`;
    const growRows = grow.map(x => `<tr><td class="nowrap">${pick(x)}</td><td>${name(x)}</td><td class="nowrap">Lv${x.level} / ${x.cap}</td>
      <td class="nowrap">${x.need ? `${x.exp} / ${x.need}` : x.exp}</td><td>${todayText(x)}</td><td class="muted"><small>${esc(nextBlock(x))}</small></td></tr>`).join('');
    const blockedRows = list => list.map(x => `<tr><td>${name(x)}</td><td class="nowrap">Lv${x.level} / ${x.cap}</td><td class="muted"><small>${x.need ? `经验 ${x.exp} / ${x.need}（满了也进不去）` : ''}</small></td></tr>`).join('');
    const section = (id, title, sub, list, head, rows) => list.length === 0 ? '' : `<details class="more-list" data-fs="${id}" ${foldOpen.has(id) ? 'open' : ''}>
      <summary>${esc(title)}（${list.length} 件）${sub ? ` · ${esc(sub)}` : ''}</summary>
      <div class="table-wrap"><table class="t"><thead><tr>${head.map(c => `<th>${c}</th>`).join('')}</tr></thead><tbody>${rows}</tbody></table></div></details>`;
    const note = `好感按服装算，上限分三段：拥有服装 → Lv${cap1 ?? '?'}；角色觉醒后 → Lv${cap2 ?? '?'}；这件服装潜能节点全开后 → Lv${cap3 ?? '?'}。等级到了当前上限，咨询和送礼的经验都进不去。每件服装每天只能咨询 ${friend.perCostume || 1} 次，快速咨询要先普通咨询 ${friend.quickUnlock || '?'} 段。没拥有的服装 ${unowned.length} 件不列。`;
    return { counsel: counselSec, card: foldCard('friend', `<h2>好感（还能不能涨）${help2(note)}</h2><span class="muted">游戏里的助手 ${esc(when(friend.at))} 用游戏自己的判断统计；进游戏约 20 秒后、每 10 分钟、一键日常跑完后更新</span>`, `
      <dl class="kv">
        <dt>还能涨<small>今天能快速咨询 ${quickToday}，已咨询 ${todayDone}</small></dt><dd>${grow.length}<small>件</small></dd>
        <dt>卡在 Lv${cap1 ?? '?'}：要觉醒角色</dt><dd>${awake.length}<small>件</small></dd>
        <dt>卡在 Lv${cap2 ?? '?'}：要服装潜能全开</dt><dd>${potential.length}<small>件</small></dd>
        <dt>已满级 Lv${cap3 ?? '?'}</dt><dd>${max.length}<small>件</small></dd>
        <dt>今天咨询次数还剩</dt><dd>${friend.ap >= 0 ? friend.ap : '?'}${friend.maxAp ? `<small>/ ${friend.maxAp}</small>` : ''}</dd>
      </dl>
      ${section('grow', '还能涨', '今天能快速咨询的排前面，其余按离升级最近排', grow, ['名单', '角色 · 服装', '等级 / 当前上限', '经验', '今天', '之后'], growRows)}
      ${section('awake', '要觉醒角色才能继续涨', `卡在 Lv${cap1 ?? '?'}`, awake, ['角色 · 服装', '等级 / 上限', ''], blockedRows(awake))}
      ${section('potential', '要服装潜能全开才能继续涨', `卡在 Lv${cap2 ?? '?'}`, potential, ['角色 · 服装', '等级 / 上限', ''], blockedRows(potential))}
      ${section('max', '已满级', `Lv${cap3 ?? '?'}`, max, ['角色 · 服装', '等级 / 上限', ''], blockedRows(max))}`) };
  }
  const friendHtml = () => friendParts().card;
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
    return `<div class="alert warn"><b>插件已装新版</b><span>${esc(want)}，记录于 ${esc(when(installed.at))}；${have}：下面的清单和结果还是旧的，进一次游戏让助手重新报清单。</span></div>`;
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
  // 页面先按它排、不等助手回报；没列进 order 的（助手新加的项，如隐藏的「自动打补打」）跟在助手清单里它前面最近一个已列出的项后面，
  // 与助手 ApplyDailyOrder 相同（以前一律接在最后，拖一次顺序就把它存到「今天还剩」后面了）
  function orderTasks(list) {
    if (!planOrder) return placeArena(list);
    const rank = new Map(planOrder.map((id, i) => [id, i]));
    let prev = -1;
    return placeArena(list.map((t, i) => {
      const k = rank.has(t.id) ? rank.get(t.id) : prev + 0.5 + i * 1e-4;
      if (rank.has(t.id)) prev = k;
      return { t, k };
    }).sort((a, b) => a.k - b.k).map(x => x.t));
  }
  // 黄金竞技场（12-22 用户定「隐藏或者排到最下面」）：关着沉到清单最后，开着固定跟在镜中之战后面（打的场数要赶在领任务奖励之前）；
  // 与助手 ApplyDailyOrder 同一规则，所以这一项不能拖
  const ARENA = 'colosseumauto';
  function placeArena(list) {
    const arena = list.find(t => t.id === ARENA);
    if (!arena) return list;
    const rest = list.filter(t => t !== arena);
    const mirror = isOn(arena) ? rest.findIndex(t => t.id === 'pvpauto') : -1;
    rest.splice(mirror >= 0 ? mirror + 1 : rest.length, 0, arena);
    return rest;
  }
  // 页面隐藏（12-09 用户定）：助手新版里同样标了 hidden、默认关；旧版助手报上来的清单里还没标，这里先滤掉；
  // 跑商（含跑图）开关关着时也一并藏起日常里的「跑商」项
  const PAGE_HIDDEN = new Set(['huntdispatch', ...(App.TRADE_ENABLED ? [] : ['trade'])]);
  // 12-09 起待测试和已实现合成一组（用户定，不再分栏）；未实现单独一组。抓手拖动只在同一组里互换位置
  const groupOf = t => (t.ready === true ? 'main' : 'todo');
  const SECTION_DEFS = {
    'main': { title: '日常项目', sub: '按顺序做；重复执行时先查游戏状态，已经做过的自动跳过。默认开关和默认顺序是作者自己在用的一套（12-09），「恢复默认顺序」回到这个顺序' },
    'todo': { title: '未实现', sub: '旧做法，还没按你的要求逐项改好，默认关闭（可以手动打开试）' },
  };
  // 一次只存一份：连着拨几项时排队，后一次在前一次写完的文件上改
  function savePlan(...args) {
    const job = saveChain.then(() => savePlanNow(...args));
    saveChain = job.catch(() => {});
    return job;
  }
  async function savePlanNow(d, changedId, on, optionPatch, orderIds, testedPatch) {
    if (planLoad) await planLoad;
    await readPlan(); // 先读最新的（F10 里可能刚改过），再在上面改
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
    // 「已实现」（0.6.12）：testedPatch = { id, on }。12-09 起页面不再分栏、也不再传 testedPatch，但每次存仍整份带上以前的 tested，不丢
    const tested = new Set(planTested ?? []);
    if (testedPatch) { if (testedPatch.on) tested.add(testedPatch.id); else tested.delete(testedPatch.id); }
    // 先改页面上的，连着拨几项时后一次在前一次的基础上改；没存上再按文件读回来
    if (orderIds !== undefined) planOrder = orderIds; // undefined = 不改顺序；null = 恢复默认
    planOff = off; planOn = onSet; planOptions = options; planTested = tested; planSeq++;
    const rev = planRev + 1;
    planRev = rev; planSavedAt = Date.now();
    const ok = await post('/api/daily-plan', { kind: 'daily-plan', rev, at: new Date().toISOString(), by: 'terminal', off: [...off], on: [...onSet], options, order: planOrder, tested: [...tested] });
    if (!ok) { planSavedAt = 0; await loadPlan(); }
    return ok;
  }

  // 助手还没读到页面这一版计划：新助手看 planRev，旧助手（没有 planRev）按存完 8 秒内算
  function syncing() {
    const d = daily();
    return Number.isInteger(d?.planRev) ? d.planRev < planRev : Date.now() - planSavedAt < 8000;
  }

  const lastText = t => {
    if (!t.lastAt) return '';
    const at = new Date(t.lastAt);
    const pad = n => String(n).padStart(2, '0');
    return `上次 ${pad(at.getMonth() + 1)}-${pad(at.getDate())} ${pad(at.getHours())}:${pad(at.getMinutes())}：${t.lastResult ?? ''}`;
  };

  // 抓手（0.6.11）：按住拖到同一组的别的项上放下；一键日常在跑时不能拖
  const gripHtml = (t, move) => (move ? `<span class="grip" data-grip="${esc(t.id)}" draggable="${move.can && t.id !== ARENA ? 'true' : 'false'}" title="${t.id === ARENA ? '这一项不能拖：关着固定在最下面，开着固定跟在镜中之战后面' : move.can ? '按住拖动，只能拖到同一组里放下（一键日常按这个顺序做）' : '一键日常在跑，先停下再拖'}">⠿</span>` : '');
  function taskRow(t, running, showGroup, canRun, move) {
    const [label, cls] = STATE[t.state] ?? ['', ''];
    // 正在做 / 在后台打：显示助手报的实时进度（0.6.6 起，如后台战斗第几场、预计几点结束），没有就写「正在做…」
    const result = t.state === 'run' || t.state === 'bg' ? `<span class="warn-text">${esc(t.live || t.result || (t.state === 'bg' ? '在后台打…' : '正在做…'))}</span>`
      : t.state ? esc(t.result ?? '') : `<span class="faint">${esc(lastText(t))}</span>`;
    const on = isOn(t);
    // 游戏开着、助手报来的和计划不一样、且助手还没读到这一版：标「同步中」（3 秒读、5 秒报）。读到了还不一样不标（以计划为准）
    const live = pluginOn() && planOff !== null && (t.enabled === true) !== on && syncing()
      ? ` <span class="tag warn" title="刚改的设置助手 3 秒内读到、5 秒内报上来">同步中</span>` : '';
    return `<tr class="${on ? '' : 'faint'}" data-row="${esc(t.id)}" data-group="${groupOf(t)}">
      <td><input type="checkbox" class="sw" data-act="daily-toggle" data-id="${esc(t.id)}" ${on ? 'checked' : ''} ${running ? 'disabled' : ''} title="${on ? '开着' : '关着'}"></td>
      <td>${t.state === 'bg'
        ? `<button class="btn sm danger" data-act="daily-stop-one" data-id="${esc(t.id)}" title="只取消这一项的后台战斗（调游戏自己的取消），一键日常接着做别的">中断</button>`
        : running && t.state === 'run'
        ? `<button class="btn sm danger" data-act="daily-stop-one" data-id="${esc(t.id)}" title="中断正在做的这一项并停下这一轮（在后台打的战斗不停，要停点它那一行的「中断」或顶部「中断」）">中断</button>`
        : `<button class="btn sm" data-act="daily-one" data-id="${esc(t.id)}" ${canRun ? '' : 'disabled'} title="只做这一项（关着的也做），用来单独测试">执行</button>`}</td>
      <td class="nowrap">${gripHtml(t, move)}</td>
      <td><b>${esc(t.name)}</b>${showGroup && t.group ? ` <span class="tag">${esc(t.group)}</span>` : ''}${t.spends ? ` <span class="tag warn">${t.id === 'craftweekly' ? '花材料' : '花行动力 / 门票'}</span>` : ''}${'defaultOn' in t && !t.defaultOn ? ' <span class="tag">默认关</span>' : ''}${live}${(t.desc ?? '').length > 36 ? help2(t.desc) : `<br><small class="faint">${esc(t.desc ?? '')}</small>`}</td>
      <td class="nowrap">${label ? `<span class="tag ${cls}">${label}</span>` : '<span class="faint">—</span>'}</td>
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
    const head = `<h2>活动一览${rows.length ? ` <span class="tag">${rows.length} 个</span>` : ''}</h2><span class="muted">${d?.eventsAt ? `游戏里的助手在 ${esc(when(d.eventsAt))} 列的` : '游戏里的助手列的'}（和游戏「活动」界面同一份清单，一键日常先列活动 → 再领取 → 再兑换，邮件之后「活动收尾」再补一遍）；剩余时间按现在算，要进游戏跑一次才会刷新进度</span>`;
    if (!rows.length) return foldCard('events', head, '<div class="empty">现在没有开放中的活动</div>');
    return foldCard('events', head, `
      ${soonLeft.length ? `<div class="daily-alert">★ ${soonLeft.length} 个活动 3 天内结束还有剩：${soonLeft.map(e => `${esc(e.name)}（${esc(leftText(e.hours))}）${esc(e.leftover)}`).join('；')}</div>` : ''}
      <div class="table-wrap"><table class="t"><thead><tr><th>活动</th><th style="width:96px">类型</th><th style="width:120px">还剩</th><th>谁来做</th><th>现在</th></tr></thead><tbody>${rows.map(e => {
        const soon = e.hours <= WARN_HOURS;
        const who = e.task
          ? `${esc(e.taskName || e.task)}${e.taskOn ? '' : ' <span class="tag">这项关着</span>'}`
          : '<span class="faint">助手不处理</span>';
        const banner = e.banner && e.banner !== e.name ? `<br><small class="faint">${esc(e.banner)}</small>` : '';
        return `<tr><td><b>${esc(e.name || `活动 ${e.eventId}`)}</b>${banner}</td><td><span class="tag">${esc(e.typeName || '')}</span></td>
          <td class="nowrap">${soon ? `<span class="tag bad">${esc(leftText(e.hours))}</span>` : esc(leftText(e.hours))}</td>
          <td>${who}${e.note ? `<br><small class="faint">${esc(e.note)}</small>` : ''}</td>
          <td><small>${esc(e.state || '')}</small>${e.leftover ? `<br><small class="${soon ? 'bad-text' : 'muted'}">${soon ? '★ ' : ''}${esc(e.leftover)}</small>` : ''}</td></tr>`;
      }).join('')}</tbody></table></div>`);
  }

  // ---- 顶部警示（助手 0.1.17 起 daily-status.json 的 stuck / interrupted）----
  function alertsHtml(d) {
    let out = '';
    const s = d?.stuck;
    if (s) {
      const min = Math.floor(Number(s.seconds) / 60), lim = Math.round(Number(s.limit) / 60);
      out += `<div class="alert bad"><b>可能卡住了</b><span>「${esc(s.name || s.id)}」已经做了 ${min} 分钟（上限 ${lim} 分钟）；助手不会自动停，可以点「中断」或去游戏 F10 看日志。</span></div>`;
    }
    const i = d?.interrupted;
    if (i) {
      out += `<div class="alert warn"><b>上次意外中断</b><span>停在第 ${esc(i.index)}/${esc(i.total)} 项（${esc(i.name || i.id)}），${esc(when(i.startedAt))} 开始，最后心跳 ${esc(when(i.beat))}；游戏在这一项进行时关闭或崩溃了。</span></div>`;
    }
    return out;
  }

  // ---- 今日报表（助手 0.1.17 起写 captures/account/daily-report.json，保留最近 7 天）----
  let report = null, reportDay = null, reportReadAt = 0, reportLoading = false;
  let reportSeen = { runId: null, running: null, cur: null };
  async function loadReport(force) {
    if (reportLoading) return;
    const running = !!daily()?.running;
    if (!force && Date.now() - reportReadAt < (running ? 15000 : 60000)) return;
    reportLoading = true;
    try {
      const r = await fetch('/captures/account/daily-report.json?at=' + Date.now(), { cache: 'no-store' });
      report = r.ok ? await r.json() : null;
    } catch { /* 本地服务没响应：保留上次读到的 */ }
    reportLoading = false;
    reportReadAt = Date.now();
  }
  const pad2 = n => String(n).padStart(2, '0');
  const ymd = dt => `${dt.getFullYear()}-${pad2(dt.getMonth() + 1)}-${pad2(dt.getDate())}`;
  const hm = s => { const t = new Date(s); return Number.isFinite(t.getTime()) ? `${pad2(t.getHours())}:${pad2(t.getMinutes())}` : '?'; };
  const secText = n => { n = Math.round(Number(n)) || 0; return n <= 0 ? '—' : n < 60 ? `${n} 秒` : `${Math.floor(n / 60)} 分 ${n % 60} 秒`; };
  function reportHtml(rep, day, now) {
    const today = ymd(now || new Date());
    const yest = ymd(new Date((now || new Date()).getTime() - 86400000));
    const days = rep && rep.kind === 'daily-report' && Array.isArray(rep.days) ? rep.days : [];
    const sel = day || today;
    const dayLabel = x => x === today ? '今天' : x === yest ? '昨天' : String(x).slice(5);
    const dayList = days.map(x => x.date).filter(Boolean);
    if (!dayList.includes(today)) dayList.unshift(today);
    const seg = `<span class="seg">${dayList.map(x => `<button data-act="report-day" data-v="${esc(x)}" class="${x === sel ? 'on' : ''}">${esc(dayLabel(x))}</button>`).join('')}</span>`;
    const cur = days.find(x => x.date === sel);
    const runs = cur && Array.isArray(cur.runs) ? cur.runs.slice().reverse() : []; // 新的排前
    if (!runs.length) return `<div class="rep-seg">${seg}</div><div class="empty">${sel === today ? '今天还没跑过一键日常' : `${esc(sel)} 没跑过一键日常`}</div>`;
    let nDone = 0, nFail = 0;
    const shown = run => (Array.isArray(run.items) ? run.items : []).filter(it => it && it.state !== 'skip');
    runs.forEach(run => shown(run).forEach(it => { if (it.state === 'done') nDone++; else if (it.state === 'fail') nFail++; }));
    const runHtml = run => {
      const items = shown(run);
      const skipped = (Array.isArray(run.items) ? run.items : []).length - items.length;
      const tags = `${run.interrupted ? ' <span class="tag bad">意外中断</span>' : ''}${run.stopped ? ' <span class="tag">已停止</span>' : ''}`;
      const head = `<div class="rep-run"><b>${esc(hm(run.startedAt))}–${esc(run.endedAt ? hm(run.endedAt) : '…')}</b> · ${run.full ? '整轮' : '单项'}${run.message ? ` · ${esc(run.message)}` : ''}${tags}${skipped > 0 ? ` <small class="muted">另有 ${skipped} 项没选 / 已关闭</small>` : ''}</div>`;
      if (!items.length) return `${head}<div class="muted"><small>这一轮没有记录项目</small></div>`;
      const rows = items.map(it => {
        const [label, cls] = STATE[it.state] ?? [esc(it.state || ''), ''];
        const log = Array.isArray(it.log) && it.log.length ? `<details><summary>${it.log.length} 行</summary>${it.log.map(l => `<div><small>${esc(l)}</small></div>`).join('')}</details>` : '<span class="faint">—</span>';
        const res = it.state === 'fail' ? `<span class="bad-text">${esc(it.result || '')}</span>` : esc(it.result || '');
        return `<tr><td><b>${esc(it.name || it.id)}</b></td><td class="nowrap"><span class="tag ${cls}">${label}</span></td><td class="nowrap">${esc(secText(it.seconds))}</td><td><small>${res}</small></td><td>${log}</td></tr>`;
      }).join('');
      return `${head}<div class="table-wrap"><table class="t"><thead><tr><th>项目</th><th style="width:110px">状态</th><th style="width:96px">耗时</th><th>结果</th><th style="width:100px">日志</th></tr></thead><tbody>${rows}</tbody></table></div>`;
    };
    return `<div class="rep-seg">${seg}</div>
      <div class="muted rep-sum"><small>${esc(dayLabel(sel))}共跑了 ${runs.length} 轮 · 合计完成 ${nDone} 项、失败 ${nFail} 项</small></div>${runs.map(runHtml).join('')}`;
  }
  function reportCard() {
    return foldCard('report', '<h2>今日报表</h2><span class="muted">每项结果、耗时和当时的日志，保留最近 7 天；来自 captures/account/daily-report.json</span>', `<div class="sec-body">${reportHtml(report, reportDay, new Date())}</div>`);
  }

  function optionsHtml(tasks, running) {
    const ids = new Set(tasks.map(t => t.id));
    const arenaOn = tasks.some(t => t.id === ARENA && isOn(t));
    const list = OPTIONS.filter(o => ids.has(o.task) && (o.task !== ARENA || arenaOn));   // 黄金竞技场关着时不占选项
    if (!list.length) return '';
    const taskName = id => tasks.find(t => t.id === id)?.name ?? id;
    const rows = list.map(o => {
      const v = optOf(o);
      const choices = typeof o.choices === 'function' ? o.choices() : o.choices;
      const active = o.active ? o.active() : true;
      const control = choices
        ? `<select data-optsel="${esc(o.key)}" ${running ? 'disabled' : ''}>${choices.map(([val, text]) => `<option value="${val}" ${Number(v) === val ? 'selected' : ''}>${esc(text)}</option>`).join('')}</select>`
        : o.max
          ? `<input type="number" data-optnum="${esc(o.key)}" min="${o.min}" max="${o.max}" step="1" value="${Number(v) || o.def}" ${running ? 'disabled' : ''}><span class="unit">${esc(o.unit ?? '')}</span>`
          : `<input type="checkbox" class="sw" data-act="daily-opt" data-key="${esc(o.key)}" data-type="bool" ${v ? 'checked' : ''} ${running ? 'disabled' : ''}>`;
      const hint = typeof o.hint === 'function' ? o.hint() : o.hint;
      return `<div class="frow ${active ? '' : 'faint'}"><div class="f-label">${esc(o.label)}${help2(hint)}<small>${esc(taskName(o.task))}</small></div><div class="f-ctl">${control}</div></div>`;
    }).join('');
    return `<section class="fgroup"><header><h3>选项</h3><small>写进 daily-plan.json，助手 3 秒内读到、下一轮生效${planOptions === null ? '（正在读当前设置…）' : ''}</small></header>${rows}</section>`;
  }

  // 侧栏的报表摘要：今天跑了几轮、完成 / 失败几项（数据同今日报表卡片）
  function reportSummarySec() {
    const today = ymd(new Date());
    const days = report && report.kind === 'daily-report' && Array.isArray(report.days) ? report.days : [];
    const runs = days.find(x => x.date === today)?.runs ?? [];
    let nDone = 0, nFail = 0;
    runs.forEach(run => (Array.isArray(run.items) ? run.items : []).forEach(it => { if (it?.state === 'done') nDone++; else if (it?.state === 'fail') nFail++; }));
    return `<section class="sec"><div class="sec-head"><h2>今天的报表</h2><span class="sec-hint">明细见左边「今日报表」</span></div>
      ${runs.length ? `<dl class="kv"><dt>跑了</dt><dd>${runs.length}<small>轮</small></dd><dt>完成</dt><dd>${nDone}<small>项</small></dd><dt>失败</dt><dd>${nFail}<small>项</small></dd></dl>` : '<div class="empty">今天还没跑过一键日常</div>'}</section>`;
  }

  function render(el) {
    const d = daily();
    const on = pluginOn();
    const running = !!d?.running;
    // 隐藏项（0.6.12：「活动收尾」并入「领取奖励和代币」，只是邮件后面还跑一遍）：排序要存它的位置，显示只用 tasks
    const allTasks = orderTasks(d?.tasks ?? []);
    const tasks = allTasks.filter(t => t.hidden !== true && !PAGE_HIDDEN.has(t.id));
    // 旧版助手（0.4.1 及之前）写的清单没有 ready：全部按「未实现」显示，并提示换装新版
    const oldPlugin = tasks.length > 0 && !tasks.some(t => 'ready' in t);
    // 0.6.0 前的助手不带 untested / defaultOn：新做的十几项（小屋、活动商店、自动战斗…）要装上 0.6.0 进一次游戏才会出现
    const before060 = !oldPlugin && tasks.length > 0 && !tasks.some(t => 'untested' in t);
    const mainList = tasks.filter(t => groupOf(t) === 'main');
    const remainGroups = [
      { kind: 'settle', label: '每日结算还剩' },
      { kind: 'content', label: '内容捷径' },
      { kind: 'mission', label: '每日·每周任务' },
      { kind: 'ticket', label: '免费票和行动力' },
    ];
    const remainItems = Array.isArray(d?.remain) ? d.remain : null;
    const remainHtml = remainItems === null ? '' : foldCard('remain', `<h2>今天还剩</h2><span class="muted">${d?.remainAt ? `游戏里的助手在 ${esc(when(d.remainAt))} 最后一次跑一键日常时查的；要进游戏跑一次才会刷新` : '游戏里的助手最后一次跑一键日常时查的；要进游戏跑一次才会刷新'}</span>`, `
      ${remainItems.length === 0
        ? '<div class="empty">今天的都做完了</div>'
        : `<div class="table-wrap"><table class="t"><thead><tr><th style="width:140px">分类</th><th>项目</th><th>详情</th></tr></thead><tbody>${remainGroups.map(rg => {
            const list = remainItems.filter(x => x && x.kind === rg.kind);
            return list.map(item => `<tr><td><span class="tag">${esc(rg.label)}</span></td><td>${esc(item.name || '')}</td><td class="muted">${esc(item.detail || '')}</td></tr>`).join('');
          }).join('')}</tbody></table></div>`}`);
    const done = tasks.filter(t => t.state === 'done').length, already = tasks.filter(t => t.state === 'already').length, failed = tasks.filter(t => t.state === 'fail').length;
    const enabled = tasks.filter(isOn).length;
    const block = d?.block ?? '';
    // 后台战斗（镜中之战 / 竞技场开打后转到后台，助手 0.0.5 之后）：一轮结束了也可能还在打
    const background = Array.isArray(d?.background) ? d.background.filter(b => b && b.detached !== false) : [];
    const canStart = on && !running && !block && enabled > 0;
    const startHint = !on && pluginBlocked() ? '游戏客户端已更新，助手还没适配这个版本，已自动停用：适配新版后重新安装插件才能用'
      : !on ? '游戏没开或助手没连上：先用顶栏的「启动游戏」，进到大厅后再点'
      : !d ? '还没有收到游戏里助手的日常清单：关游戏后安装新版助手（见页底说明）'
      : block ? `现在不能开始：${block}` : running ? '助手正在游戏里逐项做，可以随时停止（顶部「中断」连后台战斗一起取消）'
      : background.length ? `后台战斗还在打，可以先单项执行别的；会按顺序做 ${enabled} 项，后台在打的那项不重开`
      : `会按顺序做 ${enabled} 项；游戏里按 F7 也能开始 / 停止`;
    const curTask = tasks.find(t => t.state === 'run');
    const sub = pending && !running ? pending : !canStart && !running ? startHint
      : running ? `正在做${curTask ? `「${curTask.name}」` : ''}，共开着 ${enabled} 项` : d ? `开着 ${enabled} / ${tasks.length} 项${d.endedAt ? `，上一轮结束于 ${when(d.endedAt)}` : ''}` : startHint;
    // 项目表：日常项目（待测试和已实现合在一起，12-09）和未实现（默认收起）两组，表头相同
    const taskTable = list => `<div class="table-wrap"><table class="t"><thead><tr><th style="width:64px">开关</th><th style="width:64px">单项</th><th style="width:60px">顺序</th><th>项目</th><th>状态</th><th>结果</th></tr></thead>
      <tbody>${list.map(t => taskRow(t, running, true, on && !running && !block && !pending, { can: !running })).join('')}</tbody></table></div>`;
    const taskHead = key => SECTION_DEFS[key];
    const taskCard = (key, list) => {
      if (!list.length) return '';
      const def = taskHead(key), openCount = list.filter(isOn).length;
      if (key === 'todo') return foldCard(key, `<h2>${esc(def.title)} <span class="tag">${list.length} 项</span></h2><span class="muted">${openCount} / ${list.length} 项开着 · ${esc(def.sub)}</span>`, taskTable(list));
      return `<section class="sec"><div class="sec-head"><h2>${esc(def.title)} <span class="tag">${list.length} 项</span>${help2(def.sub)}</h2><span class="sec-hint">${openCount} / ${list.length} 项开着 · 按住 ⠿ 拖到同组的别的项上调顺序</span></div>
        <div class="sec-body flush">${taskTable(list)}</div></section>`;
    };
    const todoList = tasks.filter(t => groupOf(t) === 'todo');
    const fp = friendParts();
    const progressSec = running ? (() => {
      const finished = tasks.filter(t => isOn(t) && ['done', 'already', 'fail', 'none', 'skip'].includes(t.state)).length;
      const pct = enabled ? Math.min(100, Math.round(finished / enabled * 100)) : 0;
      return `<section class="sec"><div class="sec-body"><div class="progress-line"><span>正在做 <b>${esc(curTask?.name ?? '…')}</b>${curTask?.live ? ` · ${esc(curTask.live)}` : ''}</span><span><b>${finished}</b> / ${enabled} 项</span></div><div class="progress accent"><i style="width:${pct}%"></i></div></div></section>`;
    })() : '';
    const answer = d ? `<div class="answer figs-only"><div class="fig"><span>状态</span><b class="fig-text">${running ? '进行中' : esc(d.status || '待命')}</b><small class="fig-note">${d.endedAt && !running ? `上一轮结束于 ${esc(when(d.endedAt))}` : d.startedAt ? `开始于 ${esc(when(d.startedAt))}` : '还没跑过'}${background.length ? ` · 后台战斗：${background.map(b => esc(b.brief || b.name || b.id)).join('、')}` : ''}</small></div>
        <div class="fig"><span>开着</span><b>${enabled}<small>/ ${tasks.length}</small></b></div>
        <div class="fig good"><span>完成</span><b>${done}<small>项</small></b></div>
        ${already ? `<div class="fig"><span>已做过，跳过</span><b>${already}<small>项</small></b></div>` : ''}
        ${failed ? `<div class="fig bad"><span>失败（看下方日志）</span><b>${failed}<small>项</small></b></div>` : ''}</div>` : '';
    const topAlerts = !d ? '<div class="alert info"><b>还没有日常清单</b><span>需要游戏内助手 0.4.0 起；进游戏后这里会列出全部项目</span></div>'
      : `${buildNoteHtml(d)}${before060 ? '<div class="alert warn"><b>清单来自旧助手</b><span>0.6.0 之前：新做的小屋、活动任务 / 商店 / 兑换 / 小游戏、自动战斗、好感名单等要装上助手 0.6.0、进一次游戏后才会出现</span></div>' : ''}${oldPlugin ? '<div class="alert warn"><b>清单来自旧助手</b><span>0.4.1 及之前，还没分「已实现 / 未实现」：装上助手 0.4.2、进游戏后会换成新清单，默认只开「随从奖励」</span></div>' : ''}${alertsHtml(d)}`;
    const startBtn = running
      ? '<button class="btn danger" data-act="daily-stop" title="停下这一轮，连同后台战斗一起取消">中断</button>'
      : `${background.length ? '<button class="btn danger" data-act="daily-stop" title="取消全部后台战斗（调游戏自己的取消）">中断后台战斗</button>' : ''}<button class="btn primary" data-act="daily-start" ${canStart ? '' : 'disabled'}>一键清日常</button>`;
    el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>一键日常</h1><p class="ph-sub">${esc(sub)}</p></div>
        <div class="ph-actions"><button class="btn" data-act="daily-order-reset" ${running || !planOrder ? 'disabled' : ''} title="去掉手动排的顺序，恢复助手默认的先后">恢复默认顺序</button>${startBtn}</div></div>
      ${answer}${topAlerts}
      <div class="layout">
        <div class="layout-main">
          ${progressSec}
          ${d ? `${taskCard('main', mainList)}${taskCard('todo', todoList)}${remainHtml}${reportCard()}${eventsHtml(d)}${fp.card}` : ''}
          ${d?.log?.length ? foldCard('log', '<h2>最近日志</h2><span class="muted">完整记录 captures/account/daily.log</span>',
            `<div class="sec-body">${d.log.slice(-20).reverse().map(line => `<div><small>${esc(line)}</small></div>`).join('')}</div>`) : ''}
        </div>
        <div class="layout-side">${d ? `${optionsHtml(tasks, running)}${fp.counsel}${reportSummarySec()}` : ''}</div>
      </div>
      <div class="page-foot"><details><summary>说明与数据状态 · 扫荡规则、顺序、日志位置</summary><div class="foot-body">
        <span>像自动钓鱼一样：助手在游戏里按顺序调用游戏自己的「全部领取」「扫荡」等函数，把每日 / 每周 / 活动能点的都点完。不花钻石、抽卡只用每日免费次数、不伪造战斗结果；断线时自动停。镜中之战 / 黄金竞技场开打后转到后台，一键日常接着做别的，领任务奖励前等它打完。</span>
        <span>扫荡只做游戏界面上本来就有「扫荡 / 快速通关」按钮的（活动关卡、救赎之塔），而且只花免费行动力 / 免费门票。镜中之战、黄金竞技场用游戏自带的「后台自动战斗」打（只用免费票，助手 0.6.0 起；场数和每场消耗几倍门票在「选项」里设，助手 0.6.3 起）；服务器接受后转到后台打，一键日常接着做别的项，两种可以同时打，领任务 / 成就 / 通行证奖励前等它们打完；一轮做完还在打的，打完自动记结果，这期间可以单项执行别的；后台在打时进战斗或 PVP 界面，一键日常只暂停、离开后接着做；冒险航线（天空之路：哥布林遗迹 / 史莱姆王国 / 圣石洞穴）就是「狩猎」项的后三行，按每日结算扫荡。末日之书、恶魔城、魔兽讨伐 / 公会会战打新分没有可用的扫荡，放在「今天还剩」卡片里列出今天还能打多少，进战斗后 F10「战斗」页照旧按攻略帮你摆位。</span>
        ${tasks.length ? '<span>执行顺序：按住每项左边的 ⠿ 拖到同一组的别的项上放下（只能在同组里拖），一键日常和单独「执行」都按这个顺序做，存在 daily-plan.json 的 order 里，助手 3 秒内读到。依赖别的项的挪错会出错（例如「领取活动兑换奖励」要在「领取奖励和代币」后面；邮件后面的活动收尾跟着「领取奖励和代币」走），拿不准就点「恢复默认顺序」。</span>' : ''}
        ${tasks.some(t => t.id === 'dailyrefine' || t.id === 'dailymelt') ? `<span>「每日精炼 / 每日分解」（通行证要的）用「养成」页同步给助手的清单${App.store.gearOpsPushed ? `，上次同步 ${esc(when(App.store.gearOpsPushed))}` : '（还没同步过）'}${App.gearOpsOutdated?.() ? '；账号快照比它新，几秒内会自动重新同步' : '；账号快照一更新就自动重新同步'}。分解只分规划器判定没用的装备。每日免费招募刚抽到的装备（助手 0.6.9 起）：抽完助手让采集器马上出快照，本页按新快照重算并自动重新同步，「每日分解」等清单更新（最多 90 秒）后连新抽的一起分——<b>所以跑一键日常时这个终端要开着</b>；没开就只分清单里已有的，新抽的留到下次。</span>` : ''}
        ${d && !on && !oldPlugin ? `<span>清单是游戏里助手上次报来的${App.status?.plugin?.name ? `（${esc(App.status.plugin.name)}${App.status.plugin.at ? `，${esc(when(App.status.plugin.at))}` : ''}）` : ''}：终端只是照着显示，装了新版助手后，要进一次游戏这里才会换成新清单。</span>` : ''}
        ${!d ? '<span>关游戏后用 <code>tools/snapshot.ps1 -Action Install</code> 安装助手（0.4.0 起），进游戏后这里会列出全部项目。</span>' : ''}
        <span>助手要求：日常清单 0.4.0 起，每项带 ready 0.4.2 起，默认开关 0.6.0 起；日志在 captures/account/daily.log，报表在 captures/account/daily-report.json。</span>
      </div></details></div>`;
  }

  App.register('daily', {
    render(el) {
      lastKey = keyOf(); render(el);
      if (planOptions === null && !planLoad) loadPlan().then(() => { if (App.view === 'daily') { App.dirty.add('daily'); App.keepScroll = true; App.render(); } });
      if (!friendReadAt) loadFriend(true).then(() => { if (App.view === 'daily' && friend) { App.dirty.add('daily'); App.keepScroll = true; App.render(); } });
      if (!reportReadAt) loadReport(true).then(() => { if (App.view === 'daily' && report) { App.dirty.add('daily'); App.keepScroll = true; App.render(); } });
    },
    async action(name, act) {
      const d = daily();
      if (name === 'report-day') {
        reportDay = act.dataset.v || null;
        App.dirty.add('daily'); App.keepScroll = true; App.render();
      }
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
      if (name === 'daily-stop-one') {
        // 某一行的「中断」带 only：在后台打的那项只取消它；一键日常正在做的那项就停下这一轮（后台战斗接着打）。
        // 旧版助手不认 only，会整轮停下并取消后台战斗
        const id = act.dataset.id;
        const task = (d?.tasks ?? []).find(t => t.id === id);
        pending = task?.state === 'bg' ? `已通知助手取消「${task?.name ?? id}」的后台战斗，一键日常接着做别的` : `已通知助手中断「${task?.name ?? id}」并停下这一轮（后台在打的战斗不停）`;
        await post('/api/daily-run', { kind: 'daily-run', action: 'stop', only: [id], nonce: nonce(), at: new Date().toISOString() });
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
    return JSON.stringify([pluginOn(), d?.running, d?.status, d?.block, d?.remainAt, d?.remain?.length, d?.eventsAt, JSON.stringify(d?.events ?? null), d?.build, JSON.stringify(installed), Math.floor(Date.now() / 600000), JSON.stringify(d?.battle ?? null), JSON.stringify(d?.background ?? null), d?.log?.length, d?.log?.at?.(-1), (d?.tasks ?? []).map(t => [t.id, t.ready, t.untested, t.defaultOn, t.enabled, t.state, t.result, t.live, t.lastAt]), friend?.at, JSON.stringify(planOptions), [...(planOff ?? [])].join(), [...(planOn ?? [])].join(), JSON.stringify(planOrder), [...(planTested ?? [])].join(), report?.at, reportDay, JSON.stringify([d?.summary?.runId, d?.stuck, d?.interrupted]), d?.planRev, planRev, syncing()]);
  }
  setInterval(() => {
    if (App.view !== 'daily') return;
    loadFriend();
    loadInstalled();
    // 0.1.19：助手读到的计划比页面的新（F10 里拨过开关），重读计划
    const pr = daily()?.planRev;
    if (Number.isInteger(pr) && pr > planRev && !planLoad) loadPlan();
    // 报表：一轮结束（summary.runId 变）、开始 / 停止、当前项变了就马上重读；否则运行中 15 秒、不运行 60 秒读一次
    const dd = daily();
    const curItem = (dd?.tasks ?? []).find(t => t.state === 'run')?.id ?? null;
    const seen = { runId: dd?.summary?.runId ?? null, running: !!dd?.running, cur: curItem };
    const changed = seen.runId !== reportSeen.runId || seen.running !== reportSeen.running || seen.cur !== reportSeen.cur;
    reportSeen = seen;
    loadReport(changed);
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
