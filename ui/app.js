// 格鲁菲终端 · 界面核心：数据加载（快照 / 攻略偏好 / 本地锁 / C 服装设定）、状态栏、导航角标、路由（含旧链接跳转）、按轴配装同步、装备详情抽屉、通用渲染工具
(function () {
  'use strict';
  const G = globalThis.BD2Gear, AI = globalThis.BD2GearAI, Outfit = globalThis.BD2Outfit;
  const art = globalThis.BD2Art ?? {};
  const $ = (selector, el = document) => el.querySelector(selector);
  const esc = value => String(value ?? '').replace(/[&<>"']/g, ch => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[ch]);
  const STORE_KEY = 'bd2-v5';          // 设置：同步到 captures/app-state.json
  const TRACK_KEY = 'v5-track';        // 游戏内变化记录：只存本机（不带 bd2 前缀，旧页面不会上传）
  const TRADE_ENABLED = true;          // 跑商（含跑图）开关：0.3.0 起发布版也开着，页头标「测试中」；要藏起来就改成 false（侧栏入口、#trade 路由和日常里的跑商项一起消失），插件 AssistantUI.cs TradeEnabled 同步改

  // ---------- 通用格式 ----------
  const fmt = (value, digits = 2) => Number.isFinite(value) ? String(+value.toFixed(digits)) : '—';
  const big = value => !Number.isFinite(value) ? '—' : value >= 1e8 ? `${fmt(value / 1e8, 2)} 亿` : value >= 1e4 ? `${fmt(value / 1e4, value >= 1e6 ? 0 : 1)} 万` : String(Math.round(value));
  const time = text => { const d = new Date(text); return Number.isNaN(d.getTime()) ? null : d; };
  const ago = text => {
    const d = time(text); if (!d) return '—';
    const s = (Date.now() - d.getTime()) / 1000;
    if (s < 60) return '刚刚';
    if (s < 3600) return `${Math.floor(s / 60)} 分钟前`;
    if (s < 86400 * 2) return `${Math.floor(s / 3600)} 小时前`;
    return `${Math.floor(s / 86400)} 天前`;
  };
  const when = text => { const d = time(text); return d ? d.toLocaleString('zh-CN', { hour12: false, month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' }) : '—'; };
  const hhmm = text => { const d = time(text); return d ? d.toLocaleTimeString('zh-CN', { hour12: false, hour: '2-digit', minute: '2-digit' }) : '—'; };

  const OPTS = G?.options ?? AI.OPT;
  const optName = id => OPTS[id - 1] ?? `#${id}`;
  const optValue = option => !option ? '—' : `${optName(option.Id)} +${fmt(option.value)}${option.percent && !/%$/.test(optName(option.Id)) ? '%' : ''}`;
  const VERDICT = { keep: ['保留', ''], wash: ['该洗', 'warn'], lock: ['建议锁定', 'good'], dismantle: ['分解', 'bad'] };
  const KEEP = { gameLock: '游戏锁', localLock: '本地锁', worn: '穿戴中', carry: '主C适配', monster: '魔兽双抗', doom: '末日支援', doomSpare: '末日垫位', exclusiveKeep: '专武留一件' };

  // ---------- 状态 ----------
  const App = {
    TRADE_ENABLED,
    snapshot: null, analysis: null, locks: {}, status: null, store: {}, rowByInstance: new Map(),
    people: new Map(), charByInstance: new Map(), outfitMatch: { levels: {}, outfits: {} },
    views: {}, view: null, param: '', dirty: new Set(), error: null,
  };
  globalThis.App = App;
  const syncTradeNav = () => { const a = $('#nav a[data-view="trade"]'); if (a) a.hidden = !TRADE_ENABLED; };
  syncTradeNav();

  // ---------- 设置存储 ----------
  let storeTimer = 0;
  async function loadStore() {
    let local = {};
    try { local = JSON.parse(localStorage.getItem(STORE_KEY)) ?? {}; } catch { }
    try {
      const disk = await fetch('/api/store').then(r => r.json());
      if (disk?.[STORE_KEY]) local = JSON.parse(disk[STORE_KEY]);
    } catch { }
    App.store = { settings: {}, ...local };
    Outfit?.setCOverrides?.(App.store.costumeC);
  }
  // 「服装 → C 设定」逐套改的定位：wiki 服装 code → true（算 C）/ false（不算），和 wiki 默认一样的不存；改完立即重新分析
  App.setCostumeC = map => {
    const next = {};
    for (const [code, value] of Object.entries(map ?? {})) if (typeof value === 'boolean') next[code] = value;
    if (Object.keys(next).length) App.store.costumeC = next; else delete App.store.costumeC;
    Outfit?.setCOverrides?.(next);
    App.saveStore();
    App.keepScroll = true;
    App.reanalyze();
  };
  App.saveStore = () => {
    const text = JSON.stringify(App.store);
    try { localStorage.setItem(STORE_KEY, text); } catch { }
    clearTimeout(storeTimer);
    storeTimer = setTimeout(() => {
      fetch('/api/store', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ page: 'v5', data: { [STORE_KEY]: text } }) }).catch(() => { });
    }, 600);
  };

  // ---------- 快照 ----------
  function loadSnapshot() {
    return new Promise(resolve => {
      let got = null;
      globalThis.BD2ReceiveSnapshot = data => { got = data; };
      const script = document.createElement('script');
      script.src = `/captures/account/latest-snapshot.js?at=${Date.now()}`;
      script.onload = () => { script.remove(); resolve(got); };
      script.onerror = () => { script.remove(); resolve(null); };
      document.head.append(script);
    });
  }

  async function loadLocks() {
    try { App.locks = await fetch('/api/locks').then(r => r.json()) ?? {}; } catch { App.locks = {}; }
  }

  App.saveLocks = async () => {
    try {
      const reply = await fetch('/api/locks', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(App.locks) }).then(r => r.json());
      if (!reply.ok) throw new Error(reply.error);
    } catch (error) { App.toast(`锁定表保存失败：${error.message}`); }
  };

  // 末日之书一键穿戴：把当前分析的末日配装写成 captures/account/doom-plan.json，F10 助手读它走游戏的末日独立穿戴
  App.pushDoomPlan = async () => {
    const doom = App.analysis?.doom;
    if (!doom?.members?.length) return App.toast('还没有末日之书配装（缺账号快照）');
    if (await App.staleBlock('同步末日之书穿戴')) return;
    try {
      const body = { ...AI.doomPlanJson(doom), createdAt: new Date().toISOString(), snapshot: App.snapshot?.capturedAt ?? null };
      const reply = await fetch('/api/doom-plan', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json());
      if (!reply.ok) throw new Error(reply.error);
      App.store.doomPushed = body.createdAt;
      App.saveStore();
      App.toast(`已把 ${body.members.length} 人的末日穿戴同步给 F10 助手：进游戏按 F10 →「穿戴」页，点「末日之书一键穿戴」`);
      App.dirty.add('doom'); App.dirty.add('home'); App.keepScroll = true; App.render(); App.renderNav();
    } catch (error) { App.toast(`末日穿戴同步失败：${error.message}（格鲁菲终端需更新）`); }
  };

  // 一键升级 / 精炼 / 分解（bd2-gearops.js）：有用的强化到满级再精炼到目标，没用的强化到分解档位再分解；计划写进 captures/account/gear-ops.json 交给 F10 助手
  App.gearOps = () => {
    const Ops = globalThis.BD2GearOps;
    if (!Ops || !App.analysis || !App.snapshot) return null;
    if (App._opsFor !== App.analysis) { App._opsFor = App.analysis; App._ops = Ops.plan(App.analysis, App.snapshot, { locks: App.locks }); }
    return App._ops;
  };
  // quiet：日常页点「一键清日常」前自动重新同步（快照比上次同步新时），成功不弹提示、不重画；返回是否已同步
  App.pushGearOps = async ({ quiet = false } = {}) => {
    const Ops = globalThis.BD2GearOps;
    const plan = App.gearOps();
    if (!plan) { if (!quiet) App.toast('还没有装备分析（缺账号快照）'); return false; }
    if (await App.staleBlock('同步一键升级计划')) return false;
    try {
      const json = Ops.toJson(plan);
      const problems = Ops.check(json, App.snapshot, App.locks);
      if (problems.length) throw new Error(`计划自查没通过：${problems.slice(0, 3).join('；')}`);
      const body = { ...json, createdAt: new Date().toISOString(), snapshot: App.snapshot?.capturedAt ?? null };
      const reply = await fetch('/api/gear-ops', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json());
      if (!reply.ok) throw new Error(reply.error);
      App.store.gearOpsPushed = body.createdAt;
      App.store.gearOpsSnap = body.snapshot;
      App.saveStore();
      if (quiet) return true;
      App.toast(`已同步：${body.useful.length} 件强化 / 精炼、${body.dismantle.length} 件分解。进游戏按 F10 →「养成」页，点「一键升级 / 精炼 / 分解」`);
      App.dirty.add('grow'); App.dirty.add('home'); App.keepScroll = true; App.render(); App.renderNav();
      return true;
    } catch (error) { App.toast(`一键升级计划同步失败：${error.message}（格鲁菲终端需更新）`); return false; }
  };
  // 一键日常的「每日精炼 / 每日分解」用 gear-ops.json：快照比上次同步新（例如昨天免费招募抽到了新装备）就先自动重新同步
  App.gearOpsOutdated = () => !!App.snapshot?.capturedAt && App.store.gearOpsSnap !== App.snapshot.capturedAt;
  // 快照一更新就自动重新同步（同步过一次才自动；每份快照只试一次）：一键日常也可能从游戏里按 F7 / F10 发起，
  // 那时终端没机会先同步，分解清单还是旧的（12-04：清单里的装备前一天都分解完了，「每日分解」一件没做）
  let autoOpsFor = null;
  App.autoSyncGearOps = async () => {
    if (!App.store.gearOpsPushed || !App.analysis || !App.gearOpsOutdated()) return;
    const snap = App.snapshot.capturedAt;
    if (autoOpsFor === snap) return;
    autoOpsFor = snap;
    if (await App.pushGearOps({ quiet: true })) {
      App.toast('账号快照更新了，已自动把精炼 / 分解清单重新同步给游戏里的助手');
      App.dirty.add('grow'); App.dirty.add('daily'); App.dirty.add('home');
    }
  };

  // ---------- 按轴配装（bd2-team.js）：排队、配装、生成 F10 计划，自查通过才写 captures/account/gear-plan.json ----------
  let teamCtx = null, teamSnap = null;
  App.teamContext = () => {
    const T = globalThis.BD2Team;
    if (!T || !App.snapshot) return null;
    if (teamSnap !== App.snapshot) { teamCtx = T.prepare(App.snapshot, globalThis.BD); teamSnap = App.snapshot; }
    return teamCtx;
  };
  // opts = { axis, hints, status } 或 { pvp: { attack, defense } }；成功返回 { summary, people, createdAt }，失败已 toast 并返回 null
  async function pushTeamPlan(guide, opts, what) {
    const T = globalThis.BD2Team, ctx = App.teamContext();
    if (!ctx) { App.toast('还没有账号快照，不能配装'); return null; }
    if (await App.staleBlock(what)) return null;
    try {
      const r = T.build(ctx, guide, opts);
      const problems = T.check(r.plan, App.snapshot);
      if (problems.length) throw new Error(`计划自查没通过：${problems.slice(0, 3).join('；')}`);
      const body = { ...r.plan, createdAt: new Date().toISOString() };
      const reply = await fetch('/api/gear-plan', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(res => res.json());
      if (!reply.ok) throw new Error(reply.error || '本地服务拒收');
      return { summary: r.summary, people: r.people, createdAt: body.createdAt };
    } catch (error) { App.toast(`配装失败：${error.message}`); return null; }
  }
  const axesState = () => (App.store.axes ??= { mode: 'fiend', guide: {}, axis: {}, round: {} });
  App.applyAxis = async (guide, result, hints = []) => {
    App.toast('正在按此轴配装…');
    const r = await pushTeamPlan(guide, { axis: result.index, hints, status: result.status }, '按轴配装');
    if (!r) return null;
    axesState().applied = { guide: guide.id, axis: result.index, at: r.createdAt, title: result.title, snapshot: App.snapshot.capturedAt };
    App.saveStore();
    App.toast(`已按「${String(result.title).replace(/\s+/g, ' ').slice(0, 24)}」配装，计划已同步给 F10 助手${r.summary ? `：${r.summary}` : ''}。进游戏按 F10 →「穿戴」页一键穿戴，编辑队伍或公会战编队时「编队」页按计划上阵`);
    App.dirty.add('axes'); App.dirty.add('home'); App.keepScroll = true; App.render();
    return r;
  };
  App.applyPvp = async (guide, picks) => {
    App.toast('正在按两套阵容配装…');
    const r = await pushTeamPlan(guide, { pvp: picks }, 'PVP 配装');
    if (!r) return null;
    axesState().applied = { guide: guide.id, pvp: picks, at: r.createdAt, title: 'PVP 进攻 + 防守', snapshot: App.snapshot.capturedAt };
    App.saveStore();
    App.toast(`已按进攻 + 防守两套配装，计划已同步给 F10 助手${r.summary ? `：${r.summary}` : ''}。进游戏按 F10 →「穿戴」页一键穿戴，编辑队伍或公会战编队时「编队」页按计划上阵`);
    App.dirty.add('axes'); App.dirty.add('home'); App.keepScroll = true; App.render();
    return r;
  };

  // 完美适配的装备全部锁给对应角色（总览与养成页共用）
  App.lockAll = () => {
    const list = App.analysis?.lockSuggest ?? [];
    if (!list.length) return App.toast('没有需要锁定的完美适配装备');
    for (const s of list) {
      const profile = App.people.get(s.uid);
      App.locks[s.item.instance] = { uid: s.uid, name: profile?.name ?? s.name, item: s.item.name, templateId: s.item.Id, slot: s.item.SlotType, reason: '完美适配', at: new Date().toISOString() };
    }
    App.saveLocks();
    App.toast(`已锁定 ${list.length} 件完美适配装备`);
    App.keepScroll = true;
    App.reanalyze();
  };

  App.lock = (instance, uid, reason = '手动锁定') => {
    const item = App.snapshot.gear.find(g => g.instance === instance);
    const profile = App.people.get(uid);
    if (!item || !profile) return;
    App.locks[instance] = { uid, name: profile.name, item: item.name, templateId: item.Id, slot: item.SlotType, reason, at: new Date().toISOString() };
    App.saveLocks();
    App.reanalyze();
    App.toast(`已把「${item.name}」锁给 ${profile.name}，以后不再建议洗或分解它`);
  };
  App.unlock = instance => {
    const lock = App.locks[instance];
    if (!lock) return;
    delete App.locks[instance];
    App.saveLocks();
    App.reanalyze();
    App.toast(`已解除「${lock.item}」的本地锁`);
  };

  // ---------- 游戏内变化记录（服装等级、装备获得 / 消失 / 强化 / 洗词条 / 精炼） ----------
  function track(snapshot) {
    let t = null;
    try { t = JSON.parse(localStorage.getItem(TRACK_KEY)); } catch { }
    const costumes = {}, gear = {};
    for (const costume of snapshot.costumes ?? []) costumes[costume.Id] = costume.Level;
    for (const item of snapshot.gear ?? []) gear[item.instance] = `${item.Id}|${item.Level}|${(item.sub ?? []).map(o => o.Id).join(',')}|${(item.rank ?? []).join(',')}`;
    const changes = t?.changes ?? [];
    if (t && t.capturedAt !== snapshot.capturedAt) {
      const at = snapshot.capturedAt;
      const fresh = [];
      const charName = new Map(snapshot.characters.map(c => [c.UniqueCharId, c.name]));
      for (const costume of snapshot.costumes ?? []) {
        const before = t.costumes?.[costume.Id];
        if (before === undefined) fresh.push({ at, kind: 'costume', text: `获得服装 ${charName.get(costume.UseUniqueCharId) ?? ''}·${costume.name}（+${costume.Level}）` });
        else if (before !== costume.Level) fresh.push({ at, kind: 'costume', text: `${charName.get(costume.UseUniqueCharId) ?? ''}·${costume.name} +${before} → +${costume.Level}` });
      }
      let added = 0, gone = 0;
      for (const item of snapshot.gear ?? []) {
        const before = t.gear?.[item.instance];
        if (!before) { added++; continue; }
        if (before === gear[item.instance]) continue;
        const [, level, subs, rank] = before.split('|');
        const now = gear[item.instance].split('|');
        if (subs !== now[2]) fresh.push({ at, kind: 'gear', instance: item.instance, text: `${item.name} 洗词条：${subs.split(',').filter(Boolean).map(id => optName(+id)).join(' / ') || '空'} → ${now[2].split(',').filter(Boolean).map(id => optName(+id)).join(' / ')}` });
        else if (level !== now[1]) fresh.push({ at, kind: 'gear', instance: item.instance, text: `${item.name} 强化 +${level} → +${now[1]}` });
        else if (rank !== now[3]) fresh.push({ at, kind: 'gear', instance: item.instance, text: `${item.name} 精炼 ${G.rankText(rank.split(',').map(Number))} → ${G.rankText(item.rank)}` });
      }
      for (const instance of Object.keys(t.gear ?? {})) if (!(instance in gear)) gone++;
      if (added) fresh.push({ at, kind: 'gear', text: `新获得 ${added} 件装备` });
      if (gone) fresh.push({ at, kind: 'gear', text: `少了 ${gone} 件装备（分解或合成）` });
      changes.unshift(...fresh);
    }
    const next = { capturedAt: snapshot.capturedAt, costumes, gear, changes: changes.slice(0, 80) };
    try { localStorage.setItem(TRACK_KEY, JSON.stringify(next)); } catch { }
    App.changes = next.changes;
  }
  App.clearChanges = () => {
    try { const t = JSON.parse(localStorage.getItem(TRACK_KEY)); t.changes = []; localStorage.setItem(TRACK_KEY, JSON.stringify(t)); } catch { }
    App.changes = [];
    App.invalidate();
  };

  // ---------- 分析 ----------
  App.reanalyze = () => {
    if (!App.snapshot) return;
    const started = performance.now();
    App.analysis = AI.analyze({ snapshot: App.snapshot, prefs: globalThis.BD2GearPrefs, wikiRows: globalThis.BD, locks: App.locks, settings: App.store.settings });
    App.analysisMs = Math.round(performance.now() - started);
    App.rowByInstance = new Map(App.analysis.rows.map(row => [row.item.instance, row]));
    App.washByInstance = new Map(App.analysis.wash.map(wash => [wash.item.instance, wash]));
    App.people = new Map(App.analysis.people.map(p => [p.uid, p]));
    App.invalidate();
  };

  async function refreshSnapshot() {
    const snapshot = await loadSnapshot();
    if (!snapshot) { App.error = '还没有账号快照：启动游戏进到大厅，几秒后就会自动出现（存在 captures/account/）。游戏内助手（BepInEx + 插件）由终端启动时自动装进游戏，结果看底部状态栏或「设置 → 自动更新」；关了自动安装的话，运行终端文件夹里的 install-plugin.cmd 手动装'; App.invalidate(); return; }
    App.snapshot = snapshot;
    App.charByInstance = new Map(snapshot.characters.map(c => [c.instance, c]));
    App.charByUid = new Map();
    for (const c of snapshot.characters) if (!App.charByUid.has(c.UniqueCharId)) App.charByUid.set(c.UniqueCharId, c);
    try { App.outfitMatch = Outfit.matchSnapshot(snapshot); } catch { App.outfitMatch = { levels: {}, outfits: {} }; }
    track(snapshot);
    App.error = null;
    App.reanalyze();
  }

  // ---------- 渲染工具 ----------
  const h = App.h = {
    esc, fmt, big, ago, when, hhmm, optName, optValue, VERDICT, KEEP,
    gi(item, size = '', opts = {}) {
      if (!item) return `<span class="gi ${size} none" title="空">空</span>`;
      const path = art.gear?.[item.Id];
      const locked = App.locks[item.instance];
      const tip = `${item.name}${item.Level ? ` +${item.Level}` : ''} · ${AI.tierName(item)} · 精炼 ${G.rankText(item.rank)}${locked ? ` · 锁给 ${locked.name}` : ''}`;
      return `<span class="gi ${size} g${item.Grade ?? 1}" title="${esc(tip)}" ${opts.click !== false ? `data-item="${esc(item.instance)}"` : ''}>${path ? `<img src="/assets/gear/${esc(path)}" alt="" loading="lazy">` : esc(item.name.slice(0, 2))}${item.PrivateUniqueCharId > 0 ? '<span class="ex">专</span>' : ''}${item.Level ? `<span class="lv">+${item.Level}</span>` : ''}${locked ? '<span class="lk">🔒</span>' : ''}</span>`;
    },
    pt(uid, size = '') {
      const c = App.charByUid?.get(uid);
      // 同名角色的额外实例 UniqueCharId = 10000 + 角色ID×10 + 序号（普通实例为 角色ID×10 + 序号）；立绘表只按角色 ID 存，所以要还原
      const n = Number(uid);
      const base = n >= 10000 ? Math.floor((n - 10000) / 10) : Math.floor(n / 10);
      const path = (c && art.costumes?.[c.CostumeId]) ?? art.characters?.[uid] ?? art.characters?.[base];
      return `<span class="pt ${size} ${esc(c?.element ?? '')}">${path ? `<img src="/assets/gear/${esc(path)}" alt="" loading="lazy">` : ''}</span>`;
    },
    who(uid, extra = '', size = 'sm') {
      const p = App.people.get(uid);
      return `<span class="who">${h.pt(uid, size)}<span><b>${esc(p?.name ?? `#${uid}`)}</b>${extra ? `<br><small>${extra}</small>` : ''}</span></span>`;
    },
    // 副词条：对照期望词条标绿 / 标红
    subs(item, wantIds) {
      const subs = item.sub ?? [];
      if (!subs.length) return '<span class="opt empty">无副词条</span>';
      return `<span class="opts">${subs.map(o => `<span class="opt ${wantIds ? (wantIds.includes(o.Id) ? 'good' : 'bad') : ''}" title="${esc(optValue(o))}">${esc(optName(o.Id))}</span>`).join('')}</span>`;
    },
    // 期望词条：毕业配比里的词条加粗，其余是毕业 / 顶配面板里出现过、也算对的词条
    want(want, item) {
      if (!want) return '—';
      if (want.any) return '<span class="opt want">任意词条</span>';
      if (!want.ids.length) return '<span class="opt empty">词条池里没有要的词条</span>';
      const have = new Set((item?.sub ?? []).map(o => o.Id));
      const primary = new Set(want.primary ?? want.ids);
      return `<span class="opts">${want.ids.map(id => `<span class="opt want ${item && !have.has(id) ? 'miss' : ''}" ${primary.has(id) ? 'style="font-weight:600"' : 'title="毕业 / 顶配面板里也用"'}>${esc(optName(id))}</span>`).join('')}</span>`;
    },
    source(want) {
      if (!want) return '';
      const cls = want.ref === 'grad' ? 'good' : want.ref === 'guide' ? 'info' : want.ref === 'char' ? 'accent' : '';
      const label = want.ref === 'grad' ? (want.any ? '毕业面板 · 不挑' : '毕业面板') : want.ref === 'guide' ? '攻略同款' : want.ref === 'char' ? '攻略同角色' : '按定位默认';
      return `<span class="tag ${cls}" title="${esc(want.source)}">${label}${want.weak ? ' · 样本少' : ''}</span>`;
    },
    verdict(row) {
      const [label, cls] = VERDICT[row?.verdict] ?? ['—', ''];
      return `<span class="tag ${cls}">${label}</span>`;
    },
    tier(item) { return `<span class="tag">${esc(AI.tierName(item))}</span>`; },
    owner(item) { return item.owner !== '0' ? App.charByInstance.get(item.owner)?.name ?? '某角色' : ''; },
  };

  App.toast = text => {
    try { const list = globalThis.__glupyToasts ??= []; list.push({ at: new Date().toISOString(), route: location.hash, text: String(text) }); if (list.length > 30) list.shift(); } catch { }   // 问题反馈打包时带上最近弹过的提示
    const el = $('#toast');
    el.textContent = text;
    el.classList.add('show');
    clearTimeout(App.toastTimer);
    App.toastTimer = setTimeout(() => el.classList.remove('show'), 3200);
  };

  // ---------- 后台脚本报错（攻略库同步 / 立绘刷新）：弹窗和可展开详情都给退出码、输出末尾和完整日志路径，不只一行（12-17 社区评论 #34） ----------
  // 数据来自 captures/guides/sync-status.json、art-status.json 的 error / message、exitCode、output、log（tools/app/LocalServer.cs、tools/guide-sync.mjs 写）
  App.scriptErrorDetail = e => {
    if (!e || (e.exitCode == null && !e.output && !e.log)) return '';
    return `<details class="script-error"><summary>查看完整报错${e.exitCode != null ? `（退出码 ${esc(e.exitCode)}）` : ''}</summary>${e.output ? `<pre>${esc(e.output)}</pre>` : ''}${e.log ? `<small>完整日志：<code>${esc(e.log)}</code></small>` : ''}</details>`;
  };
  // 同时有几处失败（攻略库同步 + 立绘刷新）就叠几张卡，不互相盖掉；同一标题的卡换成最新的
  App.showScriptError = (title, e) => {
    if (!e) return;
    let box = document.getElementById('script-error');
    if (!box) {
      box = document.createElement('div');
      box.id = 'script-error';
      box.dataset.act = 'close-script-error';
      document.body.appendChild(box);
    }
    [...box.querySelectorAll('.se-card')].filter(card => card.dataset.title === title).forEach(card => card.remove());
    const card = document.createElement('div');
    card.className = 'se-card';
    card.dataset.title = title;
    card.setAttribute('role', 'dialog');
    card.setAttribute('aria-label', title);
    card.innerHTML = `<header><b>${esc(title)}</b><button class="btn sm ghost" data-act="close-script-error">关闭</button></header>
      <p class="se-why">${esc(e.error || e.message || '没有说明原因')}</p>
      <p class="muted">${e.exitCode != null ? `退出码 ${esc(e.exitCode)}` : '脚本没能启动或没有退出码'}</p>
      ${e.output ? `<pre>${esc(e.output)}</pre>` : ''}
      ${e.log ? `<p class="muted">完整日志：<code>${esc(e.log)}</code>（「问题反馈」打包时会带上）</p>` : ''}`;
    box.appendChild(card);
  };
  // 每次新的失败自动弹一次（按失败时间记在 App.store，重开页面不重复弹）
  function popScriptError(title, e, at) {
    if (!e || !at) return;
    const seen = App.store.scriptErrorSeen ??= {};
    if (seen[title] === at) return;
    seen[title] = at;
    App.saveStore();
    App.showScriptError(title, e);
  }

  // ---------- 装备详情抽屉 ----------
  App.openItem = instance => {
    const row = App.rowByInstance.get(instance);
    if (!row) return;
    const item = row.item;
    const wash = App.washByInstance.get(instance);
    const lock = App.locks[instance];
    const fit = row.fit;
    const dismantle = App.analysis.dismantle.find(d => d.item.instance === instance);
    const drawer = $('#drawer');
    $('.dh', drawer).innerHTML = `${h.gi(item, 'lg', { click: false })}<div><h2>${esc(item.name)}${item.Level ? ` +${item.Level}` : ''}</h2>
      <div class="chips" style="margin-top:4px">${h.tier(item)}<span class="tag">${esc(row.slot)}</span>${h.verdict(row)}</div></div>
      <button class="btn ghost x" data-act="close-drawer" title="关闭">✕</button>`;
    const people = [...App.people.values()].sort((a, b) => a.name.localeCompare(b.name, 'zh'));
    const lockTo = fit?.uid ?? (item.PrivateUniqueCharId > 0 ? item.PrivateUniqueCharId : null);
    $('.db', drawer).innerHTML = `${verdictCard(item, fit, wash, dismantle)}
      <div class="toolbar"><button class="btn" data-act="open-in-game" data-instance="${esc(instance)}">在游戏中打开</button><small class="muted">游戏开着时，助手约 3 秒内弹出装备详情，并把游戏窗口切到前面。</small></div>
      <details class="more"><summary>展开详情（主词条、判定理由、毕业面板、本地锁）</summary>
      <dl>
        <dt>主词条</dt><dd>${(item.main ?? []).map(o => esc(optValue(o))).join('<br>') || '—'}</dd>
        <dt>副词条</dt><dd>${(item.sub ?? []).map(o => `<span class="opt ${fit ? (fit.want.ids.includes(o.Id) ? 'good' : 'bad') : ''}">${esc(optValue(o))}</span>`).join(' ') || '<span class="opt empty">无</span>'}</dd>
        ${item.exclusive ? `<dt>专属词条</dt><dd>${esc(optValue(item.exclusive))}</dd>` : ''}
        <dt>精炼</dt><dd>${esc(G.rankText(item.rank))}${refineNote(item, fit?.want)}</dd>
        <dt>穿戴</dt><dd>${esc(h.owner(item) || '没人穿')}${item.LockFlag ? ' · 游戏内已上锁' : ''}</dd>
        ${item.PrivateUniqueCharId > 0 ? `<dt>专武归属</dt><dd>${esc(App.people.get(item.PrivateUniqueCharId)?.name ?? `#${item.PrivateUniqueCharId}`)}</dd>` : ''}
      </dl>
      <h3>判定理由</h3>
      ${row.keep.length ? row.keep.map(k => `<div class="reason"><span class="tag">${esc(KEEP[k.kind] ?? k.kind)}</span><span>${esc(k.text)}</span></div>`).join('') : '<div class="reason muted">没有任何配装需要它（主 C、魔兽双抗、末日之书支援都已用别的装备填满）</div>'}
      ${fit ? `<h3>最适合：${esc(fit.name ?? '—')}</h3>
        <div class="reason"><span class="muted" style="width:60px">期望</span>${h.want(fit.want, item)}</div>
        <div class="reason"><span class="muted" style="width:60px">来源</span><span>${h.source(fit.want)} <small>${esc(fit.want.source)}</small></span></div>
        <div class="reason"><span class="muted" style="width:60px">对上</span><span>${fit.any ? '不挑词条，有啥带啥' : `${fit.good} / 3 条${fit.want.primary && fit.core !== fit.good ? `（毕业配比 ${fit.core} 条）` : ''}${fit.perfect ? ' · <b style="color:var(--good)">完美适配</b>' : ''}`}</span></div>
        ${gradPanel(fit)}` : ''}
      ${wash ? `<h3>洗词条${wash.go ? '' : '（超出本期水晶预算）'}</h3>
        <div class="reason"><span>${esc(wash.plan)}：保留 ${wash.keepIds.map(optName).join('、') || '无'}，目标 ${wash.target.want.ids.map(optName).join(' / ')}</span></div>
        <div class="reason muted">期望约 ${big(wash.expected)} 精炼水晶 + ${big(wash.gold)} 金币（马尔可夫期望，实机概率表）</div>` : ''}
      ${dismantle ? `<h3>分解</h3><div class="reason"><span><b>${esc(dismantle.action)}</b> <small>档位：${esc(App.analysis.tier.why)}</small></span></div>` : ''}
      <h3>本地锁</h3>
      ${lock ? `<div class="reason">已锁给 <b>${esc(lock.name)}</b> <small>${esc(lock.reason)} · ${when(lock.at)}</small></div>
        <button class="btn" data-act="unlock" data-instance="${esc(instance)}">解除本地锁</button>`
        : `<div class="toolbar"><select id="lockWho">${people.map(p => `<option value="${p.uid}" ${p.uid === lockTo ? 'selected' : ''}>${esc(p.name)}</option>`).join('')}</select>
           <button class="btn primary" data-act="lock-pick" data-instance="${esc(instance)}">锁给这个角色</button></div>
           <small>锁定后配装不会把它分给别人，也不再建议洗或分解；第 3 批起 F10 助手会在游戏里拦截对它的洗词条 / 分解。</small>`}
      </details>`;
    drawer.classList.add('open');
  };
  App.openInGame = async instance => {
    try {
      const r = await fetch('/api/open-item', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ instance }) }).then(res => res.json());
      App.toast(r.ok ? '已请求游戏打开这件装备（助手约 3 秒内弹出，游戏窗口会切到前面）' : `没打开：${r.error}`);
    } catch (error) { App.toast(`请求失败：${error.message}`); }
  };
  App.closeDrawer = () => $('#drawer').classList.remove('open');

  // 抽屉顶部结论：左边现在的 4 个属性（3 副词条 + 专属），箭头，右边目标的 4 个属性；精炼和下一步写在底下
  function verdictCard(item, fit, wash, dismantle) {
    const subs = item.sub ?? [];
    const any = Boolean(fit?.any);
    const score = G.refineScore(item.rank) ?? 0;
    const target = fit?.want?.refineTarget;
    // 副词条按格一一对应：留着的（绿）目标还是它自己；要洗掉的（红）对应一个要洗出的（橙虚线）。
    // 要洗出的：洗词条时 = wash.needIds；否则 = 角色想要、现在还没有的词条，按顺序分给要洗掉的格。
    const want = fit?.want?.ids ?? [];
    const goalSubs = fit?.want?.goalSubs?.length ? fit.want.goalSubs : want;
    const keptIds = wash ? wash.keepIds : want;
    // 要洗出的：目标多重集（毕业面板 3 条，可重复）里减去现在已经对的那几条
    const pool = wash ? [...wash.needIds] : (() => {
      const rest = [...goalSubs];
      for (const o of subs) if (want.includes(o.Id)) { const k = rest.indexOf(o.Id); if (k >= 0) rest.splice(k, 1); }
      return rest;
    })();
    const nextGoal = () => {
      const id = pool.shift();
      return id != null ? { text: optName(id), cls: 'need' } : { text: '任意副词条', cls: 'any' };
    };
    // arrow：这一格要变（洗掉、洗成别的）才画箭头；保留的、不挑的不画
    const sub = [0, 1, 2].map(i => {
      const o = subs[i];
      if (!o) return { cur: { text: '空', cls: 'any' }, goal: nextGoal(), arrow: true };
      if (any) return { cur: { text: optValue(o), cls: '' }, goal: { text: optName(o.Id), cls: '' }, arrow: false };
      if (keptIds.includes(o.Id)) return { cur: { text: optValue(o), cls: 'good' }, goal: { text: optName(o.Id), cls: 'good' }, arrow: false };
      return { cur: { text: optValue(o), cls: 'bad' }, goal: nextGoal(), arrow: true };
    });
    // 专属词条：数据里没有它的目标，暂按「角色想要的词条里有没有它」判断；不在里面就记为待定
    const ex = item.exclusive;
    const exOk = Boolean(ex) && (any || (fit?.want?.ids ?? []).includes(ex.Id));
    const curEx = { text: ex ? `专属 ${optValue(ex)}` : '专属 无', cls: ex ? (exOk ? 'good' : 'bad') : 'any' };
    const goalEx = ex
      ? exOk ? { text: `专属 ${optValue(ex)}`, cls: 'good' } : { text: '专属 待定', cls: 'any', title: '专属词条的目标没有数据来源，暂未判断' }
      : { text: '专属 无', cls: 'any' };
    let next;
    if (!fit) next = dismantle ? `分解（${esc(dismantle.action)}）` : '没有配装需要它，可留可分解';
    else if (wash) next = `${wash.go ? '' : '超出本期水晶预算，先缓一缓；'}${esc(wash.plan)}，期望约 ${big(wash.expected)} 精炼水晶 + ${big(wash.gold)} 金币`;
    else if (target && score < target) next = `精炼到 ${target} 分（还差 ${target - score} 分）`;
    else if (fit.perfect) next = exOk || !ex ? '已达标，不用动' : '副词条已达标，专属词条不符（目标未定，本期不排洗）';
    else next = '副词条和目标不符，但本期洗词条清单没排到它';
    // 每行：现在 | 箭头（要变才画） | 目标；专属放第一行
    const rows = [{ cur: curEx, goal: goalEx, arrow: Boolean(ex) && !exOk }, ...sub];
    const rowHtml = r => `<div class="vrow"><span class="vchip ${r.cur.cls}">${esc(r.cur.text)}</span><span class="varr">${r.arrow ? '→' : ''}</span><span class="vchip ${r.goal.cls}"${r.goal.title ? ` title="${esc(r.goal.title)}"` : ''}>${esc(r.goal.text)}</span></div>`;
    return `<div class="verdict">
      <div class="vrows">
        <div class="vrow vhead"><span class="vhd">现在</span><span></span><span class="vhd">目标</span></div>
        ${rows.map(rowHtml).join('')}
      </div>
      <div class="vlegend"><span class="g">绿＝保留</span> · <span class="b">红＝要洗掉</span> · <span class="n">→＝洗成</span></div>
      <div class="vfoot"><span class="muted">精炼 ${score || '—'}${target ? ` → ${target}` : ''} 分</span><b>${next}</b></div>
    </div>`;
  }

  // 精炼：有毕业面板时以它的精炼档（如 ABS = 19 分）为目标，否则沿用 18 分及格线
  function refineNote(item, want) {
    const score = G.refineScore(item.rank);
    const target = want?.refineTarget;
    if (target) return `（${score ?? '—'} 分 · 毕业面板 ${esc(want.abcs)} = ${target} 分${(score ?? 0) >= target ? '，已达标' : `，还差 ${target - (score ?? 0)} 分`}）`;
    return `（${score ?? '—'} 分${(score ?? 0) < 18 ? '，差的顺手精炼到 18 分即可' : ''}）`;
  }

  // 毕业面板：这个角色这个部位 wiki 推荐的装备、副词条、配比与说明，以及整套面板数值（含珍藏集等，仅供参考）
  function gradPanel(fit) {
    const want = fit.want;
    if (want.ref !== 'grad') return '';
    const role = App.people.get(fit.uid)?.panel;
    const p = want.panelItem;
    const panel = role?.grad?.panel ?? {};
    const shown = Object.entries(panel).filter(([k, v]) => v && !/属性抵抗/.test(k)).map(([k, v]) => `${esc(k)} ${fmt(v)}`).join(' · ');
    return `<div class="reason"><span class="muted" style="width:60px">毕业</span><span>${p ? `<b>${esc(p.name)}</b> <small>${esc(p.type)}</small> · ${p.subs.map(id => esc(optName(id))).join(' / ')}${p.main2 ? ` · 第二主词条 ${esc(p.main2)}` : ''} · 精炼 ${esc(want.abcs)}` : '—'}</span></div>
      ${want.ratioText ? `<div class="reason"><span class="muted" style="width:60px">配比</span><span>${esc(want.ratioText)}</span></div>` : ''}
      ${want.tips ? `<div class="reason"><span class="muted" style="width:60px">说明</span><small>${esc(want.tips)}</small></div>` : ''}
      ${shown ? `<div class="reason"><span class="muted" style="width:60px">面板</span><small>${shown}（wiki 满配，含珍藏集与服装绑定）</small></div>` : ''}`;
  }

  // ---------- 代码更新检测 ----------
  // exe 窗口一直开着时改了页面脚本，旧页面不会自己换成新代码；拿旧代码算出的计划同步给 F10 会盖掉新计划
  // （2026-12-01：精炼封顶 18 分之后，旧窗口点「重新同步」又把 19 分的计划推了回去）。
  // 启动时记下本页脚本的内容摘要，之后每 30 秒、每次同步前再对一遍；变了就在状态栏提示刷新，并拒绝同步
  const codeUrls = () => [...document.scripts].map(s => s.getAttribute('src')).filter(src => src && /^\/(bd2-[\w-]+|ui\/[\w-]+)\.js$/.test(src));
  const digest = text => { let h = 2166136261; for (let i = 0; i < text.length; i++) h = Math.imul(h ^ text.charCodeAt(i), 16777619); return `${(h >>> 0).toString(36)}:${text.length}`; };
  let loadedStamp = null;
  App.codeStale = false;
  App.checkCode = async () => {
    try {
      const parts = await Promise.all(codeUrls().map(url => fetch(url, { cache: 'no-store' }).then(r => r.ok ? r.text() : null).then(t => t == null ? null : `${url}=${digest(t)}`).catch(() => null)));
      if (parts.includes(null)) return App.codeStale; // 读不到就不下结论
      const stamp = parts.join('|');
      if (loadedStamp == null) loadedStamp = stamp;
      else if (stamp !== loadedStamp && !App.codeStale) { App.codeStale = true; renderStatus(App.status); }
    } catch { }
    return App.codeStale;
  };
  // 同步前调用：代码已更新就提示刷新并返回 true（调用方不再同步）
  App.staleBlock = async what => {
    if (!(await App.checkCode())) return false;
    App.toast(`终端代码已更新，这个窗口还是旧代码算的结果：先按 F5 刷新页面，再${what}`);
    return true;
  };

  // ---------- 自动更新：立即重启并更新（状态栏按钮、设置页共用；接口在 tools/app/Updater.cs） ----------
  App.applyUpdate = async () => {
    const version = App.status?.update?.staged;
    if (!confirm(`重启并更新到 ${version || '新版本'}？\n\n终端会关闭，几秒后装好自动重新打开；快照、设置和计划不受影响。新版带来的游戏内助手插件也会换进游戏（游戏开着就等关掉再换）。`)) return;
    let r = null;
    try { r = await fetch('/api/update', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ action: 'apply' }) }).then(x => x.json()); } catch { }
    App.toast(r?.ok ? '正在更新：终端马上关闭，装好后自动重新打开' : (r?.error || '本地服务没有响应'));
  };

  // ---------- 状态栏 ----------
  let seq = 0, lastSnapAt = null, warnUnseen = 0;
  const events = [];

  // ---------- 手动快照（终端 0.6.1）：本地服务在快照目录放 request.snapshot，采集器 3 秒内看到就采一份（不管状态变没变），采完删掉 ----
  // 快照到了：poll 照常重新分析，这里再把精炼 / 分解清单同步给 F10 助手（不管以前同步过没有）；90 秒没到就放弃并提示
  let snapAsk = null; // { at: 发请求的时刻, before: 当时的快照时间 }
  const SNAP_WAIT = 90e3;
  // opts.quiet：调用方自己提示（抽卡页「重新读取」）；返回 true = 请求已发出（或已经在等）
  App.requestSnapshot = async (opts = {}) => {
    const say = text => { if (!opts.quiet) App.toast(text); return text; };
    if (snapAsk) { say('已经在等快照了，一般 10 秒左右'); return true; }
    const s = App.status;
    const fail = text => { App.toast(text); return false; };
    if (!s) return fail('本地服务没有响应：请从「格鲁菲终端.exe」打开');
    if (!s.game?.running) return fail('游戏没在运行：快照和招募记录都由游戏里的助手生成，先启动游戏、进到大厅再点');
    if (s.plugin?.state !== 'on' || (s.plugin.name ?? '').includes('未适配')) return fail('游戏内助手还没连上（或没适配当前客户端），等状态栏显示「助手已连接」再点');
    try {
      const reply = await fetch('/api/snapshot-request', { method: 'POST' }).then(r => r.json());
      if (!reply.ok) throw new Error(reply.error || '本地服务拒收');
    } catch (error) { return fail(`手动快照请求失败：${error.message}（格鲁菲终端要 0.6.1 以上：关掉重开一次）`); }
    snapAsk = { at: Date.now(), before: App.snapshot?.capturedAt ?? null };
    say('已让游戏里的采集器马上出快照（约 10 秒），到了自动重新分析并同步精炼 / 分解清单；助手 0.6.10 起顺带同步抽卡记录');
    renderStatus(App.status);
    return true;
  };
  async function finishSnapshot() {
    if (!snapAsk) return;
    const fresh = App.snapshot?.capturedAt && App.snapshot.capturedAt !== snapAsk.before;
    if (!fresh) {
      if (Date.now() - snapAsk.at > SNAP_WAIT) { snapAsk = null; App.toast('90 秒还没等到新快照：确认游戏在大厅、没卡在加载，再点一次；还不行看 BepInEx/LogOutput.log'); }
      return;
    }
    snapAsk = null;
    const synced = App.analysis ? await App.pushGearOps({ quiet: true }) : false;
    App.dirty.add('grow'); App.dirty.add('daily'); App.dirty.add('home');
    App.keepScroll = true; App.render(); App.renderNav();
    App.toast(`手动快照已到（${hhmm(App.snapshot.capturedAt)}），已重新分析${synced ? '，精炼 / 分解清单也同步给了 F10 助手' : '；精炼 / 分解清单没同步（看上一条提示）'}`);
  }
  // ---------- 启动 / 停止游戏按钮（状态栏和总览共用）：没运行 → ▶ 启动游戏；已交给启动器 → ⏳ 启动中…（最多等 5 分钟，启动器要先检查更新）；游戏在跑 → ■ 停止游戏 ----------
  const LAUNCH_WAIT = 300e3;
  let launchAt = 0; // 启动请求成功的时刻；游戏进程出现后清零
  App.launchPending = () => !!launchAt && Date.now() - launchAt < LAUNCH_WAIT;
  App.gameButton = cls => {
    if (App.status?.game?.running) return `<button class="btn sm danger ${cls}" data-act="stop-game" title="关闭 BD2（先弹确认）：发的是窗口关闭请求，和点游戏的 × 一样，不会强杀；游戏里没保存的进度可能丢">■ 停止游戏</button>`;
    if (App.launchPending()) return `<button class="btn sm ${cls}" disabled title="已交给官方启动器（它会先检查更新），游戏窗口出现后这里会变成「停止游戏」">⏳ 启动中…</button>`;
    return `<button class="btn sm primary ${cls}" data-act="launch-game" title="通过 BD2 官方启动器启动游戏（启动器会先检查更新）">▶ 启动游戏</button>`;
  };
  // 顶条五个固定区（docs/planner/ui-structure.md §2.2）：页名 | 四个固定状态（服务 / 游戏 / F10 助手 / 快照，永远四格、顺序不变）| 临时提示 | 游戏按钮 | 工具
  // 页名的子页由页面自己报（App.setCrumb），切页时清空
  App.crumbSub = '';
  App.setCrumb = sub => { if (App.crumbSub === (sub || '')) return; App.crumbSub = sub || ''; const el = $('#status .crumb'); if (el) el.innerHTML = crumbHtml(); };
  function crumbHtml() {
    const label = document.querySelector(`#nav a[data-view="${App.view}"] .lbl`)?.textContent ?? '';
    return App.crumbSub ? `${esc(label)} / <b>${esc(App.crumbSub)}</b>` : `<b>${esc(label)}</b>`;
  }
  function renderStatus(s) {
    const notes = [];
    const st = (cls, key, text, title = '') => `<span class="st ${cls}" title="${esc(title)}"><i></i><span class="k">${key}</span><span>${text}</span></span>`;
    const note = (cls, text, title = '') => `<span class="st ${cls}" title="${esc(title)}"><i></i><span>${text}</span></span>`;
    // ① 本地服务
    const slotServer = s ? st('ok', '本地服务', '正常', esc(s.version ?? '')) : st('bad', '本地服务', '没有响应', '请从「格鲁菲终端.exe」打开；直接开网页时按钮都转不到游戏');
    // ② 游戏 ③ F10 助手
    const game = s?.game?.running, plugin = s?.plugin?.state;
    // 助手 0.4.3 起：客户端版本没适配时插件只写「未适配」心跳、什么功能都不挂（tools/VersionGuard.cs）
    const blocked = plugin === 'on' && (s?.plugin?.name ?? '').includes('未适配');
    const slotGame = st(game ? 'ok' : '', '游戏', game ? '运行中' : '未运行');
    const slotPlugin = !game ? st('', 'F10 助手', '等游戏')
      : blocked ? st('bad', 'F10 助手', '未适配，已停用', '游戏客户端已更新：F7 / F10 / F11 与快照采集都不运行，游戏本身照常；适配新版后重新安装插件即可')
      : plugin === 'on' ? st('ok', 'F10 助手', '已连接', esc(s.plugin.name)) : plugin === 'waiting' ? st('warn', 'F10 助手', '加载中…') : st('bad', 'F10 助手', '未连接', '游戏已运行 90 秒仍没有插件心跳：插件没加载或版本不符');
    // ④ 快照：点了 = 手动快照，让游戏里的采集器马上出一份，到了自动重算并同步分解 / 精炼清单（App.requestSnapshot）
    const snapTip = '点击：马上让游戏里的采集器出一份快照，到了自动重新分析，并把精炼 / 分解清单同步给 F10 助手；助手 0.6.10 起顺带同步抽卡记录。平时切到终端窗口时也会自动刷新（游戏里状态有变才重采；助手 0.6.12 起不再每分钟自动采，免得游戏卡顿）';
    const slotSnap = !s ? st('', '快照', '—')
      : snapAsk ? `<span class="st snap warn" title="等游戏里的采集器出快照（一般 10 秒左右）"><i></i><span class="k">快照</span><span>正在出…（${Math.round((Date.now() - snapAsk.at) / 1000)} 秒）</span></span>`
      : `<span class="st snap ${s.snapshot?.at ? (s.snapshot.stale ? 'warn' : 'ok') : 'warn'}" data-act="snap-now" title="${esc(snapTip)}"><i></i><span class="k">快照</span><span>${s.snapshot?.at ? `${hhmm(s.snapshot.at)}（${ago(s.snapshot.at)}）` : '还没有'}</span></span>`;
    // 临时提示：有事才出现
    if (s) {
      const sync = s.guideSync;
      if (sync?.state === 'running') notes.push(note('warn', `正在同步攻略库${sync.step ? `：${esc(sync.step)}` : '…'}`));
      else if (sync?.state === 'error') notes.push(`<span class="st bad" data-act="show-sync-error" title="${esc(`点击查看完整报错：${sync.error || ''}`)}"><i></i><span>攻略库同步失败</span></span>`);
      else if (!s.guides?.syncedAt) notes.push(note('warn', '攻略库未同步'));
      else if (Date.now() - time(s.guides.syncedAt) > 3 * 86400e3) notes.push(note('warn', `攻略库 ${ago(s.guides.syncedAt)}同步`, `共 ${s.guides.count} 篇；打开规划器时自动增量同步`));
      if (s.artError) notes.push(`<span class="st bad" data-act="show-art-error" title="${esc(`点击查看完整报错：${s.artError.message || ''}`)}"><i></i><span>立绘刷新失败</span></span>`);
      if (s.plan?.createdAt && !s.plan.loaded) notes.push(note('', `计划 ${hhmm(s.plan.createdAt)} 待助手载入`, s.plan.summary || ''));
      if (s.assistant?.error) notes.push(note('bad', `助手：${esc(s.assistant.error)}`));
    }
    // 自动更新（tools/app/Updater.cs）：下载好了给「重启更新」按钮；下载中显示进度；只提示模式下有新版本点了去设置页
    const up = s?.update;
    if (up && !up.dev) {
      if (up.staged) notes.push(`<button class="btn sm primary" data-act="update-apply" title="新版本已下载好、哈希核对一致。点了终端会关闭，几秒后装好自动重新打开；新版带来的游戏内助手插件也会换进游戏（游戏开着就等关掉再换）">新版本 ${esc(up.staged)} · 重启更新</button>`);
      else if (up.state === 'downloading') notes.push(note('warn', `正在下载新版本 ${esc(up.latest)}${up.total > 0 ? ` ${Math.round(up.done / up.total * 100)}%` : '…'}`));
      else if (up.state === 'available') notes.push(`<span class="st warn" data-act="goto" data-target="settings" title="到「设置 → 自动更新」下载、安装"><i></i><span>有新版本 ${esc(up.latest)}</span></span>`);
    }
    // 游戏内助手（Updater.cs EnsureAssistant）：等游戏关掉再装 / 这次运行里刚装好（游戏里助手连上后不再显示）/ 缺了没装 / 装失败
    const as = up?.assistant;
    // 游戏开着时快照目录改到了本终端（Updater.cs SnapshotDirTick）：这一局游戏还在往原来的目录写，重开游戏才连得上
    if (up?.dirRestart) notes.push(`<span class="st warn" data-act="goto" data-target="settings" title="${esc(up.dirRestart)}"><i></i><span>快照目录已改，重启游戏后生效</span></span>`);
    if (up?.pluginPending) notes.push(note('warn', '助手等游戏关掉后安装', up.pluginPending));
    else if (as?.fresh && s?.plugin?.state !== 'on') notes.push(`<span class="st ok" data-act="goto" data-target="settings" title="${esc(as.message)}"><i></i><span>${esc(as.title || '已自动安装游戏内助手')}</span></span>`);
    else if (as && ['missing', 'error', 'bep6', 'noPackage', 'noGame'].includes(as.code)) notes.push(`<span class="st ${as.code === 'missing' || as.code === 'noGame' ? 'warn' : 'bad'}" data-act="goto" data-target="settings" title="${esc(as.message)}"><i></i><span>${as.code === 'missing' ? '游戏里没装助手（已关自动安装）' : as.code === 'noGame' ? '没找到游戏目录，助手还没装' : '游戏内助手没装上'}</span></span>`);
    if (App.codeStale) notes.push(`<button class="btn sm primary" data-act="reload" title="页面脚本在这个窗口打开后改过；旧代码算出的结果不准，也不能同步给 F10">代码已更新 · 点此刷新</button>`);
    // 问题反馈正在记录：放提示区最前面，点了回到问题反馈页（ui/view-feedback.js）
    const rec = s?.feedback?.recording ? s.feedback : null;
    if (rec) notes.unshift(`<span class="st bad rec" data-act="goto" data-target="feedback" title="正在为问题反馈记录日志：把出问题的操作做完后，点这里回到「问题反馈」页结束并打包"><i></i><span>● 正在记录问题${App.feedbackElapsed ? ` ${App.feedbackElapsed(rec.startedAt)}` : ''}</span></span>`);
    $('#status').innerHTML = `<div class="crumb">${crumbHtml()}</div>
      <div class="slots">${slotServer}${slotGame}${slotPlugin}${slotSnap}</div>
      <div class="notices">${notes.join('')}</div>
      <div class="launch-slot">${s ? App.gameButton('launch') : ''}</div>
      <div class="tools"><button class="link" data-act="goto" data-target="feedback" title="遇到问题：录一遍、打包日志，一键打开预填好的 GitHub 反馈页">反馈问题</button>
      <button class="link" data-act="log">日志${warnUnseen ? `<span class="badge">${warnUnseen}</span>` : ''}</button>
      <button class="link" data-act="open" data-target="account">数据目录</button></div>`;
    const foot = $('#nav .foot');
    if (foot) foot.innerHTML = `格鲁菲终端 ${s?.version ? esc(s.version) : '（网页预览）'}<br>${App.snapshot ? `快照 ${esc(App.snapshot.generator ?? '')} · ${when(App.snapshot.capturedAt)}` : '还没有快照'}`;
  }

  // ---------- 导航角标：每页待处理的数量 ----------
  App.renderNav = () => {
    const a = App.analysis;
    const set = (view, n, cls = '') => {
      const el = document.querySelector(`#nav a[data-view="${view}"] .nb`);
      if (!el) return;
      el.textContent = n ? String(n) : '';
      el.className = `nb ${n ? cls : ''}`;
    };
    if (!a) return;
    let grow = 0;
    try { const p = App.gearOps(); grow = (p?.counts?.useful ?? 0) + (p?.counts?.dismantle ?? 0); } catch { }
    set('grow', grow + a.counts.lockSuggest, 'warn');
    set('doom', a.doom?.short ?? 0, 'warn');
    set('gear', a.counts.mismatch, 'bad');
    let missing = 0;
    try { const c = App.collection?.(); missing = c?.available ? c.cats.filter(cat => ['equipment', 'item', 'cooking'].includes(cat.key)).reduce((n, cat) => n + cat.missing.length, 0) : 0; } catch { }
    set('collection', missing, '');
  };
  function renderLog() {
    $('#log').innerHTML = events.length ? events.slice().reverse().map(e => `<div class="row ${/^⚠/.test(e.text) ? 'warn' : ''}"><time>${esc(e.t)}</time><span>${esc(e.text)}</span></div>`).join('') : '<div class="row muted">暂无事件</div>';
  }
  // 同一时间只跑一次；跑到一半又被叫（定时器、终端的快照通知），跑完再补一次
  let polling = null, pollAgain = false;
  function poll() {
    if (polling) { pollAgain = true; return polling; }
    polling = pollOnce().finally(() => { polling = null; if (pollAgain) { pollAgain = false; poll(); } });
    return polling;
  }
  // 终端收到新快照时直接调用（tools/app/BD2App.cs NudgePage）：窗口最小化时上面的 3 秒定时器会被降速
  globalThis.BD2Nudge = () => { poll(); };
  async function pollOnce() {
    let s = null;
    try { s = await fetch(`/api/app-status?after=${seq}`).then(r => r.json()); } catch { }
    if (s) {
      if (s.seq < seq) seq = 0;
      for (const e of s.events ?? []) { events.push(e); if (/^⚠/.test(e.text)) warnUnseen++; }
      if (events.length > 200) events.splice(0, events.length - 200);
      seq = s.seq;
      // 快照时间变了就重新载入；页面还没有快照时（新装好、第一次进游戏），第一份快照出来也要载入，不用按 F5
      if (s.snapshot?.at && s.snapshot.at !== lastSnapAt && (lastSnapAt || !App.snapshot)) {
        const first = !App.snapshot;
        await refreshSnapshot();
        if (App.snapshot) App.toast(first ? '账号快照已载入' : '账号快照已更新，已重新分析');
      }
      if (s.snapshot?.at) lastSnapAt = s.snapshot.at;
      try { await finishSnapshot(); } catch { snapAsk = null; }
      try { await App.autoSyncGearOps(); } catch { }
      if ($('#log').classList.contains('open')) renderLog();
    }
    if (s?.game?.running) launchAt = 0; // 游戏出现了，「启动中」结束
    App.status = s;
    renderStatus(s);
    if (s?.guideSync?.state === 'error') popScriptError('攻略库同步失败', s.guideSync, s.guideSync.finishedAt || s.guideSync.startedAt);
    popScriptError('立绘刷新失败', s?.artError, s?.artError?.at);
    // 总览页的「助手连接」步骤和计划状态跟着服务状态变
    const key = JSON.stringify([s?.version, s?.game?.running, s?.plugin?.state, s?.snapshot?.at, s?.snapshot?.stale, s?.plan?.createdAt, s?.plan?.loaded, s?.guideSync?.state, App.launchPending()]);
    if (key !== App.statusKey) {
      App.statusKey = key;
      App.dirty.add('home');
      if (App.view === 'home' && App.analysis) { App.keepScroll = true; App.render(); }
    }
    // F10 助手「仍要继续（解除本地锁）」会改 gear-locks.json：这里跟着刷新
    if (s && App.locks) {
      try {
        const locks = await fetch('/api/locks').then(r => r.json());
        if (locks && JSON.stringify(Object.keys(locks).sort()) !== JSON.stringify(Object.keys(App.locks).sort())) { App.locks = locks; App.reanalyze?.(); }
      } catch { }
    }
  }

  // ---------- 路由 ----------
  App.register = (name, view) => {
    if (name === 'trade' && !TRADE_ENABLED) return;
    App.views[name] = view;
  };
  App.invalidate = () => {
    for (const name of Object.keys(App.views)) App.dirty.add(name);
    App.render();
    clearTimeout(App.navTimer);
    App.navTimer = setTimeout(() => { App.renderNav(); renderStatus(App.status); }, 0);
  };
  App.render = () => {
    const name = App.view;
    const view = App.views[name];
    if (!view) return;
    const el = $(`#view-${name}`);
    if (!App.dirty.has(name) && el.dataset.param === App.param) return;
    App.dirty.delete(name);
    el.dataset.param = App.param;
    if (App.error && view.needsData !== false) { el.innerHTML = `<div class="empty-state">${esc(App.error)}</div>`; return; }
    if (!App.analysis && view.needsData !== false) { el.innerHTML = '<div class="loading">正在读取账号快照与攻略库…</div>'; return; }
    const scroll = $('#main').scrollTop;
    view.render(el, App.param);
    if (App.keepScroll) $('#main').scrollTop = scroll; else $('#main').scrollTop = 0;
    App.keepScroll = false;
  };
  // 旧版链接（v5 装备页的子标签、配队页的末日之书、已删除的旧版配队页）跳到新位置
  const MOVED = {
    'gear/queue': 'grow', 'gear/doom': 'doom', 'gear/doom-craft': 'gear/craft', 'doom/craft': 'gear/craft', 'axes/doom': 'doom/lineup',
    legacy: 'axes',
  };
  function route() {
    const hash = location.hash.slice(1) || 'home';
    const moved = MOVED[hash] ?? MOVED[hash.split('/')[0]];
    if (moved) { location.replace(`#${moved}`); return; }
    const [name, param = ''] = hash.split('/');
    const view = App.views[name] && (name !== 'trade' || TRADE_ENABLED) ? name : 'home';
    if (App.view !== view) App.dirty.add(view);
    App.view = view;
    App.param = decodeURIComponent(param);
    for (const el of document.querySelectorAll('#main > .view')) el.hidden = el.id !== `view-${view}`;
    for (const a of document.querySelectorAll('#nav a[data-view]')) a.classList.toggle('on', a.dataset.view === view);
    App.crumbSub = ''; const crumb = $('#status .crumb'); if (crumb) crumb.innerHTML = crumbHtml();
    App.closeDrawer();
    App.render();
  }

  // ---------- 卡片收起 / 展开（12-09）：各页面里带标题行的卡片（.card > header）点标题切换，收起时只留标题行；
  // 不在卡片里的分段标题（.section-title）同样能点：收起它下面紧跟的内容，碰到下一个分段标题或本来就能折叠的 details.more-list 为止 ----------
  // 状态存在页面设置 App.store.cardFold（{ '页面:卡片': true 收起 / false 展开 }，存进 captures/app-state.json），只记点过的；
  // 卡片键 = data-fold，没有就用标题文字（去掉空白、标点和 .tag 等标签；数字保留，「第 1 队」「第 2 队」各记各的）。
  // 页面重画后由 MutationObserver 按存下的状态补上 class（在浏览器画出来之前，不闪）；页面自己先画好 folded 的（日常页）也照样认。
  // 标题行里的链接、按钮、输入框等照常点，不触发收起。抽屉（#drawer）里的卡片不在页面里，不收起
  const FOLD_SKIP = 'a, button, input, select, textarea, label, summary, [data-act], [data-item], .seg';
  App.foldKey = el => {
    if (el.dataset.fold) return el.dataset.fold;
    const h = el.querySelector(':scope > header h2, :scope > header h3, :scope > h2')?.cloneNode(true);
    if (!h) return '';
    h.querySelectorAll('.tag, .count, .badge').forEach(x => x.remove());
    const text = h.textContent.replace(/[\s.,:：·/（）()%+-]+/g, '').slice(0, 40);
    return text && el.classList.contains('section-title') ? `sec:${text}` : text;
  };
  App.isFolded = (view, key, def = false) => {
    const map = App.store?.cardFold, k = `${view}:${key}`;
    return map && typeof map === 'object' && k in map ? map[k] === true : def;
  };
  const foldTarget = card => {
    const view = card.closest('#main > .view')?.id.replace(/^view-/, '');
    const key = view ? App.foldKey(card) : '';
    return view && key ? { view, key } : null;
  };
  // 分段标题管的内容：后面的兄弟元素，到下一个分段标题或 details.more-list 为止
  const sectionBody = title => {
    const list = [];
    for (let el = title.nextElementSibling; el && !el.matches('.section-title, details.more-list'); el = el.nextElementSibling) list.push(el);
    return list;
  };
  function applyFolds() {
    for (const card of document.querySelectorAll('#main > .view .card')) {
      if (!card.querySelector(':scope > header')) continue;
      const t = foldTarget(card);
      if (!t) continue;
      card.classList.add('fold-card');
      card.classList.toggle('folded', App.isFolded(t.view, t.key, card.dataset.foldDefault === '1'));
    }
    for (const title of document.querySelectorAll('#main > .view .section-title')) {
      const body = sectionBody(title), t = body.length ? foldTarget(title) : null;
      title.classList.toggle('fold-title', !!t);
      const folded = !!t && App.isFolded(t.view, t.key);
      title.classList.toggle('folded', folded);
      body.forEach(el => el.classList.toggle('fold-hidden', folded));
    }
  }
  App.toggleFold = el => {
    const t = foldTarget(el);
    if (!t) return;
    const next = !el.classList.contains('folded');
    App.store.cardFold = { ...(App.store.cardFold ?? {}), [`${t.view}:${t.key}`]: next };
    applyFolds();
    App.saveStore();
  };
  new MutationObserver(applyFolds).observe($('#main'), { childList: true, subtree: true });

  // ---------- 全局点击 ----------
  document.addEventListener('click', event => {
    const foldHead = event.target.closest('#main > .view .card > header, #main > .view .section-title.fold-title');
    if (foldHead) {
      const skip = event.target.closest(FOLD_SKIP);
      if (!skip || !foldHead.contains(skip)) { App.toggleFold(foldHead.matches('header') ? foldHead.parentElement : foldHead); return; }
    }
    const item = event.target.closest('[data-item]');
    const act = event.target.closest('[data-act]');
    if (act) {
      const { act: name, instance, target } = act.dataset;
      if (name === 'close-drawer') return App.closeDrawer();
      if (name === 'reload') return location.reload();
      if (name === 'goto') { location.hash = `#${target}`; return; }
      if (name === 'open-in-game') return App.openInGame(instance);
      if (name === 'snap-now') return App.requestSnapshot();
      if (name === 'close-script-error') {   // 「关闭」只关这一张卡；点卡片外的暗处全部关掉
        const box = document.getElementById('script-error');
        if (act.tagName === 'BUTTON') { act.closest('.se-card')?.remove(); if (box && !box.querySelector('.se-card')) box.remove(); }
        else if (event.target === act) box?.remove();
        return;
      }
      if (name === 'show-sync-error') return App.showScriptError('攻略库同步失败', App.status?.guideSync);
      if (name === 'show-art-error') return App.showScriptError('立绘刷新失败', App.status?.artError);
      if (name === 'update-apply') return App.applyUpdate();
      if (name === 'unlock') { App.unlock(instance); return App.openItem(instance); }
      if (name === 'lock-pick') { App.lock(instance, Number($('#lockWho').value)); return App.openItem(instance); }
      if (name === 'lock') { event.stopPropagation(); App.keepScroll = true; return App.lock(instance, Number(act.dataset.uid), act.dataset.reason || '完美适配'); }
      if (name === 'log') { const log = $('#log'); log.classList.toggle('open'); warnUnseen = 0; renderLog(); renderStatus(App.status); return; }
      if (name === 'launch-game') {
        act.disabled = true;
        return fetch('/api/launch-game', { method: 'POST' }).then(r => r.json()).then(r => {
          if (!r.ok) return App.toast(r.error);
          launchAt = Date.now(); renderStatus(App.status);
          App.dirty.add('home'); App.keepScroll = true; App.render();
          App.toast('正在通过官方启动器启动 BD2，检查完更新就会进游戏');
        }).catch(() => App.toast('本地服务没有响应')).finally(() => { act.disabled = false; });
      }
      if (name === 'stop-game') {
        if (!confirm('关闭 BD2？\n\n会像点游戏的 × 一样请求关闭，游戏里没保存的进度可能丢失。确定吗？')) return;
        act.disabled = true;
        return fetch('/api/stop-game', { method: 'POST' }).then(r => r.json()).then(r => {
          if (!r.ok) return App.toast(r.error);
          launchAt = 0; renderStatus(App.status);
          App.toast('已请求关闭 BD2，游戏窗口关掉后这里会变回「▶ 启动游戏」');
        }).catch(() => App.toast('本地服务没有响应')).finally(() => { act.disabled = false; });
      }
      if (name === 'open') {
        return fetch(`/api/open?target=${encodeURIComponent(target)}`, { method: 'POST' }).then(r => r.json()).then(r => { if (!r.ok) App.toast(r.error); }).catch(() => { });
      }
      const view = App.views[App.view];
      if (view?.action) return view.action(name, act, event);
    }
    if (item) return App.openItem(item.dataset.item);
    if (!event.target.closest('#log') && !event.target.closest('[data-act="log"]')) $('#log').classList.remove('open');
    if (!event.target.closest('#drawer') && $('#drawer').classList.contains('open') && !event.target.closest('[data-item]')) App.closeDrawer();
  });
  document.addEventListener('keydown', event => { if (event.key === 'Escape') { App.closeDrawer(); $('#log').classList.remove('open'); } });

  // ---- 文件变动订阅（页面自动刷新） ----
  // 宿主 GET /api/files → { ok, files: { "trade-data.json": 修改时间毫秒, … } }（captures/account 顶层 .json / .log；
  // tools/app/LocalServer.cs 与开发用 tools/gear-server.mjs 同协议）。这里每 3 秒查一次，哪个文件的时间变了就通知订阅者。
  // 页面用法：const off = App.watch(['trade-data.json', 'trade-status.json'], changed => { 重读数据; App.softRender('trade'); });
  // 另有 document 事件 'bd2:files'（detail = { changed, files }）给不想注册的代码用。App.fileRev(name) 取某个文件当前的时间。
  const fileWatchers = new Set();
  let fileRevs = null;
  App.watch = (names, fn) => { const w = { names: new Set(names), fn }; fileWatchers.add(w); return () => fileWatchers.delete(w); };
  App.fileRev = name => fileRevs?.[name] ?? 0;
  async function pollFiles() {
    let r = null;
    try { r = await fetch('/api/files', { cache: 'no-store' }).then(x => x.json()); } catch { return; }
    if (!r?.ok) return;
    const next = r.files ?? {};
    if (fileRevs) {
      const changed = [...new Set([...Object.keys(next), ...Object.keys(fileRevs)])].filter(n => next[n] !== fileRevs[n]);
      fileRevs = next;
      if (changed.length) {
        for (const w of fileWatchers) {
          const hit = changed.filter(n => w.names.has(n));
          if (hit.length) { try { await w.fn(hit); } catch (error) { console.error(error); } }
        }
        document.dispatchEvent(new CustomEvent('bd2:files', { detail: { changed, files: next } }));
      }
    }
    fileRevs = next;
  }

  // 不打断地重画某一页：保留滚动位置和 <details> 的展开 / 折叠；焦点在输入框里时先不画，离开输入框后再画
  let softPending = new Set();
  App.softRender = view => {
    App.dirty.add(view);
    if (App.view !== view) return;
    const typing = document.activeElement && /INPUT|SELECT|TEXTAREA/.test(document.activeElement.tagName) && document.activeElement.type !== 'checkbox';
    if (typing) { softPending.add(view); return; }
    const main = document.querySelector('main');
    const folds = new Map();
    for (const d of main?.querySelectorAll('details') ?? []) { const k = d.querySelector('summary')?.textContent.trim().slice(0, 40); if (k) folds.set(k, d.open); }
    App.keepScroll = true;
    App.render();
    for (const d of document.querySelector('main')?.querySelectorAll('details') ?? []) { const k = d.querySelector('summary')?.textContent.trim().slice(0, 40); if (k && folds.has(k)) d.open = folds.get(k); }
  };
  document.addEventListener('focusout', () => setTimeout(() => {
    if (!softPending.size || (document.activeElement && /INPUT|SELECT|TEXTAREA/.test(document.activeElement.tagName))) return;
    const views = [...softPending]; softPending = new Set();
    for (const v of views) App.softRender(v);
  }, 0));

  App.start = async () => {
    syncTradeNav();
    window.addEventListener('hashchange', route);
    await loadStore();
    globalThis.BD2Themes?.apply();   // 主题与背景：设置从磁盘读回来后再套一次
    route();
    await poll();
    setInterval(poll, 3000);
    pollFiles();
    setInterval(pollFiles, 3000);
    App.checkCode();
    setInterval(App.checkCode, 30000);
    await loadLocks();
    await refreshSnapshot();
  };
})();
