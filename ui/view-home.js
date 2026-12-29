// 「总览」页：一键任务中心。主栏「等你处理」一行一件（每个一键操作都能直接点），其后是练度变化 / 资源与抽取 / 装备 / 珍藏集；侧栏是账号数字、上次一键日常、助手连接
(function () {
  'use strict';
  const { esc, big, ago, when, hhmm } = App.h;
  const h = App.h;
  const Outfit = globalThis.BD2Outfit;

  const MODE = { fiend: '魔兽', guild: '会战', challenge: '挑战' };
  const STATUS_CLS = { ok: 'good', growth: 'info', sp: 'warn', blocked: 'bad' };

  // ---------- 助手连接四步（侧栏）+ 阻塞提示 ----------
  function connState() {
    const s = App.status, snap = App.snapshot;
    const game = s?.game?.running, plugin = s?.plugin?.state;
    const blocked = plugin === 'on' && (s?.plugin?.name ?? '').includes('未适配');
    const steps = [
      { done: !!s, title: '本地服务', text: s ? `${esc(s.version ?? '')} 运行中` : '没有响应：请从「格鲁菲终端.exe」打开' },
      { done: !!game, title: '启动游戏', text: game ? '游戏运行中' : '游戏没有运行' },
      { done: plugin === 'on' && !blocked, title: '游戏内助手', text: blocked ? '未适配当前游戏版本，已停用' : plugin === 'on' ? `已连接 ${esc(s.plugin.name ?? '')}` : plugin === 'waiting' ? '等待助手加载…' : game ? '没有心跳：插件没加载或版本不符' : '进游戏后自动连接，按 F10 打开' },
      { done: !!s?.snapshot?.at && !s.snapshot.stale, title: '账号快照', text: s?.snapshot?.at ? `${hhmm(s.snapshot.at)}（${ago(s.snapshot.at)}）` : '还没有快照' },
    ];
    return { s, snap, steps, blocked };
  }

  function alerts(c) {
    const out = [];
    if (!c.s) out.push('<div class="alert bad"><b>本地服务没有响应</b><span>请从「格鲁菲终端.exe」打开</span></div>');
    if (c.blocked) out.push('<div class="alert bad"><b>游戏内助手未适配</b><span>游戏客户端更新了，已停用助手；需重新适配插件后再安装</span></div>');
    if (c.s && !c.s.snapshot?.at) out.push('<div class="alert bad"><b>还没有账号快照</b><span>进游戏后采集器会自动出一份</span></div>');
    return out.join('');
  }

  function connSec(c) {
    const now = c.steps.findIndex(x => !x.done);
    if (now < 0) return '<section class="sec"><div class="sec-head"><h2>助手连接</h2></div><div class="empty"><b>全部连好</b></div></section>';
    return `<section class="sec"><div class="sec-head"><h2>助手连接</h2><span class="sec-hint">${c.steps.filter(x => x.done).length} / ${c.steps.length} 步</span></div>
      <ul class="rows">${c.steps.map((x, i) => `<li class="${x.done ? 'idle' : ''}"><div><span class="r-title">${x.title}</span><span class="r-sub">${x.text}</span></div><span class="tag ${x.done ? 'good' : i === now ? 'warn' : ''}">${x.done ? '已连好' : i === now ? '这一步' : '等待'}</span></li>`).join('')}</ul></section>`;
  }

  // ---------- 等你处理：每个一键操作一行 ----------
  // rank：0 = 点了就直接做；1 = 要先同步给 F10 助手；2 = 现在没有要做的
  function pushedTag(at) { return at ? `<span class="tag good">已同步 ${hhmm(at)}</span>` : '<span class="tag accent">待同步</span>'; }
  const help = text => (text ? ` <span class="help" title="${esc(text)}">?</span>` : '');
  function row(o) {
    return { rank: o.rank, html: `<li class="${o.rank === 2 ? 'idle' : ''}"><div><span class="r-title">${o.title}</span>${help(o.help)}<span class="r-sub">${o.sub}</span></div>${o.tag || '<span></span>'}<div class="r-act">${o.btns || ''}</div></li>` };
  }

  function opsRow() {
    const p = App.gearOps?.();
    if (!p) return null;
    const c = p.counts;
    const gold = p.resources.find(r => r.key === '4:0'), powder = p.resources.find(r => r.key === '8:10');
    const work = c.useful + c.dismantle;
    const sub = `${c.useful} 件强化 / 精炼 · ${c.dismantle} 件分解${gold ? ` · 金币 ${big(Math.round(gold.need))}${gold.short ? '（不够）' : ''}` : ''}${powder ? ` · 粉末 ${big(Math.round(powder.need))}${powder.short ? '（不够）' : ''}` : ''}`;
    return row({ rank: work ? 1 : 2, title: '一键升级 / 精炼 / 分解', help: '有用的强化精炼到目标，没用的强化到档位再分解。进游戏按 F10 →「养成」页，确认后助手逐件执行；分解另需一次确认', sub, tag: pushedTag(App.store.gearOpsPushed),
      btns: `<button class="btn sm" data-act="ops-push">${App.store.gearOpsPushed ? '重新同步' : '同步给 F10 助手'}</button><a class="btn ghost sm" href="#grow">看清单</a>` });
  }

  function doomRow(a) {
    const d = a.doom;
    if (!d?.members?.length) return null;
    return row({ rank: 1, title: '末日之书一键穿戴', help: '全员穿满拿支援 bonus，4 个 C 位按伤害精配。先在游戏里进一次末日之书界面，再按 F10 →「穿戴」页确认',
      sub: `${d.characters} 人穿满 · ${d.carries.length} 名 C 位 · ${d.craft} 件要锻造${d.support != null ? ` · 支援 +${d.support.toFixed(2)}%` : ''}`, tag: pushedTag(App.store.doomPushed),
      btns: `<button class="btn sm" data-act="doom-push">${App.store.doomPushed ? '重新同步' : '同步给 F10 助手'}</button><a class="btn ghost sm" href="#doom">看配对</a><a class="btn ghost sm" href="#gear/craft">去装备制作</a>` });
  }

  function teamRows() {
    const picks = App.axisPicks?.() ?? [];
    const st = App.store.axes ?? {};
    const sync = App.status?.guideSync;
    if (!picks.length) return [row({ rank: 2, title: '本期配队 · 一键按轴配装', sub: sync?.state === 'running' ? '正在同步攻略库…' : '还没有选轴数据：去「配队」页点「立即同步」', btns: '<a class="btn ghost sm" href="#axes">去配队</a>' })];
    return picks.map(p => {
      const r = p.pick ?? p.fallback;
      const applied = r && st.applied?.guide === p.guide.id && st.applied?.axis === r.index;
      const tag = r ? `<span class="tag ${STATUS_CLS[r.status] ?? ''}">${p.pick ? globalThis.BD2Axis.STATUS_TEXT[r.status] : '没有能直接抄的'}</span>` : '';
      return row({ rank: p.pick ? 0 : 2, title: `配队 · ${MODE[p.mode]}：<a href="#axes/${p.mode}">${esc(p.guide.title)}</a>`, help: '默认选出能抄的最高分轴：自动排队、配装，F10 助手负责上阵、穿戴、战斗中换位',
        sub: `${r ? `${r.score != null ? `${r.score}e · ` : ''}${esc(r.tier)} · ${esc(String(r.title).replace(/\s+/g, ' ').slice(0, 26))}` : '没有带排轴的轴'}${applied && st.applied?.at ? ` · 上次配装 ${when(st.applied.at)}` : ''}`, tag,
        btns: r ? `<button class="btn sm" data-act="apply-pick" data-mode="${p.mode}">${applied ? '重新配装' : '一键配装'}</button>` : '' });
    });
  }

  function tacticRow() {
    const t = App.tacticStatus?.();
    if (!t) return null;
    return row({ rank: t.synced ? 2 : 1, title: '战术教材', help: '官方固定角色，进战斗后助手认关、换位、选技能。进关后 F10 会自动切到「战斗」页，点「按攻略调整本回合」',
      sub: t.error ? `同步失败：${esc(t.error)}` : `${t.stages} 关逐回合`, tag: t.error ? '<span class="tag bad">同步失败</span>' : t.synced ? `<span class="tag good">已同步 ${hhmm(t.synced)}</span>` : '<span class="tag accent">待同步</span>',
      btns: `<button class="btn sm" data-act="tactic-sync" ${t.syncing ? 'disabled' : ''}>${t.syncing ? '同步中…' : t.synced ? '重新同步' : '同步给 F10 助手'}</button><a class="btn ghost sm" href="#axes/tactic">看关卡</a>` });
  }

  function lockRow(a) {
    const n = a.lockSuggest.length;
    return row({ rank: n ? 0 : 2, title: '锁定完美适配装备', help: '锁给对应角色后不再洗、不再分给别人', sub: `${n} 件可锁定 · ${a.counts.locked} 件已锁`,
      btns: `<button class="btn sm" data-act="lock-all" ${n ? '' : 'disabled'}>全部锁定</button><a class="btn ghost sm" href="#grow/lock">逐件看</a>` });
  }

  function washRow(a) {
    const go = a.wash.filter(w => w.go);
    const b = a.washBudget;
    return row({ rank: go.length ? 0 : 2, title: '本期洗词条', help: '按「收益 ÷ 期望水晶」排好，游戏里手动洗；洗出目标词条时 F10 助手会提醒停手',
      sub: `${go.length} 件该洗 · 需水晶 ${big(b.spend)} / 库存 ${big(b.crystals)}`, btns: '<a class="btn ghost sm" href="#grow/wash">看洗练清单</a>' });
  }

  function todoSec(a) {
    const rows = [opsRow(), doomRow(a), ...teamRows(), tacticRow(), lockRow(a), washRow(a)].filter(Boolean);
    const todo = rows.filter(r => r.rank < 2).length;
    const plan = App.status?.plan;
    return `<section class="sec"><div class="sec-head"><h2>等你处理</h2><span class="sec-hint">${todo ? `${todo} 件事可以做` : '现在没有要做的'} · 按钮只是把计划同步给游戏内助手，改游戏数据前还要在游戏里再确认一次</span>
        <span class="sec-tools">${plan?.createdAt ? `<span class="tag ${plan.loaded ? 'good' : ''}">计划 ${hhmm(plan.createdAt)}${plan.loaded ? ' · 助手已载入' : ''}</span>` : ''}</span></div>
      <ul class="rows">${rows.map((r, i) => ({ r, i })).sort((x, y) => x.r.rank - y.r.rank || x.i - y.i).map(x => x.r.html).join('')}</ul></section>`;
  }

  // ---------- 账号概况 ----------
  // 近期魔兽轴里我缺的：缺角色 / 缺服装 / 服装破度低于攻略
  function monsterGaps() {
    const prefs = globalThis.BD2GearPrefs;
    const owned = new Map((App.snapshot.costumes ?? []).map(c => [c.Id, c.Level]));
    const gaps = [];
    for (const [uid, entry] of Object.entries(prefs?.monster ?? {})) {
      const id = Number(uid);
      const costumes = Object.entries(entry.costumes ?? {}).map(([cid, c]) => ({ id: Number(cid), ...c })).sort((a, b) => b.n - a.n);
      const top = costumes[0];
      if (!App.people.has(id)) { gaps.push({ uid: id, name: entry.name, kind: '缺角色', text: top ? `攻略穿「${top.name}」` : '', weight: entry.articles * 10 + entry.lineups }); continue; }
      if (!top) continue;
      const mine = owned.get(top.id);
      if (mine === undefined) gaps.push({ uid: id, name: entry.name, kind: '缺服装', text: `「${top.name}」${top.n} 个轴在用`, weight: entry.articles * 10 + top.n });
      else if (mine < top.level) gaps.push({ uid: id, name: entry.name, kind: '破度低', text: `「${top.name}」我 +${mine} / 攻略 +${top.level}`, weight: (entry.articles * 10 + top.n) / 2 });
    }
    return gaps.sort((a, b) => b.weight - a.weight);
  }

  // wiki 抽取标签（必抽 / 建议抽）里还没到保底线的服装；保底线都达到了就改列进阶线
  function pullList() {
    const levels = App.outfitMatch.levels ?? {};
    const pick = line => (Outfit?.items ?? [])
      .filter(item => item.tw >= 4 && !item.free && (levels[item.key] ?? -1) < item[line])
      .map(item => ({ item, level: levels[item.key] ?? -1, target: item[line], line }))
      .sort((a, b) => b.item.score - a.item.score || a.level - b.level);
    const min = pick('min');
    return (min.length ? min : pick('goal')).slice(0, 6);
  }

  function gearSec(a) {
    const c = a.counts;
    const slots = a.carry.length * 5;
    const perfect = a.carry.reduce((sum, x) => sum + x.perfect, 0);
    const empty = a.carry.reduce((sum, x) => sum + x.loadout.filter(y => !y).length, 0);
    return `<section class="sec">
      <div class="sec-head"><h2>装备分析</h2><span class="sec-hint">共 ${c.gear} 件 · 分析 ${App.analysisMs} ms</span><span class="sec-tools"><a href="#gear">去看 →</a></span></div>
      <dl class="kv">
        <dt>专武词条不匹配</dt><dd><a href="#gear/excl">${c.mismatch}</a>${c.mismatch ? ' <span class="tag bad">要处理</span>' : ''}</dd>
        <dt>输出角色</dt><dd><a href="#gear/carry">${a.carry.length}</a></dd>
        <dt>部位完美适配</dt><dd><a href="#gear/carry">${perfect}<small>/ ${slots}</small></a></dd>
        <dt>部位没有可用装备</dt><dd><a href="#gear/carry">${empty}</a>${empty ? ' <span class="tag bad">缺装备</span>' : ''}</dd>
        ${c.mismatchDefault ? `<dt>另有专武没有攻略样本<span class="help" title="按定位默认词条比对，仅供参考">?</span></dt><dd>${c.mismatchDefault}</dd>` : ''}
      </dl></section>`;
  }

  function changesSec() {
    const changes = (App.changes ?? []).slice(0, 8);
    return `<section class="sec">
      <div class="sec-head"><h2>游戏内最近变化</h2><span class="sec-hint">快照 ${when(App.snapshot.capturedAt)}</span>${changes.length ? '<span class="sec-tools"><button class="btn ghost sm" data-act="clear-changes">清空</button></span>' : ''}</div>
      ${changes.length ? `<ul class="rows">${changes.map(change => `<li><div>${change.instance ? `<a href="javascript:void 0" data-item="${esc(change.instance)}">${esc(change.text)}</a>` : esc(change.text)}</div><span class="tag ${change.kind === 'costume' ? 'accent' : ''}">${change.kind === 'costume' ? '服装' : '装备'}</span><span class="faint">${when(change.at)}</span></li>`).join('')}</ul>`
        : '<div class="empty">游戏里抽到 / 强化服装、强化 / 洗词条 / 精炼装备后，这里会自动列出变化（采集器约 1 分钟刷新一次快照）。</div>'}
    </section>`;
  }

  function resourceSec(a) {
    const t = a.tier;
    const gaps = monsterGaps().slice(0, 6);
    const pulls = pullList();
    return `<section class="sec">
      <div class="sec-head"><h2>资源与抽取</h2><span class="sec-hint">分解档位：${esc(t.why)}</span><span class="sec-tools"><a href="#outfits/pull">服装抽取规划 →</a></span></div>
      <dl class="kv">
        <dt>金币</dt><dd>${big(App.snapshot.resources?.balances?.['金币'])}</dd>
        <dt>米饭（免费 + 额外）</dt><dd>${big((App.snapshot.resources?.balances?.['免费米饭'] ?? 0) + (App.snapshot.resources?.balances?.['额外米饭'] ?? 0))}</dd>
        <dt>精炼水晶</dt><dd>${big(a.washBudget.crystals)}</dd>
      </dl>
      <div class="sec-sub">近期魔兽轴里我缺的</div>
      <ul class="rows">${gaps.map(g => `<li><div><span class="r-title">${h.pt(g.uid, 'sm')} ${esc(g.name)}</span><span class="r-sub">${esc(g.text)}</span></div><span class="tag ${g.kind === '破度低' ? 'warn' : 'bad'}">${g.kind}</span></li>`).join('') || '<li class="idle"><div class="r-sub">近期魔兽轴用到的角色和服装都齐了</div></li>'}</ul>
      <div class="sec-sub">wiki 必抽 / 建议抽${pulls[0]?.line === 'goal' ? '：保底已齐，还差进阶' : '：还没到保底'}</div>
      <ul class="rows">${pulls.map(p => `<li><div><span class="r-title">${esc(p.item.role)}·${esc(p.item.skin)}</span><span class="r-sub">${p.level < 0 ? '未拥有' : `+${p.level}`} → ${p.line === 'goal' ? '进阶' : '保底'} +${p.target} · ${esc(p.item.tag)}</span></div><span class="tag">${esc(p.item.tier || '')}</span></li>`).join('') || '<li class="idle"><div class="r-sub">必抽 / 建议抽都已达进阶线</div></li>'}</ul>
    </section>`;
  }

  // ---------- 侧栏 ----------
  function accountSec() {
    const snap = App.snapshot;
    const b = snap.resources?.balances ?? {};
    return `<section class="sec"><div class="sec-head"><h2>账号</h2><span class="sec-hint">${when(snap.capturedAt)} 的快照</span></div>
      <dl class="kv"><dt>角色</dt><dd>${esc(snap.characterCount)}</dd><dt>服装</dt><dd>${esc(snap.costumeCount)}</dd><dt>装备</dt><dd>${esc(snap.gearCount)}</dd><dt>金币</dt><dd>${big(b['金币'])}</dd><dt>天赋神药</dt><dd>${big(b['天赋神药'] ?? b['天赋药'])}</dd></dl></section>`;
  }

  function lastDailySec() {
    const d = App.status?.daily;
    if (!d) return '';
    const tasks = d.tasks ?? [];
    const n = state => tasks.filter(t => t.state === state).length;
    const ended = d.endedAt && !d.running;
    return `<section class="sec"><div class="sec-head"><h2>上次一键日常</h2><span class="sec-tools"><a href="#daily">去日常 →</a></span></div>
      <dl class="kv"><dt>状态</dt><dd>${d.running ? '进行中' : esc(d.status || '待命')}</dd>
        <dt>${ended ? '结束于' : '开始于'}</dt><dd>${ended ? when(d.endedAt) : d.startedAt ? when(d.startedAt) : '—'}</dd>
        <dt>完成</dt><dd>${n('done')}<small>项</small></dd>${n('fail') ? `<dt>失败</dt><dd>${n('fail')}<small>项</small></dd>` : ''}</dl></section>`;
  }

  function headSub(d) {
    if (!d) return '终端算好计划，同步给游戏内 F10 助手去执行';
    return d.running ? '一键日常正在跑' : `上次一键日常：${esc(d.status || '待命')}${d.endedAt ? `（${when(d.endedAt)}）` : ''}`;
  }

  App.register('home', {
    render(el) {
      const a = App.analysis;
      const c = connState();
      const d = App.status?.daily;
      const now = new Date();
      el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>今天 · ${now.getMonth() + 1} 月 ${now.getDate()} 日</h1><p class="ph-sub">${headSub(d)}</p></div>
          <div class="ph-actions"><a class="btn primary" href="#daily">去一键日常</a></div></div>
        ${alerts(c)}
        <div class="layout">
          <div class="layout-main">${todoSec(a)}${changesSec()}${resourceSec(a)}${gearSec(a)}${App.collectionCard?.() ?? ''}</div>
          <div class="layout-side">${accountSec()}${lastDailySec()}${connSec(c)}</div>
        </div>
        <div class="page-foot"><details><summary>数据状态 · 快照 ${when(App.snapshot.capturedAt)}</summary><div class="foot-body">
          <span>数据按 ${when(App.snapshot.capturedAt)} 的游戏快照计算${App.snapshot.generator ? `（采集器 ${esc(App.snapshot.generator)}）` : ''}；游戏里有变化约 1 分钟自动刷新。</span>
          <span>攻略库：${App.status?.guides?.syncedAt ? `${when(App.status.guides.syncedAt)} 同步（${ago(App.status.guides.syncedAt)}），共 ${esc(App.status.guides.count ?? '?')} 篇` : '还没同步'}</span>
        </div></details></div>`;
    },
    action(name, act) {
      if (name === 'clear-changes') return App.clearChanges();
      if (name === 'ops-push') return void App.pushGearOps();
      if (name === 'doom-push') return void App.pushDoomPlan();
      if (name === 'lock-all') return void App.lockAll();
      if (name === 'tactic-sync') return void App.syncTactic?.();
      if (name === 'apply-pick') {
        act.disabled = true;
        return void Promise.resolve(App.applyPick?.(act.dataset.mode)).finally(() => { act.disabled = false; });
      }
    },
  });
})();
