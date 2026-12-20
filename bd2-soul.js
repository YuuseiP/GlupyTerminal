// 魂之盘记录的解析与统计（页面 ui/view-soul.js 和本机校准脚本共用）。
// 输入：游戏内助手 0.1.4 起写的 captures/account/soul-wager.jsonl，一行一条，字段说明见 tools/SoulWager.cs 开头。
// 输出：每一局（进副本到通关 / 失败 / 放弃）、每一场战斗、商店抽到了什么。只读，不产生任何操作建议。
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.BD2Soul = factory();
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  const TYPE = ['地块', '角色', '装备'];
  const MIN_ASSISTANT = '0.1.4';

  // 最后一行可能正写到一半：解析不了的行只计数，不影响其余
  function parse(text) {
    const events = [];
    let bad = 0;
    for (const line of String(text ?? '').split('\n')) {
      if (!line.trim()) continue;
      try { const x = JSON.parse(line); if (x && typeof x.e === 'string') events.push(x); else bad++; } catch { bad++; }
    }
    return { events, bad };
  }

  const shopRow = r => ({ slot: r[0], type: r[1], id: r[2], price: r[3], orig: r[4], discount: !!r[5], reserved: !!r[6], sold: !!r[7] });
  const sameShop = (a, b) => !!a && !!b && a.length === b.length && a.every((x, i) => x.slot === b[i].slot && x.id === b[i].id && x.price === b[i].price);

  function analyze(events, check) {
    const runs = [], battles = [], draws = [], errors = [], losses = [];
    let run = null, shop = null, battle = null, season = null, sessions = 0, assistant = '', client = '', last = null, afterEnd = null, reload = null;

    const newRun = (x, partial) => {
      run = { at: x.at, d: x.d ?? x.play?.d ?? 0, stage: x.s ?? x.play?.s ?? 1, life: x.play?.life ?? null, result: 'open', partial: !!partial, wins: 0, losses: 0, refresh: 0, refreshCost: 0, buys: 0, sells: 0, upgrades: 0, battles: [], end: x.at };
      runs.push(run);
      shop = null;
      afterEnd = null;
      return run;
    };
    // 开始记录时已经打到一半的局，没有 enter：第一条带关卡的记录就算它的开头
    const ensure = x => {
      if (x.d > 0 && (!run || run.result !== 'open' || run.d !== x.d)) newRun(x, true);
      if (run) run.end = x.at;
      return run;
    };
    const roll = (x, rows, kind) => {
      const list = rows.map(shopRow);
      // 重新打开同一家商店会再发一遍同样的内容，不算新抽的；锁定的商品是留下来的，也不算
      const fresh = kind === 'refresh' || !sameShop(shop, list);
      if (afterEnd && kind === 'shop') { if (!afterEnd.win) losses.push({ d: x.d, s: x.s, lostAt: afterEnd.s, sameStage: afterEnd.s === x.s, newShop: fresh }); afterEnd = null; }
      if (fresh) for (const r of list) if (!r.reserved && !r.sold) draws.push({ at: x.at, d: x.d, s: x.s, kind, n: reload, ...r });
      shop = list;
    };

    for (const x of events) {
      last = x.at ?? last;
      switch (x.e) {
        case 'open': sessions++; assistant = x.assistant ?? assistant; client = x.client ?? client; break;
        // 当前赛季在 play.season 里：真实回应里 regular 是 0
        case 'main': season = { at: x.at, id: x.play?.season || x.regular || 0, cleared: x.cleared ?? [], play: x.play ?? null }; break;
        case 'enter': {
          const p = x.play ?? {};
          const resume = run && run.result === 'open' && run.d === p.d && p.s > 1 && run.stage === p.s;
          if (!resume) newRun({ ...x, d: p.d, s: p.s }, false);
          reload = p.reload ?? null;                        // 本关已刷新几次；draws[].n 就是它
          break;
        }
        case 'giveup': if (run && run.result === 'open') { run.result = 'giveup'; run.end = x.at; } shop = null; break;
        case 'shop': ensure(x); roll(x, x.shop ?? [], 'shop'); break;
        case 'refresh': if (ensure(x)) { run.refresh++; run.refreshCost += x.cost ?? 0; } reload = x.count ?? null; roll(x, x.shop ?? [], 'refresh'); break;
        case 'reserve': { const r = shop?.find(r => r.slot === x.slot); if (r) r.reserved = !!x.on; break; }
        case 'buy': if (ensure(x)) run.buys++; { const r = shop?.find(r => r.slot === x.slot); if (r) r.sold = true; } break;
        case 'sell': if (ensure(x)) run.sells++; break;
        case 'upgrade': if (ensure(x)) run.upgrades++; break;
        case 'start':
          ensure(x);
          battle = { key: x.at, at: x.at, d: x.d, s: x.s, seed: x.seed, mode: x.mode, blue: x.blue, red: x.red, status: 'started' };
          battles.push(battle);
          run?.battles.push(battle);
          break;
        case 'fight': {
          // 种子对得上才认；没记到 start（记录中途才开始）的单独成一场，没有阵容
          if (!battle || battle.seed !== x.seed || battle.status !== 'started') {
            battle = { key: x.at, at: x.at, d: x.d ?? x.group, s: x.stage, seed: x.seed, status: 'started' };
            battles.push(battle);
            ensure({ ...x, d: battle.d, s: battle.s })?.battles.push(battle);
          }
          Object.assign(battle, { status: 'fought', win: !!x.win, ticks: x.ticks, time: x.time, blueHp: x.blue, redHp: x.red, rng: x.rng, hp: x.hp, group: x.group });
          break;
        }
        case 'end': {
          ensure(x);
          const win = x.result === 1;
          if (battle && battle.status !== 'ended' && battle.d === x.d && battle.s === x.s) {
            if (battle.win == null) battle.win = win;
            Object.assign(battle, { status: 'ended', reported: win, life: x.life, coin: x.coin, gain: x.gain });
          }
          if (run) {
            win ? run.wins++ : run.losses++;
            run.life = x.life;
            if (x.cleared) run.result = 'clear';
            else if (x.life <= 0) run.result = 'dead';
            else if (x.next > 0) run.stage = x.next;
          }
          afterEnd = run?.result === 'open' ? { s: x.s, win } : null;
          battle = null;
          reload = 0;
          break;
        }
        case 'error': errors.push({ at: x.at, kind: x.kind, code: x.code }); break;
      }
    }

    const done = battles.filter(b => b.win != null);
    const results = check?.battles ?? {};
    for (const b of battles) b.check = results[b.key] ?? null;
    const checked = battles.filter(b => b.check && b.check.ok != null);
    const byType = [0, 1, 2].map(t => draws.filter(x => x.type === t).length);
    return {
      available: events.length > 0, sessions, assistant, client, last, season, runs, battles, draws, losses, errors,
      stats: {
        runs: runs.length, clears: runs.filter(r => r.result === 'clear').length,
        battles: done.length, wins: done.filter(b => b.win).length,
        checked: checked.length, same: checked.filter(b => b.check.ok).length,
        draws: draws.length, byType, discounts: draws.filter(x => x.discount).length, refresh: runs.reduce((n, r) => n + r.refresh, 0),
      },
    };
  }

  const RESULT = { clear: ['通关', 'good'], dead: ['失败', 'bad'], giveup: ['放弃', 'warn'], open: ['进行中', 'info'] };
  const older = (a, b) => { const p = v => String(v ?? '').split('.').map(Number), x = p(a), y = p(b); for (let i = 0; i < 3; i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) < (y[i] || 0); return false; };

  // 自动打的状态（插件心跳 soulAuto，SoulAutoCore.Beat()）：终端里没有决策程序时是 null，页面不显示这一块。
  // 心跳 2 秒一次，超过 40 秒没更新就当游戏关了或停住了，只说「上次」，不说正在打。
  const HOW = { 通关: 'good', 命用完: 'bad', 主动放弃: 'warn' };
  function auto(status, now = Date.now()) {
    const a = status?.soulAuto;
    if (!a) return null;
    const live = now - Date.parse(status.at) < 40000;
    const last = a.session ?? null, idle = !a.running && !a.status;
    const state = a.running && live ? (a.stopping ? ['正在停止', 'warn'] : ['正在自动打', 'accent'])
      : a.running ? ['没有更新', 'bad']
      : a.choice ? ['等你选', 'warn']
      : a.level >= 2 ? ['出问题停了', 'bad']
      : /全部通关$/.test(a.status || '') ? ['全部通关', 'good']
      : /打完了/.test(a.status || '') && !a.level ? ['打完了', 'good']
      : a.level === 1 ? ['停下了', 'warn']
      : a.status || last ? ['没在打', ''] : ['没开过', ''];
    // 每个大关一行：赛季名单是插件上次进大厅时读到的，局数只算最近一次开着的
    const tally = last?.groups ?? {}, cleared = new Set((a.season?.groups ?? []).filter(x => x[1]).map(x => x[0]));
    // 从头重打这一趟（助手 0.1.11 起，按赛季存盘）：done 是这一趟通关了的，和以前通关过是两回事
    const trip = a.redo && Array.isArray(a.redo.groups) ? { done: a.redo.done ?? [], open: !a.redo.end, text: a.goals?.trip ?? '' } : null;
    // 没有赛季名单 = 还没进过大厅，或者换季了：上一次打的是哪一季说不准，不拿它来列
    const ids = (a.season?.groups ?? []).map(x => x[0]);
    const groups = ids.map(d => {
      const t = tally[d] ?? { runs: 0, clear: 0, dead: 0, giveup: 0, best: 0, wins: 0, losses: 0 };
      const now = a.running && live && a.play?.d === d;
      const [state, cls] = t.clear > 0 ? [t.again > 0 ? '这次重新通关' : '这次通关', 'good'] : now ? ['正在打', 'accent'] : t.runs > 0 ? ['这次没通关', 'warn'] : cleared.has(d) ? ['以前通关过', 'good'] : ['还没打', ''];
      return { d, ...t, state, cls, before: cleared.has(d) && !(t.clear > 0), trip: trip ? (trip.done.includes(d) ? 'done' : now && a.goal === 'redo' ? 'now' : 'left') : '' };
    });
    // 指定大关、从头重打能不能点、为什么，都是插件算好给的；旧助手没有这一项
    const goals = a.goals ? { redo: a.goals.redo || '', note: a.goals.note || '', pick: new Map((a.goals.pick ?? []).map(([d, why]) => [d, why || ''])) } : null;
    return {
      live, running: !!a.running && live, label: state[0], cls: state[1], choice: !!a.choice && !a.running,
      text: a.running && !live ? `游戏没有再更新状态（关掉了，或者切到后台停住了）。最后停在：${a.step || a.status || '不清楚'}`
        : !idle ? a.status : !last ? '' : last.end ? `上次：${last.status}` : '上次没有正常结束：打到一半时游戏关掉了',
      groups, trip, goals, goalText: a.running && live ? a.goalText || '' : '', choices: a.choices ?? ['接着打这一局', '放弃它，重新开'], season: a.season?.id ?? 0, stopped: !a.running && last?.end && (idle || a.status === last.status) ? { at: last.stopped, why: last.status, done: last.done ?? 0 } : null,
      block: a.block || '', nonce: a.nonce || '',
      step: a.running && live ? a.step || '' : '', limit: a.limit, done: a.done ?? 0, hook: a.hook || '',
      play: a.play?.d > 0 ? a.play : null, win: typeof a.win === 'number' ? a.win : null,
      runs: [...(a.runs ?? [])].reverse().map(r => ({ ...r, cls: HOW[r.how] ?? '' })), total: a.total ?? 0,
      at: a.running ? a.startedAt : a.endedAt ?? last?.end ?? null, atLabel: a.running ? '开始于' : '上次结束于',
    };
  }

  // 「开始自动打 / 停止」按钮：app = 终端的 /api/app-status（没有本地服务时 null），beat = assistant-status.json。
  // show 假 = 终端里没有决策程序的文件夹，整块不出现；reason = 现在不能开始的原因，按第一次用时会遇到的先后排：
// 终端 → 游戏 → 助手 → 数据表（助手登录后从游戏导出，soulDecider.tables）→ 助手自己报的原因
  const AUTO_ASSISTANT = '0.1.6', GOAL_ASSISTANT = '0.1.11';   // 会自动打的、会指定大关和从头重打的
  const assistant = status => String(status?.plugin ?? '').match(/助手\s*([\d.]+)/)?.[1] ?? '';
  function control(app, beat, now = Date.now()) {
    const a = auto(beat, now), version = assistant(beat);
    const show = !!a || !!app?.soulDecider;
    const reason = !app ? '本地服务没有响应：请从「格鲁菲终端.exe」打开'
      : !('soulDecider' in app) ? '正在运行的终端还是旧版本：换上新编译的终端并重开'
      : !app.soulDecider?.ready ? app.soulDecider?.problem || '终端里没有决策程序'
      : !app.game?.running ? '游戏没开：先启动游戏，进到能走动的地图'
      : app.plugin?.state !== 'on' ? '游戏里的助手还没连上：等游戏载入完，或看看插件装好没有'
      : version && older(version, AUTO_ASSISTANT) ? `游戏里的助手是 ${version}，还不会自动打魂之盘：关掉游戏，终端会换上新版助手，再打开游戏`
      : app.soulDecider.tables === false ? '还没有魂之盘的数据表：在游戏里登录，助手会自动从游戏里导出，等几秒'
      : !a || !a.live ? '游戏里的助手没有报来自动打的状态：等几秒，游戏在后台停住时切回去一下'
      : a.running ? '' : a.block;
    return { show, reason, canStart: !reason && !!a && !a.running, canStop: !!a?.running && !!app && 'soulDecider' in app, running: !!a?.running, choice: !!a?.choice };
  }

  // 玩家叫「第 1～5 大关」：游戏里每季五个关卡组，编号 11～15 就是第 3 季的第 1～5 大关
  const gate = d => (d - 1) % 5 + 1;
  // 还没进过大厅、不知道当前是哪一季时，按打法文件列大关；文件里不止一季就不列，不猜（不然「第 1 大关」会出现两次）
  const listed = info => {
    const all = Object.keys(info?.groups ?? {}).map(Number).filter(d => d > 0).sort((x, y) => x - y);
    return new Set(all.map(d => Math.floor((d - 1) / 5))).size > 1 ? [] : all;
  };
  // 当前赛季的五个关卡组，给页面「赛季」那行用。模拟器核对文件（soul-wager-check.json）记的是它自己核对时的那一季，只有赛季号对得上才用；
  // 其次用助手上次进大厅读到的名单（auto 的结果）；都没有就按规律：第 3 季 11～15，往后每季加 5（第 4 季 16～20）
  function seasonGroups(id, check, auto) {
    if (!(id > 0)) return [];
    if (check?.season === id && check.seasonGroups?.length) return check.seasonGroups;
    if (auto?.season === id && auto.groups?.length) return auto.groups.map(g => g.d);
    return id >= 3 ? [0, 1, 2, 3, 4].map(i => 5 * id - 4 + i) : [];
  }
  const gateText = text => String(text ?? '').replace(/第 (\d+) 组/g, (_, d) => `第 ${gate(Number(d))} 大关`);

  // 每个大关现在用的打法叫什么：「第 2 轮 · 9.4 成」「预演 · 6 成」。info = 决策程序旁边的 policy-info.json，
  // live = /api/app-status 的 soulDecider.policies（used：实际用的；broken：加载失败的原因）。读不懂就照说读不到，不猜。
  // 终端日志用的同一套规则在 tools/app/SoulDecide.cs PolicyName()，改一边要改另一边。
  const LOST = '打法信息读不到';
  function tenths(wins, games) {
    let v = Math.floor(wins * 100 / games + 0.5) / 10;
    if (wins < games) v = Math.min(v, 9.9);   // 没全胜不写 10 成
    if (wins > 0) v = Math.max(v, 0.1);
    return String(v);
  }
  function policy(info, d, live) {
    const e = info?.groups?.[d], count = n => Number.isInteger(n) && n >= 0, lost = { name: LOST, cls: 'warn', note: '', lost: true };
    if (!e || !(e.kind === 'sim' || e.kind === 'net' && count(e.round) && e.round > 0)) return lost;
    if (e.wins !== null && !(count(e.wins) && count(e.games) && e.wins <= e.games)) return lost;
    const used = live?.used?.[d], why = live?.broken?.[d] ?? (used === 'sim' ? live?.broken?.['*'] : undefined);
    if (e.kind === 'net' && (used === 'sim' || why != null)) return { name: `预演（第 ${e.round} 轮${why != null ? '加载失败' : '没用上'}）`, cls: 'bad', note: why ?? '' };
    if (e.kind === 'sim' && used && used !== 'sim') return lost;
    const rate = e.wins === null || e.games === 0 ? '未测' : `${tenths(e.wins, e.games)} 成`;
    return { name: `${e.kind === 'net' ? `第 ${e.round} 轮` : '预演'} · ${rate}`, cls: e.kind === 'net' ? 'accent' : '', note: e.wins === null || !e.games ? '' : `模拟 ${e.games} 局，通关 ${e.wins} 局` };
  }

  return { TYPE, RESULT, MIN_ASSISTANT, AUTO_ASSISTANT, GOAL_ASSISTANT, parse, analyze, older, auto, control, gate, gateText, listed, policy, seasonGroups };
});
