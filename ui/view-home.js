// 「总览」页：一键任务中心。上半部分是助手连接状态和所有一键操作（每个都能直接点），下半部分是账号概况（练度变化 / 资源与抽取 / 装备 / 珍藏集）
(function () {
  'use strict';
  const { esc, big, ago, when, hhmm } = App.h;
  const h = App.h;
  const Outfit = globalThis.BD2Outfit;

  const ICON = {
    ops: '<path d="M12 19V5"/><path d="M5 12l7-7 7 7"/><path d="M5 21h14"/>',
    doom: '<path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20V3H6.5A2.5 2.5 0 0 0 4 5.5z"/><path d="M4 19.5A2.5 2.5 0 0 0 6.5 22H20v-5"/><path d="M12 7v6M9 10h6"/>',
    team: '<path d="M14.5 17.5L3 6V3h3l11.5 11.5"/><path d="M13 19l6-6"/><path d="M16 16l4 4"/><path d="M19 21l2-2"/>',
    tactic: '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="5"/><circle cx="12" cy="12" r="1"/>',
    lock: '<rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/>',
    wash: '<path d="M21 12a9 9 0 1 1-3-6.7L21 8"/><path d="M21 3v5h-5"/>',
  };
  const icon = key => `<span class="ic"><svg viewBox="0 0 24 24">${ICON[key]}</svg></span>`;
  const MODE = { fiend: '魔兽', guild: '会战', challenge: '挑战' };
  const STATUS_CLS = { ok: 'good', growth: 'info', sp: 'warn', blocked: 'bad' };

  // ---------- 顶部：账号概况 + 助手连接步骤 ----------
  function hero() {
    const s = App.status, snap = App.snapshot;
    const b = snap.resources?.balances ?? {};
    const game = s?.game?.running, plugin = s?.plugin?.state;
    const blocked = plugin === 'on' && (s?.plugin?.name ?? '').includes('未适配');
    const steps = [
      { done: !!s, title: '本地服务', text: s ? `${esc(s.version ?? '')} 运行中` : '没有响应：请从「格鲁菲终端.exe」打开' },
      { done: !!game, title: '启动游戏', text: `${game ? '游戏运行中 · ' : ''}${App.gameButton('')}` },
      { done: plugin === 'on' && !blocked, title: '游戏内助手', text: blocked ? '<span style="color:var(--bad)">未适配当前游戏版本，已停用：游戏客户端更新了，需重新适配插件后再安装</span>' : plugin === 'on' ? `已连接 ${esc(s.plugin.name ?? '')}` : plugin === 'waiting' ? '等待助手加载…' : game ? '<span style="color:var(--bad)">没有心跳：插件没加载或版本不符</span>' : '进游戏后自动连接，按 F10 打开' },
      { done: !!s?.snapshot?.at && !s.snapshot.stale, title: '账号快照', text: s?.snapshot?.at ? `${hhmm(s.snapshot.at)}（${ago(s.snapshot.at)}）· 游戏里有变化约 1 分钟自动刷新` : '还没有快照' },
    ];
    const now = steps.findIndex(x => !x.done);
    return `<div class="hero">
      <section class="hero-main">
        <div class="eyebrow">格鲁菲终端 · 总览</div>
        <h1>今天要做的事</h1>
        <p class="lede">下面每个按钮都是一键操作：终端算好计划，同步给游戏内 F10 助手去执行。数据按 ${when(snap.capturedAt)} 的游戏快照计算。</p>
        <div class="hero-stats">
          <div><b>${esc(snap.characterCount)}</b><span>角色</span></div>
          <div><b>${esc(snap.costumeCount)}</b><span>服装</span></div>
          <div><b>${esc(snap.gearCount)}</b><span>装备</span></div>
          <div><b>${big(b['金币'])}</b><span>金币</span></div>
          <div><b>${big(b['天赋药'])}</b><span>天赋药</span></div>
        </div>
      </section>
      <section class="hero-side">
        <h2>助手连接</h2>
        <ol class="steps">${steps.map((x, i) => `<li class="${x.done ? 'done' : i === now ? 'now' : ''}"><div><b>${x.title}</b><small>${x.text}</small></div></li>`).join('')}</ol>
      </section>
    </div>`;
  }

  // ---------- 一键操作 ----------
  function pushedTag(at) { return at ? `<span class="tag good">已同步 ${hhmm(at)}</span>` : '<span class="tag accent">待同步</span>'; }

  function opsAction() {
    const p = App.gearOps?.();
    if (!p) return '';
    const c = p.counts;
    const gold = p.resources.find(r => r.key === '4:0'), powder = p.resources.find(r => r.key === '8:10');
    const work = c.useful + c.dismantle;
    return `<section class="action ${work ? 'ready' : ''}">
      <div class="ah">${icon('ops')}<div><b>一键升级 / 精炼 / 分解</b><small>有用的强化精炼到目标，没用的强化到档位再分解</small></div>${pushedTag(App.store.gearOpsPushed)}</div>
      <div class="meta"><span class="${c.useful ? 'warn' : 'good'}"><b>${c.useful}</b>件要强化 / 精炼</span><span><b>${c.dismantle}</b>件分解</span>
        ${gold ? `<span class="${gold.short ? 'bad' : ''}"><b>${big(Math.round(gold.need))}</b>金币</span>` : ''}${powder ? `<span class="${powder.short ? 'bad' : ''}"><b>${big(Math.round(powder.need))}</b>粉末</span>` : ''}</div>
      <div class="row"><button class="btn primary" data-act="ops-push">${App.store.gearOpsPushed ? '重新同步' : '同步给 F10 助手'}</button><a class="btn ghost" href="#grow">看清单</a></div>
      <div class="how">进游戏按 F10 →「养成」页，确认后助手逐件执行；分解另需一次确认</div>
    </section>`;
  }

  function doomAction(a) {
    const d = a.doom;
    if (!d?.members?.length) return '';
    return `<section class="action ready">
      <div class="ah">${icon('doom')}<div><b>末日之书一键穿戴</b><small>全员穿满拿支援 bonus，4 个 C 位按伤害精配</small></div>${pushedTag(App.store.doomPushed)}</div>
      <div class="meta"><span><b>${d.characters}</b>人穿满</span><span><b>${d.carries.length}</b>名 C 位</span><span class="${d.craft ? 'warn' : 'good'}"><b>${d.craft}</b>件要锻造</span>${d.support != null ? `<span><b>+${d.support.toFixed(2)}%</b>支援</span>` : ''}</div>
      <div class="row"><button class="btn primary" data-act="doom-push">${App.store.doomPushed ? '重新同步' : '同步给 F10 助手'}</button><a class="btn ghost" href="#doom">看配对</a><a class="btn ghost" href="#doom/craft">锻造清单</a></div>
      <div class="how">先在游戏里进一次末日之书界面，再按 F10 →「穿戴」页确认</div>
    </section>`;
  }

  function teamAction() {
    const picks = App.axisPicks?.() ?? [];
    const st = App.store.axes ?? {};
    const plan = App.status?.plan;
    const sync = App.status?.guideSync;
    const row = p => {
      const r = p.pick ?? p.fallback;
      const applied = r && st.applied?.guide === p.guide.id && st.applied?.axis === r.index;
      const tag = r ? `<span class="tag ${STATUS_CLS[r.status] ?? ''}">${p.pick ? globalThis.BD2Axis.STATUS_TEXT[r.status] : '没有能直接抄的'}</span>` : '';
      return `<li><span class="tag">${MODE[p.mode]}</span><div class="grow"><div><a href="#axes/${p.mode}">${esc(p.guide.title)}</a></div>
        <small>${r ? `${r.score != null ? `${r.score}e · ` : ''}${esc(r.tier)} · ${esc(String(r.title).replace(/\s+/g, ' ').slice(0, 26))}` : '没有带排轴的轴'} ${tag}</small></div>
        <span class="end">${r ? `<button class="btn sm ${applied ? '' : 'primary'}" data-act="apply-pick" data-mode="${p.mode}">${applied ? '重新配装' : '一键配装'}</button>` : ''}</span></li>`;
    };
    return `<section class="action wide ${picks.some(p => p.pick) ? 'ready' : ''}">
      <div class="ah">${icon('team')}<div><b>本期配队 · 一键按轴配装</b><small>默认选出能抄的最高分轴：自动排队、配装，F10 助手负责上阵、穿戴、战斗中换位</small></div>
        ${plan?.createdAt ? `<span class="tag ${plan.loaded ? 'good' : ''}">计划 ${hhmm(plan.createdAt)}${plan.loaded ? ' · 助手已载入' : ''}</span>` : ''}</div>
      <ul class="list">${picks.map(row).join('') || `<li class="muted">${sync?.state === 'running' ? '正在同步攻略库…' : '还没有选轴数据：去「配队」页点「立即同步」'}</li>`}</ul>
      <div class="how">${st.applied ? `上次：${esc(String(st.applied.title ?? '').replace(/\s+/g, ' ').slice(0, 30))}（${when(st.applied.at)}）· ` : ''}PVP 进攻 + 防守、其他玩法在 <a href="#axes">配队</a> 页选</div>
    </section>`;
  }

  function tacticAction() {
    const t = App.tacticStatus?.();
    if (!t) return '';
    return `<section class="action ${t.synced ? '' : 'ready'}">
      <div class="ah">${icon('tactic')}<div><b>战术教材</b><small>官方固定角色，进战斗后助手认关、换位、选技能</small></div>${t.synced ? `<span class="tag good">已同步 ${hhmm(t.synced)}</span>` : '<span class="tag accent">待同步</span>'}</div>
      <div class="meta"><span><b>${t.stages}</b>关逐回合</span></div>
      ${t.error ? `<div class="note bad" style="margin:0">同步失败：${esc(t.error)}</div>` : ''}
      <div class="row"><button class="btn ${t.synced ? '' : 'primary'}" data-act="tactic-sync" ${t.syncing ? 'disabled' : ''}>${t.syncing ? '同步中…' : t.synced ? '重新同步' : '同步给 F10 助手'}</button><a class="btn ghost" href="#axes/tactic">看关卡</a></div>
      <div class="how">进关后 F10 会自动切到「战斗」页，点「按攻略调整本回合」</div>
    </section>`;
  }

  function lockAction(a) {
    const n = a.lockSuggest.length;
    return `<section class="action ${n ? 'ready' : ''}">
      <div class="ah">${icon('lock')}<div><b>锁定完美适配装备</b><small>锁给对应角色后不再洗、不再分给别人</small></div></div>
      <div class="meta"><span class="${n ? 'warn' : 'good'}"><b>${n}</b>件可锁定</span><span><b>${a.counts.locked}</b>件已锁</span></div>
      <div class="row"><button class="btn ${n ? 'primary' : ''}" data-act="lock-all" ${n ? '' : 'disabled'}>全部锁定</button><a class="btn ghost" href="#grow/lock">逐件看</a></div>
    </section>`;
  }

  function washAction(a) {
    const go = a.wash.filter(w => w.go);
    const b = a.washBudget;
    return `<section class="action">
      <div class="ah">${icon('wash')}<div><b>本期洗词条</b><small>按「收益 ÷ 期望水晶」排好，游戏里手动洗</small></div></div>
      <div class="meta"><span class="${go.length ? 'warn' : 'good'}"><b>${go.length}</b>件该洗</span><span><b>${big(b.spend)}</b>水晶</span><span><b>${big(b.crystals)}</b>库存</span></div>
      <div class="row"><a class="btn" href="#grow/wash">看洗练清单</a></div>
      <div class="how">洗出目标词条时 F10 助手会提醒停手</div>
    </section>`;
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

  function gearCard(a) {
    const c = a.counts;
    const slots = a.carry.length * 5;
    const perfect = a.carry.reduce((sum, x) => sum + x.perfect, 0);
    const empty = a.carry.reduce((sum, x) => sum + x.loadout.filter(y => !y).length, 0);
    return `<section class="card">
      <header><h2>装备分析</h2><small>共 ${c.gear} 件 · 分析 ${App.analysisMs} ms</small><a class="more" href="#gear">去看 →</a></header>
      <div class="kpis">
        <a class="kpi ${c.mismatch ? 'bad' : 'good'}" href="#gear/excl"><b>${c.mismatch}</b><span>专武词条不匹配</span></a>
        <a class="kpi" href="#gear/carry"><b>${a.carry.length}</b><span>名输出角色</span></a>
        <a class="kpi good" href="#gear/carry"><b>${perfect}<small> / ${slots}</small></b><span>部位完美适配</span></a>
        <a class="kpi ${empty ? 'bad' : ''}" href="#gear/carry"><b>${empty}</b><span>部位没有可用装备</span></a>
      </div>
      ${c.mismatchDefault ? `<div class="note">另有 ${c.mismatchDefault} 件专武没有攻略样本，按定位默认词条比对，仅供参考。</div>` : ''}
    </section>`;
  }

  function changesCard() {
    const changes = (App.changes ?? []).slice(0, 8);
    return `<section class="card">
      <header><h2>游戏内最近变化</h2><small>快照 ${when(App.snapshot.capturedAt)}</small>${changes.length ? '<button class="btn ghost sm more" data-act="clear-changes">清空</button>' : ''}</header>
      <ul class="list">${changes.map(change => `<li><span class="tag ${change.kind === 'costume' ? 'accent' : ''}">${change.kind === 'costume' ? '服装' : '装备'}</span><div class="grow"><div>${change.instance ? `<a href="javascript:void 0" data-item="${esc(change.instance)}">${esc(change.text)}</a>` : esc(change.text)}</div></div><span class="end faint">${when(change.at)}</span></li>`).join('')
        || '<li class="muted">游戏里抽到 / 强化服装、强化 / 洗词条 / 精炼装备后，这里会自动列出变化（采集器约 1 分钟刷新一次快照）。</li>'}</ul>
    </section>`;
  }

  function resourceCard(a) {
    const t = a.tier;
    const gaps = monsterGaps().slice(0, 6);
    const pulls = pullList();
    return `<section class="card">
      <header><h2>资源与抽取</h2><small>分解档位：${esc(t.why)}</small><a class="more" href="#outfits/pull">服装抽取规划 →</a></header>
      <div class="kpis">
        <div class="kpi"><b>${big(App.snapshot.resources?.balances?.['金币'])}</b><span>金币</span></div>
        <div class="kpi"><b>${big(t.rice)}</b><span>米饭（免费 + 额外）</span></div>
        <div class="kpi"><b>${big(a.washBudget.crystals)}</b><span>精炼水晶</span></div>
      </div>
      <div class="grid2">
        <div><h3 style="margin-top:0">近期魔兽轴里我缺的</h3>
          <ul class="list">${gaps.map(g => `<li>${h.pt(g.uid, 'sm')}<div class="grow"><div><b>${esc(g.name)}</b> <span class="tag ${g.kind === '破度低' ? 'warn' : 'bad'}">${g.kind}</span></div><small>${esc(g.text)}</small></div></li>`).join('') || '<li class="muted">近期魔兽轴用到的角色和服装都齐了</li>'}</ul></div>
        <div><h3 style="margin-top:0">wiki 必抽 / 建议抽${pulls[0]?.line === 'goal' ? '：保底已齐，还差进阶' : '：还没到保底'}</h3>
          <ul class="list">${pulls.map(p => `<li><div class="grow"><div><b>${esc(p.item.role)}</b>·${esc(p.item.skin)}</div><small>${p.level < 0 ? '未拥有' : `+${p.level}`} → ${p.line === 'goal' ? '进阶' : '保底'} +${p.target} · ${esc(p.item.tag)}</small></div><span class="end"><span class="tag">${esc(p.item.tier || '')}</span></span></li>`).join('') || '<li class="muted">必抽 / 建议抽都已达进阶线</li>'}</ul></div>
      </div>
    </section>`;
  }

  App.register('home', {
    render(el) {
      const a = App.analysis;
      el.innerHTML = `${hero()}
        <div class="section-title"><h2>一键操作</h2><span class="muted">按钮只是把计划同步给游戏内助手，真正改游戏数据前都要在游戏里再确认一次</span></div>
        <div class="actions">${teamAction()}${opsAction()}${doomAction(a)}${tacticAction()}${lockAction(a)}${washAction(a)}</div>
        <div class="section-title"><h2>账号概况</h2></div>
        <div class="cards">${changesCard()}${gearCard(a)}${resourceCard(a)}${App.collectionCard?.() ?? ''}</div>`;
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
