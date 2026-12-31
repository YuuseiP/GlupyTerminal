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
  const fig = (label, value, unit = '', cls = '', note = '') => `<div class="fig ${cls}"><span>${esc(label)}</span><b>${value}${unit ? `<small>${unit}</small>` : ''}</b>${note ? `<small class="fig-note">${note}</small>` : ''}</div>`;
  const sec = (title, hint, body, { tools = '', flush = false } = {}) => `<section class="sec"><div class="sec-head"><h2>${title}</h2>${hint ? `<span class="sec-hint">${hint}</span>` : ''}${tools ? `<span class="sec-tools">${tools}</span>` : ''}</div><div class="sec-body${flush ? ' flush' : ''}">${body}</div></section>`;
  const empty = (title, text) => `<div><div class="empty"><b>${title}</b>${text}</div></div>`;
  const hpText = v => Array.isArray(v) ? `${num(Math.max(0, v[0]))} / ${num(v[1])}` : '<span class="faint">没记到</span>';
  const winTag = b => b.win == null ? '<span class="tag">没打完</span>' : b.win ? '<span class="tag good">胜</span>' : '<span class="tag bad">败</span>';

  function checkTag(b) {
    const c = b.check;
    if (!c) return '<span class="faint">还没核对</span>';
    if (c.ok == null) return `<span class="tag" title="${esc(c.note || '')}">没法核对</span>`;
    if (c.ok) return '<span class="tag good" title="胜负、时长、双方剩余血量都一样">一致</span>';
    return `<span class="tag bad" title="${esc(c.note || '')}">不一致</span>${c.note ? ` <small class="faint">${esc(c.note)}</small>` : ''}`;
  }

  // 记录器的状态：版本太旧、钩子没挂上、写文件出错时说清楚
  function notices() {
    const out = [];
    const version = String(beat?.plugin ?? '').match(/助手\s*([\d.]+)/)?.[1];
    if (version && S.older(version, S.MIN_ASSISTANT)) out.push(['warn', '助手版本偏旧', `游戏里上次运行的助手是 ${version}，从 ${S.MIN_ASSISTANT} 起才会记录魂之盘：更新插件并重开游戏后再打。`]);
    const s = beat?.soulWager;
    if (s?.hook) out.push(['bad', '记录器没有完全挂上', s.hook]);
    if (s?.error) out.push(['bad', '记录器报错', s.error]);
    if (bad > 0) out.push(['info', '有记录读不了', `有 ${bad} 行记录读不了（多半是正在写的最后一行），已跳过。`]);
    return out.map(([cls, title, text]) => `<div class="alert ${cls}"><b>${esc(title)}</b><span>${esc(text)}</span></div>`).join('');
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

  // 指定大关、从头重打：能不能点和原因由插件给（a.goals），这里只显示；已经在打、等玩家选、助手太旧时不出现
  function goalBox(c, a) {
    if (!a || c.running || c.choice) return '';
    if (!a.goals) return a.live ? `<div class="alert info"><b>需要更新助手</b><span>「指定大关」和「从头重打」要助手 ${S.GOAL_ASSISTANT} 起才有：关掉游戏，终端会换上新版助手，再打开游戏。</span></div>` : '';
    const list = a.groups.filter(g => a.goals.pick.has(g.d));
    if (a.goals.redo || !list.length) return `<div class="alert warn"><b>现在不能指定</b><span>指定大关、从头重打：${esc(a.goals.redo || '还不知道当前赛季有哪些大关')}</span></div>`;
    const why = d => a.goals.pick.get(d) ?? '';
    if (!list.some(g => g.d === picked)) picked = list[0].d;
    const off = c.canStart && !ask ? '' : 'disabled', locked = list.map(g => why(g.d)).find(Boolean);
    const gates = list.map(g => `<button class="btn sm soul-gate" data-act="soul-pick" data-d="${g.d}" aria-pressed="${g.d === picked}" ${why(g.d) ? 'disabled' : ''} title="${esc(why(g.d) || (g.before || g.clear > 0 ? '已经通关过，可以再打' : '还没通关'))}">第 ${S.gate(g.d)} 大关${g.before || g.clear > 0 ? ' ✓' : ''}</button>`).join('');
    const redo = a.trip?.open
      ? `<button class="btn sm" data-act="soul-redo" ${off}>接着从头重打</button><button class="btn sm" data-act="soul-redo-new" ${off} title="这一趟的进度清掉，从第 1 大关重新打起">重新从第 1 大关开始</button>`
      : `<button class="btn sm" data-act="soul-redo" ${off}>从头重打</button>`;
    return `<div class="fgroup"><header><h3>指定大关 / 从头重打</h3><small>✓ 是已经通关过的</small></header>
      <div class="frow"><div class="f-label">指定大关<small>通关一次就停${locked ? `；${esc(locked)}` : ''}</small></div><div class="f-ctl">${gates}<button class="btn sm" data-act="soul-only" ${why(picked) ? 'disabled' : off}>只打第 ${S.gate(picked)} 大关</button></div></div>
      <div class="frow"><div class="f-label">从头重打<small>从第 1 大关起，每个大关再通关一次${a.trip ? `；${esc(a.trip.text)}` : ''}</small></div><div class="f-ctl">${redo}</div></div>
      <div class="frow"><div class="f-label">说明</div><div class="f-ctl"><small>${esc(a.goals.note)}</small></div></div></div>`;
  }

  const TRIP = { done: '<span class="tag good">通关了</span>', now: '<span class="tag info">正在打</span>', left: '<span class="tag">还没打完</span>', '': '' };

  // 自动打：返回 { actions, alerts, answer, main, side }；停手了写清停在哪、为什么
  function auto() {
    const c = S.control(App.status, beat), a = S.auto(beat);
    const none = { actions: '', alerts: '', answer: '', main: '', side: '', sub: '' };
    if (!c.show) return none;
    if (ask && Date.now() - ask.at > 20000) { ask = null; App.toast('助手 20 秒没有回应：看看游戏是不是停在后台或断线了'); }
    const p = a?.play, off = ask ? 'disabled' : '';
    const actions = c.running
      ? `<button class="btn danger" data-act="soul-stop" ${c.canStop && !ask ? '' : 'disabled'} title="正在打的这一场会先由游戏打完">停止</button>`
      : c.choice
        ? `${a.goals ? `<button class="btn" data-act="soul-cancel" ${off} title="什么都不动，手里那一局留着">先不打</button>` : ''}<button class="btn danger" data-act="soul-giveup" ${c.canStart ? off : 'disabled'} title="放弃手里这一局，从第 1 关重新开">${esc(a.choices[1])}</button><button class="btn primary" data-act="soul-continue" ${c.canStart ? off : 'disabled'}>${esc(a.choices[0])}</button>`
        : `<button class="btn primary" data-act="soul-start" ${c.canStart ? off : `disabled title="${esc(c.reason || '现在不能开始')}"`}>开始自动打</button>`;
    const sub = ask ? ask.text : c.reason ? `现在不能开始：${c.reason}` : c.running ? '正在游戏里打，别手动点魂之盘的商店和阵容。' : c.choice ? '手里有一局没打完，选接着打还是放弃。' : '会自己去魂之盘大厅，只打还没通关的大关，打到当前赛季全部通关为止。';
    const answer = a?.running && p ? `<div class="answer">${fig('正在打', `${S.gate(p.d)} · ${p.s}`, '', '', '大关 · 小关')}${fig('剩余命数', num(p.life), '', '', `金币 ${num(p.coin)}`)}${fig('这一手模拟胜率', a.win == null ? '—' : `${Math.round(a.win * 100)}%`)}${fig('局数', `${a.done} / ${a.limit}`, '局', '', '保险上限')}</div>` : '';
    const playing = a?.running && p ? S.policy(policyInfo, p.d, live()) : null;
    const cls = a?.choice ? 'warn' : a?.cls === 'bad' ? 'bad' : a?.cls === 'warn' ? 'warn' : 'info';
    const problem = App.status?.soulDecider?.ready && App.status.soulDecider.problem;
    const alerts = (a?.text ? `<div class="alert ${cls}"><span>${esc(S.gateText(a.text))}${playing ? ` · <span title="${esc(playing.note)}">${playing.lost ? '' : '打法：'}<b>${esc(playing.name)}</b></span>` : ''}${a.step ? `<br><small class="faint">${esc(S.gateText(a.step))}</small>` : ''}${a.goalText ? `<br><small class="faint">${esc(a.goalText)}</small>` : ''}${a.stopped ? `<br><small class="faint">${esc(`这次打完 ${a.stopped.done} 局；停在：${S.gateText(a.stopped.at)}`)}</small>` : ''}</span></div>` : '')
      + (a?.hook ? `<div class="alert bad"><b>自动打没有完全挂上</b><span>${esc(a.hook)}</span></div>` : '')
      + (problem ? `<div class="alert warn"><b>决策程序有问题</b><span>${esc(problem)}</span></div>` : '');
    // 还没进过大厅就没有赛季名单：打法文件里只有一季时先按它列，不止一季就等进过大厅再列
    const list = a?.groups?.length ? a.groups : S.listed(policyInfo).map(d => ({ d, runs: 0, state: '还不知道', cls: '' }));
    const groups = list.length ? sec('各大关', '用的打法的几成是模拟器里的单局通关率，不是真游戏战绩', `<div class="soul-scroll"><table class="t"><thead><tr><th>大关</th><th>用的打法</th><th>结果</th>${a?.trip ? '<th>从头重打这一趟</th>' : ''}<th class="num">这次打了</th><th class="num">命用完</th><th class="num">主动放弃</th><th class="num">最远</th><th class="num">胜 / 败</th></tr></thead><tbody>${list.map(g => {
      const way = S.policy(policyInfo, g.d, live());
      return `<tr><td class="nowrap" title="游戏里的关卡组编号 ${g.d}">第 ${S.gate(g.d)} 大关</td><td class="nowrap"><span class="tag ${way.cls}" title="${esc(way.note)}">${esc(way.name)}</span></td><td class="nowrap"><span class="tag ${g.cls}">${g.state}</span>${g.before && g.state !== '以前通关过' ? ' <small class="faint">以前通关过</small>' : ''}</td>${a?.trip ? `<td class="nowrap">${TRIP[g.trip]}</td>` : ''}${g.runs ? `<td class="num">${g.runs} 局</td><td class="num">${g.dead}</td><td class="num">${g.giveup}</td><td class="num">第 ${g.best} 关</td><td class="num">${g.wins} / ${g.losses}</td>` : '<td class="num faint" colspan="5">—</td>'}</tr>`;
    }).join('')}</tbody></table></div>`, { flush: true }) : policyInfo?.groups ? sec('各大关', '', empty('还不知道现在是哪一季。', '开始后进了魂之盘大厅，这里会列出五个大关、各自用的打法和结果。'), { flush: true }) : '';
    const rows = (a?.runs ?? []).slice(0, 10).map(r => `<li><div><span class="r-title"><span class="tag ${r.cls}">${r.again ? '重新' : ''}${esc(r.how)}</span> 第 ${S.gate(r.d)} 大关 <small class="faint">${r.how === '通关' ? '全部打过' : `停在第 ${r.s} 关`}${r.adopted ? '，从你手动打的那一局接手' : ''}${r.policy ? ` · ${esc(r.policy)}` : ''}</small></span><span class="r-sub">${esc(when(r.end))} · ${r.wins} 胜 ${r.losses} 败</span></div></li>`).join('');
    const runs = rows ? sec('自动打最近的局', a.total > 10 ? `一共 ${num(a.total)} 局，这里是最近 10 局` : '', `<ul class="rows soul-rows">${rows}</ul>`, { flush: true }) : '';
    const limitCtl = c.running || !a ? '' : `<div class="frow"><div class="f-label">保险上限<small>最多打多少局</small></div><div class="f-ctl"><input type="number" class="w6" min="1" max="300" step="1" data-act="soul-limit" value="${limit ?? a.limit ?? 60}"><span class="unit">局</span></div></div>`;
    const side = `<div class="fgroup"><header><h3>自动打</h3>${a ? `<span class="tag ${a.cls}">${esc(a.label)}</span>` : ''}</header>
      <div class="frow"><div class="f-label">状态<small>${a?.at ? `${a.atLabel} ${esc(when(a.at))}` : '默认关着'}</small></div><div class="f-ctl"><small>${a?.season ? `赛季和通关情况是助手上次进大厅时读到的（第 ${a.season} 季）` : '开始后读取赛季'}</small></div></div>${limitCtl}</div>`;
    return { actions, alerts, answer, main: `${goalBox(c, a)}${groups}${runs}`, side, sub, footNote: App.status?.soulDecider && (list.length || !policyInfo?.groups) ? (policyInfo?.groups ? '「用的打法」里的几成是在模拟器里打出来的单局通关率，不是真游戏的战绩，也不保证你能打成这样：模拟用的是固定的一套服装破度，你的破度不同，实际会更高或更低。「第几轮」是训练到第几轮的网络，「预演」是没训练过、每一手现场模拟着选。' : '打法信息读不到（不影响自动打）。') : '' };
  }

  function battleSec(m) {
    const list = [...m.battles].reverse();
    const rows = list.slice(0, shown).map(b => `<tr><td class="nowrap">${esc(when(b.at))}</td><td class="nowrap">第 ${S.gate(b.d)} 大关 · 第 ${b.s} 关</td><td>${winTag(b)}</td>
      <td class="num">${Number.isFinite(b.ticks) ? `${(b.ticks / 100).toFixed(1)} 秒` : '—'}</td><td class="num">${hpText(b.blueHp)}</td><td class="num">${hpText(b.redHp)}</td><td class="num">${b.life ?? '—'}</td>${m.check ? `<td>${checkTag(b)}</td>` : ''}</tr>`).join('');
    const more = list.length > shown ? `<button class="btn sm" data-act="soul-more">再显示 ${Math.min(30, list.length - shown)} 场（还有 ${list.length - shown} 场）</button>` : '';
    return sec('最近的对局', '新的在前；时长是战斗内的时间，不受倍速影响', list.length ? `<div class="soul-scroll"><table class="t"><thead><tr><th>时间</th><th>关卡</th><th>胜负</th><th class="num">时长</th><th class="num">我方剩余血量</th><th class="num">敌方剩余血量</th><th class="num">剩余命数</th>${m.check ? '<th>模拟器</th>' : ''}</tr></thead><tbody>${rows}</tbody></table></div>` : empty('还没有打过一场。', '记到了商店或阵容，打一场后这里会出现。'), { flush: true, tools: more });
  }

  function runSec(m) {
    const rows = [...m.runs].reverse().slice(0, 12).map(r => {
      const [text, cls] = S.RESULT[r.result];
      return `<li><div><span class="r-title"><span class="tag ${cls}">${text}</span> 第 ${S.gate(r.d)} 大关 <small class="faint">${r.result === 'clear' ? '全部打过' : `打到第 ${r.stage} 关`}${r.partial ? '，从中途开始记的' : ''}</small></span>
        <span class="r-sub">${esc(when(r.at))} · ${r.wins} 胜 ${r.losses} 败${r.life != null ? ` · 剩 ${r.life} 命` : ''} · 刷新 ${r.refresh} 次花 ${r.refreshCost} 金币 · 买 ${r.buys} 卖 ${r.sells} 强化 ${r.upgrades}</span></div></li>`;
    }).join('');
    return sec('每一局', '进副本到通关、失败或放弃算一局', rows ? `<ul class="rows soul-rows">${rows}</ul>` : empty('还没有完整的一局。', ''), { flush: true });
  }

  function shopSec(m) {
    const t = m.stats;
    const loss = m.losses.length ? `输了之后 ${m.losses.filter(x => x.sameStage).length} / ${m.losses.length} 次是重打同一关，${m.losses.filter(x => x.newShop).length} 次商店换了新的。` : '还没有输过再打的记录。';
    return sec('商店', '每次进商店和刷新出来的商品', `<dl class="kv">${S.TYPE.map((name, i) => `<dt>${esc(name)}</dt><dd>${pct(t.byType[i], t.draws)}<small>${num(t.byType[i])} 件</small></dd>`).join('')}<dt>打折</dt><dd>${pct(t.discounts, t.draws)}<small>${num(t.discounts)} 件</small></dd></dl>
      <p class="soul-note">共 ${num(t.draws)} 件。${esc(loss)}</p>`);
  }

  function render(el) {
    const m = model;
    const A = auto();
    const reload = '<button class="btn" data-act="soul-reload">重新读取</button>';
    const sub = A.sub || (m?.last ? `最近一条记录 ${esc(when(m.last))}。` : '游戏里的助手把每一场记下来：商店、买卖、阵容和胜负。');
    const head = `<div class="ph"><div class="ph-titles"><h1>魂之盘 · PVE</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${reload}${A.actions}</div></div>`;
    const foot = body => `<footer class="page-foot"><details><summary>数据来源与说明</summary><div class="foot-body">
      <div>记录只看不动：不发请求、不改结算。数据来自游戏内助手，进游戏打魂之盘时才会更新，文件在 <code>captures/account/soul-wager.jsonl</code>。</div>
      ${S.control(App.status, beat).show ? '<div>自动打是另外一项，默认关着，只有你点了开始才会动；在能走动的普通地图、主菜单或魂之盘里都能开始，游戏里按 F10「日常」页也行。格鲁菲终端要开着（可以缩在托盘里），每一手由它算。</div><div>「开始自动打」按顺序打当前赛季还没通关的大关，命用完或追不上就放弃这一局重开；你手动打到一半的局不会动，会先问你接着打还是放弃。买卖、强化、刷新只花这一局里发的魂之盘金币，不动账号里的货币、体力和装备；战斗由游戏真实打完。服务器拒绝、金币对不上、弹窗或有人手动点过都会停手，不重试。每一步写在 <code>captures/account/soul-auto.log</code>。</div>' : ''}
      ${A.footNote ? `<div>${esc(A.footNote)}</div>` : ''}${body ?? ''}</div></details></footer>`;
    if (!m?.available) {
      const emptyBox = readAt && (missing || m) ? empty('还没有记录。', '照常打魂之盘，每进一次商店、每打一场都会自动写进 <code>captures/account/soul-wager.jsonl</code>，这里随后显示。') : '<div><div class="empty loading">正在读取…</div></div>';
      el.innerHTML = `${head}${notices()}${A.alerts}${A.answer}<div class="layout"><div class="layout-main">${A.main}${sec('对局记录', '', emptyBox, { flush: true })}</div><div class="layout-side">${A.side}</div></div>${foot()}`;
      return;
    }
    const t = m.stats, play = m.season?.play;
    const checkAt = m.check?.at ? ` 模拟器核对于 ${esc(when(m.check.at))}。` : '';
    const seasonIds = S.seasonGroups(m.season?.id, m.check, S.auto(beat));
    const season = m.season?.id > 0 ? `当前第 ${m.season.id} 季${seasonIds.length ? `（关卡组 ${esc(seasonIds.join('、'))}）` : ''}，已通关 ${m.season.cleared.length ? `第 ${esc(m.season.cleared.map(S.gate).join('、'))} 大关` : '0 个大关'}${play?.d > 0 ? `；记录时正在打第 ${S.gate(play.d)} 大关第 ${play.s} 关，剩 ${play.life} 命、${play.coin} 金币` : ''}。` : '还没记到赛季信息：进一次魂之盘大厅就有。';
    const answer = A.answer || `<div class="answer">${fig('局', num(t.runs), '', '', `通关 ${t.clears}`)}${fig('场战斗', num(t.battles), '', '', `胜 ${t.wins}`)}${fig('单场胜率', pct(t.wins, t.battles))}${m.check ? fig('模拟器算对', t.checked ? `${t.same} / ${t.checked}` : '—', '', t.checked ? (t.same === t.checked ? 'good' : 'bad') : '') : ''}</div>`;
    el.innerHTML = `${head}${notices()}${A.alerts}${answer}
      <div class="layout"><div class="layout-main">${A.main}${battleSec(m)}${runSec(m)}</div>
      <div class="layout-side">${A.side}${sec('赛季', '', `<p class="soul-note">${season}${checkAt}</p>`)}${shopSec(m)}</div></div>${foot()}`;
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
