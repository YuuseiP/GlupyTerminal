// 「魂之盘」页：记录了多少局、最近几场的胜负和剩余血量、模拟器算得对不对、商店里抽到过什么。
// 数据：游戏内助手 0.1.4 起只读记下的 captures/account/soul-wager.jsonl（tools/SoulWager.cs，玩家自己打魂之盘时才会写），解析在 bd2-soul.js；
// 自动打（助手 0.1.5 起，tools/SoulAuto.cs）的状态来自插件心跳 assistant-status.json 的 soulAuto；「开始 / 停止」写 soul-run.json（/api/soul-run，nonce 区分），助手 1 秒内读到，游戏里 F10 也能操作。
// 每个大关用的打法名来自决策程序旁边的 policy-info.json，在哪个文件夹由终端说（/api/app-status 的 soulDecider.info）：决策程序正开着时是它用的那份，没开时是下次会用的那份。
// 模拟器核对结果是 captures/account/soul-wager-check.json，开发时才会写；没有这个文件时不显示核对那一栏。
(function () {
  'use strict';
  const h = App.h;
  const { esc, when } = h;
  const S = globalThis.BD2Soul;
  const DIR = '/captures/account/';

  let model = null, beat = null, bad = 0, readAt = 0, loading = null, missing = false, stamp = '', shown = 15;
  let picked = 0;   // 「指定大关」选中的关卡组
  let ask = null, limit = null, controlKey = '', policyInfo = null;   // ask：刚点过的按钮 { nonce, at, text }，助手回报同一个 nonce 或 20 秒后作废

  const live = () => App.status?.soulDecider?.policies;
  const read = async (file, type, dir = DIR) => {
    const r = await fetch(`${dir}${file}?at=${Date.now()}`, { cache: 'no-store' });
    return r.ok ? r[type]() : null;
  };
  // 正在读时返回同一个 Promise：不能立刻回「没读」，否则第一次进页面时「重画 → 读 → 重画」会空转，整页卡死
  function load(force) {
    return loading ??= readAll(force).finally(() => { loading = null; });
  }
  // 游戏开着、还不能开始（正在载入、登录、导出数据表）：勤快点看，能开始了马上让按钮亮
  const starting = () => { const c = App.status?.game?.running && S.control(App.status, beat); return !!c && c.show && !c.running && !c.canStart; };
  async function readAll(force) {
    if (!force && Date.now() - readAt < (ask ? 1500 : S.auto(beat)?.running || starting() ? 4000 : 15000)) return false;
    let changed = false;
    try {
      const [text, check, status, info] = await Promise.all([read('soul-wager.jsonl', 'text'), read('soul-wager-check.json', 'json').catch(() => null), read('assistant-status.json', 'json').catch(() => null),
        App.status?.soulDecider ? read('policy-info.json', 'json', App.status.soulDecider.info ?? `/captures/soulwager/${live()?.loaded ? 'run' : 'fast/out'}/`).catch(() => null) : null]);
      const next = [text?.length ?? -1, check?.at ?? '', status?.plugin ?? '', JSON.stringify(status?.soulWager ?? null), JSON.stringify(status?.soulAuto ?? null), S.auto(status)?.live ?? '', JSON.stringify(info)].join('|');
      if (ask && status?.soulAuto?.nonce === ask.nonce) ask = null;
      changed = next !== stamp || !readAt;
      if (changed) {
        stamp = next;
        missing = text == null;
        beat = status;
        policyInfo = info;
        const p = S.parse(text ?? '');
        bad = p.bad;
        model = S.analyze(p.events, check);
        model.check = check;
      }
    } catch { /* 本地服务没响应：保留上次读到的 */ }
    readAt = Date.now();
    return changed;
  }

  const num = v => Number.isFinite(v) ? v.toLocaleString('zh-CN') : '—';
  const pct = (a, b) => b > 0 ? `${(a / b * 100).toFixed(1)}%` : '—';
  const kpi = (value, label, cls = '') => `<div class="kpi ${cls}"><b>${value}</b><span>${esc(label)}</span></div>`;
  const hpText = v => Array.isArray(v) ? `${num(Math.max(0, v[0]))} / ${num(v[1])}` : '<span class="faint">没记到</span>';
  const winTag = b => b.win == null ? '<span class="tag">没打完</span>' : b.win ? '<span class="tag good">胜</span>' : '<span class="tag bad">败</span>';

  function checkTag(b) {
    const c = b.check;
    if (!c) return '<span class="faint">还没核对</span>';
    if (c.ok == null) return `<span class="tag" title="${esc(c.note || '')}">没法核对</span>`;
    if (c.ok) return '<span class="tag good" title="胜负、时长、双方剩余血量都一样">一致</span>';
    return `<span class="tag bad" title="${esc(c.note || '')}">不一致</span>${c.note ? ` <small class="muted">${esc(c.note)}</small>` : ''}`;
  }

  // 记录器的状态：版本太旧、钩子没挂上、写文件出错时说清楚
  function notices() {
    const out = [];
    const version = String(beat?.plugin ?? '').match(/助手\s*([\d.]+)/)?.[1];
    if (version && S.older(version, S.MIN_ASSISTANT)) out.push(['warn-note', `游戏里上次运行的助手是 ${version}，从 ${S.MIN_ASSISTANT} 起才会记录魂之盘：更新插件并重开游戏后再打。`]);
    const s = beat?.soulWager;
    if (s?.hook) out.push(['bad', `记录器没有完全挂上：${s.hook}`]);
    if (s?.error) out.push(['bad', `记录器报错：${s.error}`]);
    if (bad > 0) out.push(['', `有 ${bad} 行记录读不了（多半是正在写的最后一行），已跳过。`]);
    return out.map(([cls, text]) => `<div class="note ${cls}">${esc(text)}</div>`).join('');
  }

  const nonce = () => `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`;
  async function send(action, text, more) {
    const body = { kind: 'soul-run', action, nonce: nonce(), at: new Date().toISOString(), ...more };
    if (action !== 'stop' && limit) body.limit = limit;
    try {
      const r = await fetch('/api/soul-run', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(x => x.json());
      if (!r.ok) return App.toast(r.error || '没送出去');
      ask = { nonce: body.nonce, at: Date.now(), text };
    } catch { App.toast('本地服务没有响应'); }
  }

  // 指定大关、从头重打：能不能点和原因由插件给（a.goals），这里只显示；已经在打、等玩家选、助手太旧时不出现按钮
  function goalBox(c, a) {
    if (!a || c.running || c.choice) return '';
    if (!a.goals) return a.live ? `<div class="note">「指定大关」和「从头重打」要助手 ${S.GOAL_ASSISTANT} 起才有：关掉游戏，终端会换上新版助手，再打开游戏。</div>` : '';
    const list = a.groups.filter(g => a.goals.pick.has(g.d));
    if (a.goals.redo || !list.length) return `<div class="note warn-note">指定大关、从头重打：${esc(a.goals.redo || '还不知道当前赛季有哪些大关')}</div>`;
    const why = d => a.goals.pick.get(d) ?? '';
    if (!list.some(g => g.d === picked)) picked = list[0].d;
    const off = c.canStart && !ask ? '' : 'disabled', locked = list.map(g => why(g.d)).find(Boolean);
    const gates = list.map(g => `<button class="btn sm ${g.d === picked ? 'primary' : ''}" data-act="soul-pick" data-d="${g.d}" aria-pressed="${g.d === picked}" ${why(g.d) ? 'disabled' : ''} title="${esc(why(g.d) || (g.before || g.clear > 0 ? '已经通关过，可以再打' : '还没通关'))}">第 ${S.gate(g.d)} 大关${g.before || g.clear > 0 ? ' ✓' : ''}</button>`).join(' ');
    const redo = a.trip?.open
      ? `<button class="btn" data-act="soul-redo" ${off}>接着从头重打</button> <button class="btn" data-act="soul-redo-new" ${off} title="这一趟的进度清掉，从第 1 大关重新打起">重新从第 1 大关开始</button>`
      : `<button class="btn" data-act="soul-redo" ${off}>从头重打</button>`;
    return `<div class="toolbar" style="margin-top:10px"><b>指定大关</b>${gates}<button class="btn" data-act="soul-only" ${why(picked) ? 'disabled' : off}>只打第 ${S.gate(picked)} 大关</button><small>通关一次就停${locked ? `；${esc(locked)}` : ''}</small></div>
      <div class="toolbar" style="margin-top:8px"><b>从头重打</b>${redo}<small>从第 1 大关起，每个大关再通关一次${a.trip ? `；${esc(a.trip.text)}` : ''}</small></div>
      <div class="note">✓ 是已经通关过的。${esc(a.goals.note)}</div>`;
  }

  // 自动打：按钮、现在的状态、每个大关打成什么样；停手了写清停在哪、为什么
  function autoCard() {
    const c = S.control(App.status, beat), a = S.auto(beat);
    if (!c.show) return '';
    if (ask && Date.now() - ask.at > 20000) { ask = null; App.toast('助手 20 秒没有回应：看看游戏是不是停在后台或断线了'); }
    const p = a?.play, off = ask ? 'disabled' : '';
    const buttons = c.running
      ? `<button class="btn lg danger" data-act="soul-stop" ${c.canStop && !ask ? '' : 'disabled'} title="正在打的这一场会先由游戏打完">停止</button>`
      : c.choice
        ? `<button class="btn primary lg" data-act="soul-continue" ${c.canStart ? off : 'disabled'}>${esc(a.choices[0])}</button> <button class="btn danger lg" data-act="soul-giveup" ${c.canStart ? off : 'disabled'} title="放弃手里这一局，从第 1 关重新开">${esc(a.choices[1])}</button>${a.goals ? ` <button class="btn lg" data-act="soul-cancel" ${off} title="什么都不动，手里那一局留着">先不打</button>` : ''}`
        : `<button class="btn primary lg" data-act="soul-start" ${c.canStart ? off : 'disabled'}>开始自动打</button>`;
    const hint = ask ? ask.text : c.reason ? `现在不能开始：${c.reason}` : c.running ? '正在游戏里打，别手动点魂之盘的商店和阵容' : c.choice ? '' : '会自己去魂之盘大厅，只打还没通关的大关，打到当前赛季全部通关为止';
    const limitBox = c.running || !a ? '' : `<label class="muted">保险：最多打 <input type="number" min="1" max="300" step="1" style="width:72px" data-act="soul-limit" value="${limit ?? a.limit ?? 60}"> 局</label>`;
    const now = a?.running && p ? `<div class="kpis">${kpi(`${S.gate(p.d)} · ${p.s}`, '正在打的大关 · 小关', 'accent')}${kpi(num(p.life), '剩余命数')}${kpi(num(p.coin), '金币')}${kpi(a.win == null ? '—' : `${Math.round(a.win * 100)}%`, '这一手的模拟胜率')}${kpi(`${a.done} / ${a.limit}`, '局 · 保险上限')}</div>` : '';
    const playing = a?.running && p ? S.policy(policyInfo, p.d, live()) : null;
    const cls = a?.choice ? 'warn-note' : a?.cls === 'bad' ? 'bad' : a?.cls === 'warn' ? 'warn-note' : 'tip';
    // 还没进过大厅就没有赛季名单：打法文件里只有一季时先按它列，不止一季就等进过大厅再列
    const list = a?.groups?.length ? a.groups : S.listed(policyInfo).map(d => ({ d, runs: 0, state: '还不知道', cls: '' }));
    const groups = list.length ? `<div class="table-wrap" style="margin-top:12px"><table class="t"><thead><tr><th>大关</th><th>用的打法</th><th>结果</th>${a?.trip ? '<th>从头重打这一趟</th>' : ''}<th class="num">这次打了</th><th class="num">命用完</th><th class="num">主动放弃</th><th class="num">最远</th><th class="num">胜 / 败</th></tr></thead><tbody>${list.map(g => {
      const way = S.policy(policyInfo, g.d, live());
      return `<tr><td class="nowrap" title="游戏里的关卡组编号 ${g.d}">第 ${S.gate(g.d)} 大关</td><td class="nowrap"><span class="tag ${way.cls}" title="${esc(way.note)}">${esc(way.name)}</span></td><td class="nowrap"><span class="tag ${g.cls}">${g.state}</span>${g.before && g.state !== '以前通关过' ? ' <small class="muted">以前通关过</small>' : ''}</td>${a?.trip ? `<td class="nowrap">${TRIP[g.trip]}</td>` : ''}${g.runs ? `<td class="num">${g.runs} 局</td><td class="num">${g.dead}</td><td class="num">${g.giveup}</td><td class="num">第 ${g.best} 关</td><td class="num">${g.wins} / ${g.losses}</td>` : '<td class="num faint" colspan="5">—</td>'}</tr>`;
    }).join('')}</tbody></table></div>` : policyInfo?.groups ? '<div class="note">还不知道现在是哪一季：开始后进了魂之盘大厅，这里会列出五个大关、各自用的打法和结果。</div>' : '';
    const policies = App.status?.soulDecider && (list.length || !policyInfo?.groups) ? `<div class="note">${policyInfo?.groups ? '「用的打法」里的几成是<b>在模拟器里</b>打出来的单局通关率，不是真游戏的战绩，也不保证你能打成这样：模拟用的是固定的一套服装破度，你的破度不同，实际会更高或更低。「第几轮」是训练到第几轮的网络，「预演」是没训练过、每一手现场模拟着选。' : '打法信息读不到（不影响自动打）'}</div>` : '';
    const rows = (a?.runs ?? []).slice(0, 10).map(r => `<li><div class="grow"><div><span class="tag ${r.cls}">${r.again ? '重新' : ''}${esc(r.how)}</span> <b>第 ${S.gate(r.d)} 大关</b> <span class="muted">${r.how === '通关' ? '全部打过' : `停在第 ${r.s} 关`}${r.adopted ? '，从你手动打的那一局接手' : ''}${r.policy ? ` · ${esc(r.policy)}` : ''}</span></div>
        <small>${esc(when(r.end))} · ${r.wins} 胜 ${r.losses} 败</small></div></li>`).join('');
    const problem = App.status?.soulDecider?.ready && App.status.soulDecider.problem;
    return `<section class="card" style="margin-top:16px"><header><h2>自动打</h2>${a ? `<span class="tag ${a.cls}">${esc(a.label)}</span>` : ''}<span class="muted">${a?.at ? `${a.atLabel} ${esc(when(a.at))}` : '默认关着'}</span></header>
      <div class="toolbar">${buttons}${limitBox}<small>${esc(hint)}</small></div>
      ${now}${a?.text ? `<div class="note ${cls}">${esc(S.gateText(a.text))}${playing ? ` · <span title="${esc(playing.note)}">${playing.lost ? '' : '打法：'}<b>${esc(playing.name)}</b></span>` : ''}${a.step ? `<br><span class="muted">${esc(S.gateText(a.step))}</span>` : ''}${a.goalText ? `<br><span class="muted">${esc(a.goalText)}</span>` : ''}${a.stopped ? `<br><span class="muted">${esc(`这次打完 ${a.stopped.done} 局；停在：${S.gateText(a.stopped.at)}`)}</span>` : ''}</div>` : ''}${goalBox(c, a)}${a?.hook ? `<div class="note bad">${esc(`自动打没有完全挂上：${a.hook}`)}</div>` : ''}${problem ? `<div class="note warn-note">${esc(problem)}</div>` : ''}
      ${groups}${policies}
      <div class="note">在能走动的普通地图、主菜单或魂之盘里都能开始，游戏里按 F10「日常」页也行。格鲁菲终端要开着（可以缩在托盘里），每一手由它算。「开始自动打」按顺序打当前赛季还没通关的大关，命用完或追不上就放弃这一局重开；你手动打到一半的局不会动，会先问你接着打还是放弃。买卖、强化、刷新只花这一局里发的魂之盘金币，不动账号里的货币、体力和装备；战斗由游戏真实打完。服务器拒绝、金币对不上、弹窗或有人手动点过都会停手，不重试。每一步写在 <code>captures/account/soul-auto.log</code>${a?.season ? `；赛季和通关情况是助手上次进大厅时读到的（第 ${a.season} 季）` : ''}。</div>
      ${rows ? `<ul class="list" style="margin-top:10px">${rows}</ul>${a.total > 10 ? `<small class="muted">自动打一共记了 ${num(a.total)} 局，这里是最近 10 局</small>` : ''}` : ''}</section>`;
  }

  const TRIP = { done: '<span class="tag good">通关了</span>', now: '<span class="tag accent">正在打</span>', left: '<span class="tag">还没打完</span>', '': '' };

  function battleCard(m) {
    const list = [...m.battles].reverse();
    const rows = list.slice(0, shown).map(b => `<tr><td class="nowrap">${esc(when(b.at))}</td><td class="nowrap">第 ${S.gate(b.d)} 大关 · 第 ${b.s} 关</td><td>${winTag(b)}</td>
      <td class="num">${Number.isFinite(b.ticks) ? `${(b.ticks / 100).toFixed(1)} 秒` : '—'}</td><td class="num">${hpText(b.blueHp)}</td><td class="num">${hpText(b.redHp)}</td><td class="num">${b.life ?? '—'}</td>${m.check ? `<td>${checkTag(b)}</td>` : ''}</tr>`).join('');
    return `<section class="card"><header><h2>最近的对局</h2><span class="muted">新的在前；时长是战斗内的时间，不受倍速影响</span></header>
      <div class="table-wrap"><table class="t"><thead><tr><th>时间</th><th>关卡</th><th>胜负</th><th class="num">时长</th><th class="num">我方剩余血量</th><th class="num">敌方剩余血量</th><th class="num">剩余命数</th>${m.check ? '<th>模拟器</th>' : ''}</tr></thead><tbody>${rows}</tbody></table></div>
      ${list.length > shown ? `<div style="margin-top:10px"><button class="btn sm" data-act="soul-more">再显示 ${Math.min(30, list.length - shown)} 场（还有 ${list.length - shown} 场）</button></div>` : ''}</section>`;
  }

  function runCard(m) {
    const rows = [...m.runs].reverse().slice(0, 12).map(r => {
      const [text, cls] = S.RESULT[r.result];
      return `<li><div class="grow"><div><span class="tag ${cls}">${text}</span> <b>第 ${S.gate(r.d)} 大关</b> <span class="muted">${r.result === 'clear' ? '全部打过' : `打到第 ${r.stage} 关`}${r.partial ? '，从中途开始记的' : ''}</span></div>
        <small>${esc(when(r.at))} · ${r.wins} 胜 ${r.losses} 败${r.life != null ? ` · 剩 ${r.life} 命` : ''} · 刷新 ${r.refresh} 次花 ${r.refreshCost} 金币 · 买 ${r.buys} 卖 ${r.sells} 强化 ${r.upgrades}</small></div></li>`;
    }).join('');
    return `<section class="card"><header><h2>每一局</h2><span class="muted">进副本到通关、失败或放弃算一局</span></header><ul class="list">${rows}</ul></section>`;
  }

  function shopCard(m) {
    const t = m.stats;
    const loss = m.losses.length ? `输了之后 ${m.losses.filter(x => x.sameStage).length} / ${m.losses.length} 次是重打同一关，${m.losses.filter(x => x.newShop).length} 次商店换了新的。` : '还没有输过再打的记录。';
    return `<section class="card"><header><h2>商店</h2><span class="muted">每次进商店和刷新出来的商品，锁定留下来的不重复算</span></header>
      <div class="kpis">${S.TYPE.map((name, i) => kpi(pct(t.byType[i], t.draws), `${name} · ${num(t.byType[i])} 件`)).join('')}${kpi(pct(t.discounts, t.draws), `打折 · ${num(t.discounts)} 件`)}</div>
      <div class="note">共 ${num(t.draws)} 件。${esc(loss)}</div></section>`;
  }

  function render(el) {
    const m = model;
    const head = `<div class="page-head"><div class="titles"><div class="eyebrow">分析 · 魂之盘</div><h1>魂之盘</h1>
      <p class="lede">游戏里的助手把每一场记下来：商店、买卖、阵容和胜负。记录只看不动：不发请求、不改结算。${S.control(App.status, beat).show ? '自动打是另外一项，默认关着，只有你点了开始才会动。' : ''}</p></div></div>`;
    const tools = `<div class="toolbar"><button class="btn" data-act="soul-reload">重新读取</button><small class="muted">数据来自游戏内助手，进游戏打魂之盘时才会更新${m?.last ? `；最后一条 ${esc(when(m.last))}` : ''}</small></div>`;
    if (!m?.available) {
      el.innerHTML = `${head}${tools}${notices()}${autoCard()}<div class="empty-state">${readAt && (missing || m) ? `还没有记录。照常打魂之盘，每进一次商店、每打一场都会自动写进 <code>captures/account/soul-wager.jsonl</code>，这里随后显示。` : '正在读取…'}</div>`;
      return;
    }
    const t = m.stats, play = m.season?.play;
    const checkAt = m.check?.at ? ` 模拟器核对于 ${esc(when(m.check.at))}。` : '';
    const season = m.season?.id > 0 ? `当前第 ${m.season.id} 季${m.check?.seasonGroups?.length ? `（关卡组 ${esc(m.check.seasonGroups.join('、'))}）` : ''}，已通关 ${m.season.cleared.length ? `第 ${esc(m.season.cleared.map(S.gate).join('、'))} 大关` : '0 个大关'}${play?.d > 0 ? `；记录时正在打第 ${S.gate(play.d)} 大关第 ${play.s} 关，剩 ${play.life} 命、${play.coin} 金币` : ''}。` : '还没记到赛季信息：进一次魂之盘大厅就有。';
    el.innerHTML = `${head}${tools}${notices()}${autoCard()}
      <div class="kpis" style="margin-top:14px">${kpi(num(t.runs), `局 · 通关 ${t.clears}`, 'accent')}${kpi(num(t.battles), `场战斗 · 胜 ${t.wins}`)}${kpi(pct(t.wins, t.battles), '单场胜率')}${m.check ? kpi(t.checked ? `${t.same} / ${t.checked}` : '—', '模拟器算对', t.checked ? (t.same === t.checked ? 'good' : 'bad') : '') : ''}</div>
      <div class="note">${season}${checkAt}</div>
      <div style="margin-top:16px">${m.battles.length ? battleCard(m) : '<section class="card"><header><h2>最近的对局</h2></header><div class="muted">记到了商店或阵容，还没有打过一场。</div></section>'}</div>
      <div class="cards" style="margin-top:16px">${runCard(m)}${shopCard(m)}</div>`;
  }

  const redraw = () => { App.dirty.add('soul'); App.keepScroll = true; App.render(); };
  App.register('soul', {
    needsData: false,
    render(el) {
      render(el);
      if (!readAt) load(true).then(() => { if (App.view === 'soul') redraw(); });
    },
    async action(name, el) {
      if (name === 'soul-limit') return;   // 点进输入框：改数字走下面的 input 事件
      if (name === 'soul-start') await send('start', '已通知助手开始，几秒内会在游戏里动起来…');
      if (name === 'soul-continue') await send('continue', '已通知助手接着打这一局…');
      if (name === 'soul-giveup') await send('giveup', '已通知助手放弃这一局并重新开…');
      if (name === 'soul-cancel') await send('cancel', '已通知助手先不打，手里那一局不动…');
      if (name === 'soul-pick') picked = Number(el.dataset.d);
      if (name === 'soul-only') await send('start', `已通知助手只打第 ${S.gate(picked)} 大关，几秒内会在游戏里动起来…`, { goal: 'pick', group: picked });
      if (name === 'soul-redo') await send('start', '已通知助手从头重打，几秒内会在游戏里动起来…', { goal: 'redo' });
      if (name === 'soul-redo-new') await send('start', '已通知助手重新从第 1 大关打起，几秒内会在游戏里动起来…', { goal: 'redo', restart: true });
      if (name === 'soul-stop') await send('stop', '已通知助手停止，正在打的这一场会先打完…');
      if (name === 'soul-reload') { await load(true); App.toast(model?.available ? `已读取：${model.stats.runs} 局、${model.stats.battles} 场` : '还没有魂之盘记录'); }
      if (name === 'soul-more') shown += 30;
      redraw();
    },
  });

  document.addEventListener('input', event => {
    if (event.target?.dataset?.act !== 'soul-limit') return;
    const n = Math.round(Number(event.target.value));
    limit = n > 0 ? Math.min(300, n) : null;   // 点「开始」时一起发给助手
  });

  // 停在本页时定时看文件（平时 15 秒，自动打在跑或正等着能开始时 4 秒），变了才重画；按钮能不能点还跟着终端状态变。正在改局数时不重画，免得输入框丢焦点
  setInterval(async () => {
    if (App.view !== 'soul') return;
    const changed = await load(false), key = JSON.stringify([S.control(App.status, beat), !!ask && Date.now() - ask.at > 20000, !!ask, App.status?.soulDecider?.problem, live()]);
    if (key !== controlKey) await load(true);   // 决策程序刚开或刚关：换一份打法信息看
    if (!changed && key === controlKey) return;
    controlKey = key;
    if (document.activeElement?.dataset?.act !== 'soul-limit') redraw();
  }, 1000);
})();
