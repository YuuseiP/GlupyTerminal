// 「抽卡记录」页：当期卡池、每期抽了多少、出了什么、按官方概率算欧非。
// 数据：游戏内助手 0.5.5 起写的 captures/account/gacha-log.json（tools/GachaLog.cs，进游戏约 30 秒后、离开招募界面 3 秒后、
// 一键日常跑完后、每 15 分钟同步）；文件里的记录是累积的，服务器只给最近一段也不会丢。分析在 bd2-gacha.js。
// 「这期抽不抽」：攻略库最新的抽卡规划文章（captures/guides/lib）+ wiki 抽取标签 + 本期轴缺的服装 + 账号快照的钻石 / 招募券。
// 只看当期卡池：攻略没写下期卡池的开放时间，不显示下期。
(function () {
  'use strict';
  const h = App.h;
  const { esc, when } = h;
  const G = globalThis.BD2Gacha;
  const FILE = '/captures/account/gacha-log.json';

  let data = null, readAt = 0, loading = null, missing = false, analysis = null, analysisFor = null;
  let filter = 'all', shown = 40, cat = 'costume', moreTops = false;
  let gachaAsk = null;   // 「重新读取」时让助手马上向服务器同步：{ at, before: 当时文件的 at }
  const GACHA_WAIT = 90e3;
  const art = globalThis.BD2Art ?? {};
  let plan = null, planAt = 0, planLoading = null, cidNames = null, lastSnap = null;

  // 攻略库里最新的抽卡规划文章（启动同步会更新 lib/）：页面打开时读一次，点「重新读取」再读
  // 正在读时返回同一个 Promise（load 也是）：不能立刻回「没读」，否则第一次进页面时「重画 → 读 → 重画」会空转，整页卡死
  function loadPlan(force) {
    return planLoading ??= readPlan(force).finally(() => { planLoading = null; });
  }
  async function readPlan(force) {
    if (!force && planAt) return;
    try {
      const idx = await fetch(`/captures/guides/lib/index.json?at=${Date.now()}`, { cache: 'no-store' }).then(r => r.ok ? r.json() : null);
      const pick = G.pickPlanArticle(idx?.articles);
      if (pick && (!plan || plan.id !== pick.id || plan.updatedAt !== pick.updatedAt)) {
        const article = await fetch(`/captures/guides/lib/a-${pick.id}.json?at=${Date.now()}`, { cache: 'no-store' }).then(r => r.ok ? r.json() : null);
        plan = G.parsePlan(article);
      } else if (!pick) plan = null;
      if (!cidNames) cidNames = await fetch('/captures/guides/cid-names.json', { cache: 'no-store' }).then(r => r.ok ? r.json() : {}).catch(() => ({}));
    } catch { /* 攻略库读不到：建议里不带攻略那一条 */ }
    planAt = Date.now();
  }

  function load(force) {
    return loading ??= readAll(force).finally(() => { loading = null; });
  }
  async function readAll(force) {
    if (!force && Date.now() - readAt < 15000) return false;
    let changed = false;
    try {
      const r = await fetch(`${FILE}?at=${Date.now()}`, { cache: 'no-store' });
      if (r.ok) {
        const next = await r.json();
        changed = !data || next?.at !== data.at;
        data = next;
        missing = false;
      } else { changed = !missing; missing = true; }
    } catch { /* 本地服务没响应：保留上次读到的 */ }
    readAt = Date.now();
    return changed;
  }
  const get = () => {
    if (!data) return null;
    if (analysisFor !== data) { analysisFor = data; analysis = G.analyze(data); }
    return analysis;
  };

  const ms2text = ms => {
    if (!ms) return '—';
    const d = new Date(ms), pad = n => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
  };
  const dayText = ms => ms ? ms2text(ms).slice(0, 10) : '—';
  const pct = (v, d = 2) => G.pct(v, d);
  const num = v => Number.isFinite(v) ? v.toLocaleString('zh-CN') : '—';
  const typeTag = t => `<span class="tag ${t === 1 ? 'accent' : t === 2 ? 'info' : ''}">${G.POOL_TYPE[t] ?? '其他'}</span>`;
  const verdictTag = v => `<span class="tag ${v.cls}" title="${esc(v.note)}">${esc(v.text)}</span>`;

  // 一个分区：h2 + 一行小字 + 右侧工具；flush = 内容自己带贴边的表格
  function sec(title, hint, tools, body, flush) {
    return `<section class="sec"><div class="sec-head"><h2>${title}</h2>${hint ? `<span class="sec-hint">${hint}</span>` : ''}${tools ? `<div class="sec-tools">${tools}</div>` : ''}</div>${flush ? body : `<div class="sec-body">${body}</div>`}</section>`;
  }

  function chip(it) {
    const tier = G.tierOf(it);
    const marks = [
      it.pickup ? '<i>UP</i>' : '',
      it.fixed ? `<i class="fx" title="${esc(G.FIXED[it.fixed] ?? '保底')}">保底</i>` : '',
      it.new ? '<i class="nw">NEW</i>' : '',
    ].join('');
    const tip = [G.itemLabel(it), G.gradeText(it), it.exchange ? `重复，自动换成 ${it.exchange.name || '道具'}×${it.exchange.count}` : '', it.upgrade ? `自动升级 ${it.upgrade[0]}→${it.upgrade[1]}` : ''].filter(Boolean).join(' · ');
    return `<span class="gc t${tier}" title="${esc(tip)}">${esc(G.itemLabel(it))}${marks}</span>`;
  }

  // 运气条：0 = 最非，100% = 最欧，竖线是你的位置
  const luckBar = s => s?.luck == null || s.verdict?.few ? '' : `<div class="luck" title="同样抽数下比 ${pct(s.luck, 1)} 的玩家出得多"><i style="left:${(s.luck * 100).toFixed(1)}%"></i></div>`;

  // KPI 小字：样本太少时报期望个数，否则报「比多少人欧」
  const luckSub = (s, d) => s.luck == null ? '' : s.verdict.few ? `期望 ${G.fmt(s.expected, 2)} 个` : `比 ${pct(s.luck, d)} 的人欧`;

  function luckLine(s, what) {
    if (!s || s.n <= 0) return `<small class="faint">${esc(what)}：还没有可算的抽</small>`;
    const per = s.perTop ? `平均 ${G.fmt(s.perTop, 1)} 抽一个` : '还没出';
    return `<small>${esc(what)}：${num(s.n)} 抽出 ${s.k} 个（期望 ${G.fmt(s.expected, 1)}），${per}，官方平均 ${G.fmt(s.perTopOfficial, 1)} 抽一个 · ${esc(s.verdict.note || s.verdict.text)}</small>`;
  }

  // ---------- 出彩时间线：以每次出彩为节点，条长 = 隔了几抽，颜色 = 这一彩的欧非 ----------
  const barWidth = (n, scale) => Math.max(12, Math.min(100, n / scale * 100)).toFixed(1);
  function gapNode(nd, scale) {
    const tone = nd.forced ? 'fx' : nd.verdict.cls || 'mid';
    const marks = [nd.isNew ? '<i class="nw">NEW</i>' : '', nd.up ? '<i>UP</i>' : '', nd.off ? '<i class="off">歪</i>' : '', nd.forced ? '<i class="fx">保底</i>' : ''].join('');
    const tip = nd.forced ? '保底强制给的，不评欧非'
      : nd.luck != null ? `隔 ${nd.n} 抽出彩：比 ${pct(nd.luck, 1)} 的玩家出得快（单抽出彩 ${pct(nd.p)}）` : '这个卡池没有概率数据';
    return `<div class="gap"><div class="gap-who"><b class="t${G.tierOf(nd.item)}">${esc(G.itemLabel(nd.item))}</b>${marks}<small>${esc(ms2text(nd.ms).slice(5))}</small></div>
      <div class="gap-track" title="${esc(tip)}"><span class="gap-bar ${tone}" style="width:${barWidth(nd.n, scale)}%"><b>${nd.n}</b> 抽</span>${nd.forced ? '' : `<span class="tag ${nd.verdict.cls}">${esc(nd.verdict.text)}</span>`}</div></div>`;
  }
  function timelineHtml(tl, pulls, emptyText = '本期还没抽') {
    if (!pulls) return `<div class="faint pad-y">${esc(emptyText)}</div>`;
    const pend = tl.pending > 0 ? `<div class="gap"><div class="gap-who"><span class="muted">还没出彩</span></div>
      <div class="gap-track"><span class="gap-bar wait" style="width:${barWidth(tl.pending, tl.scale)}%">已垫 <b>${tl.pending}</b> 抽</span>${tl.pendingLuck != null && tl.pendingLuck < 0.2 ? `<small class="muted">这么多抽都不出彩的概率只有 ${pct(tl.pendingLuck, 0)}</small>` : ''}</div></div>` : '';
    const body = tl.blocks.map(b => b.multi
      ? `<div class="gap-group"><span class="gap-label">${esc(b.label)}</span>${b.nodes.map(nd => gapNode(nd, tl.scale)).join('')}</div>`
      : gapNode(b.nodes[0], tl.scale)).join('');
    return `<div class="timeline">${pend}${body || '<div class="faint pad-y">暂无出彩</div>'}</div>`;
  }

  // ---------- 这期抽不抽 ----------
  function adviceOf(a) {
    if (!App.snapshot) return null;
    const ctx = G.adviceContext({
      snapshot: App.snapshot, rows: globalThis.BD, plan, prefs: globalThis.BD2GearPrefs,
      axisPicks: App.axisPicks?.() ?? [], outfitMatch: App.outfitMatch, cidNames,
    });
    return G.advise(a, ctx);
  }
  const adviceTag = x => `<span class="tag ${x.cls}">${esc(x.label)}</span>`;
  const upName = p => p.pickupChar && p.pickupName && !String(p.pickupName).includes(p.pickupChar) ? `${p.pickupChar}·${p.pickupName}` : p.pickupName || `#${p.pickup}`;

  function adviceSection(a, adv) {
    if (!a.active.length) return '';
    if (!adv) return sec('这期抽不抽', '', '', '<div class="empty"><b>还没读到账号快照</b>游戏开着时采集器约 1 分钟写一次，读到后这里按钻石、招募券和本期轴给建议。</div>', true);
    const w = adv.wallet;
    const noTickets = adv.items.some(x => x.budget && !x.budget.ticketsKnown && x.active.pool.pickup > 0);
    // 要拿主意的排前面、写全理由；已到目标的收进折叠，常驻 / 没券的券池只列名字
    const RANK = { pull: 0, try: 1, save: 2, maybe: 3, skip: 4, ticket: 5, done: 6, none: 7 };
    const sorted = [...adv.items].sort((x, y) => (RANK[x.kind] ?? 9) - (RANK[y.kind] ?? 9));
    const full = sorted.filter(x => (RANK[x.kind] ?? 9) <= 4);
    const done = sorted.filter(x => x.kind === 'done'), tick = sorted.filter(x => x.kind === 'ticket'), none = sorted.filter(x => x.kind === 'none');
    const nameOf = x => x.active.pool.name || `卡池 #${x.active.group}`;
    const brief = list => list.map(x => `<li><div class="grow">${adviceTag(x)} <b>${esc(nameOf(x))}</b> ${typeTag(x.active.type)}${x.active.pool.pickup > 0 ? ` <span class="muted">UP：${esc(upName(x.active.pool))}</span>` : ''}<div><small class="muted">${esc(x.text)}</small></div></div></li>`).join('');
    const rows = full.map(x => {
      const p = x.active.pool;
      const b = x.budget;
      const res = b ? `可抽 ${num(b.total)} 抽${b.ticketPulls ? `（招募券 ${num(b.ticketPulls)}` : '（'}${b.perPull ? `${b.ticketPulls ? ' + ' : ''}${esc(b.currencyName)} ${num(b.currency)} ÷ ${num(b.perPull)}` : ''}）` : '';
      return `<li><div class="grow"><div>${adviceTag(x)} <b>${esc(p.name || `卡池 #${x.active.group}`)}</b> ${typeTag(x.active.type)}${p.pickup > 0 ? ` <span class="muted">UP：${esc(upName(p))}</span>` : ''}</div>
        <div class="adv-text">${esc(x.text)}</div>
        ${x.reasons.length ? `<small class="faint">${x.reasons.map(esc).join('<br>')}</small>` : ''}
        ${res && p.pickup > 0 ? `<div><small class="muted">${res}${x.pp && x.cost ? ` · 每抽 ${G.fmt(x.pp, 1)} 点，${num(x.cost)} 点换一件 UP（现有 ${num(x.pts)} 点）` : ''}</small></div>` : ''}</div></li>`;
    }).join('');
    const body = `${adv.conflict ? `<div class="note warn">几个「抽」的池子保底加起来要 ${num(Math.round(adv.conflict.needDiamonds))} 钻石，你有 ${num(adv.conflict.have)}：先抽排在前面的，后面的看剩多少。</div>` : ''}
        ${noTickets ? '<div class="note">这份记录是旧版助手写的，没有「卡池能用哪些招募券」，可抽数只算了钻石；装上新版助手、进游戏同步一次后会补上。</div>' : ''}
        ${rows || tick.length ? `<ul class="list">${rows}${brief(tick)}</ul>` : '<div class="empty"><b>这期没有要花钻石的卡池</b></div>'}
        ${done.length ? `<details class="more-list"><summary>已到目标、不用再抽的 ${done.length} 个卡池</summary><ul class="list">${brief(done)}</ul></details>` : ''}
        ${none.length ? `<div><small class="faint">另有 ${none.length} 个常驻 / 券池不花钻石：${none.map(x => esc(nameOf(x))).join('、')}</small></div>` : ''}`;
    return sec('这期抽不抽', '只看当期卡池；攻略没写下期卡池的开放时间，不猜下期', '', body, false);
  }
  // 判断口径和攻略来源：收进页底
  const ADVICE_HOW = '<b>怎么判断</b>：目标件数先看攻略的抽卡规划（「抽到+3」= 要 4 件，「+1够用」= 2 件，「必开图鉴」= 1 件，「不抽或+3」算可抽可不抽），攻略没写的看 wiki 抽取标签和投入建议，本期魔兽 / 会战 / 挑战的轴只差这件、或近期魔兽攻略常用的也算要抽。「保底」= 全靠兑换点数换到目标要几抽；「把握」= 用你现在的钻石和招募券（每张 1 抽）抽到目标的概率，按官方 UP 概率加兑换算。专武看攻略有没有点名、角色近期用不用；已有的不再抽。';
  function planLineOf(adv) {
    return adv.plan
      ? `攻略：<a href="https://www.gamekee.com/zsca2/${adv.plan.id}.html" target="_blank">${esc(String(adv.plan.title).replace(/\s+/g, ' '))}</a>（${esc(adv.plan.author)}，${esc(dayText(G.toMs(adv.plan.updatedAt)))} 更新${adv.plan.heading ? ` · ${esc(adv.plan.heading)}` : ''}）`
      : '攻略库里没找到抽卡规划文章（去「配队」页同步攻略库），只按 wiki 和本期轴判断';
  }
  function walletSec(adv) {
    if (!adv) return '';
    const w = adv.wallet;
    const tickets = new Map();
    for (const x of adv.items) for (const t of x.budget?.tickets ?? []) if (t.count > 0) tickets.set(t.id, t);   // 只列手上有的券
    return `<section class="sec"><div class="sec-head"><h2>手上的资源</h2><span class="sec-hint">账号快照 ${esc(when(w.at))}</span></div>
      <dl class="kv"><dt>钻石<small>免费 ${num(w.free)} · 付费 ${num(w.paid)}</small></dt><dd>${num(w.diamonds)}</dd>
      ${[...tickets.values()].map(t => `<dt>${esc(t.name)}</dt><dd>${num(t.count)}</dd>`).join('')}</dl></section>`;
  }

  function overallCard(title, st, upLabel) {
    const s = st.top;
    const head = `<div class="sec-head"><h2>${esc(title)}</h2><span class="sec-hint">${num(st.pulls)} 抽（免费 ${num(st.free)}）· ${st.entries} 次招募</span></div>`;
    if (st.pulls === 0) return `<section class="sec">${head}<div class="empty"><b>记录里还没有这类招募</b></div></section>`;
    return `<section class="sec">${head}
      <dl class="kv"><dt>运气</dt><dd>${verdictTag(s.verdict)}<small>${luckSub(s, 1) || esc(s.verdict.note)}</small></dd>
        <dt>出彩${st.forcedTops ? `<small>含保底 ${st.forcedTops}</small>` : ''}</dt><dd>${st.topCount}</dd>
        <dt>平均几抽出彩<small>官方 ${G.fmt(s.perTopOfficial, 1)}</small></dt><dd>${s.perTop ? G.fmt(s.perTop, 1) : '—'}</dd>
        ${st.up ? `<dt>${esc(upLabel)}<small>${esc(st.up.verdict.text)}${st.offRate ? `，歪 ${st.offRate}` : ''}</small></dt><dd>${st.upCount}</dd>` : ''}</dl>
      <div class="sec-body">${luckBar(s)}
      <div>${luckLine(s, '出彩（不算保底给的）')}</div>
      ${st.up ? `<div>${luckLine(st.up, upLabel)}</div>` : ''}
      ${s.skipped ? `<div><small class="faint">另有 ${s.skipped} 抽所在卡池查不到概率，没算进欧非。</small></div>` : ''}</div>
    </section>`;
  }

  // ---------- 当期卡池：只看「多少抽出一个彩」（彩 = 服装池 5★ 服装；装备池 5★ 角色的 UR 装备），低星不显示 ----------
  // 保底计数是同类卡池共用的（游戏 pityNow），所以「出彩记录」按服装 / 装备把所有卡池的抽按时间连起来数间隔
  const CATS = [['costume', 1, '服装招募'], ['equip', 2, '装备招募']];
  function artOf(type, id) {
    if (!id) return null;
    if (type === 10) return art.gear?.[id] ?? null;
    return art.costumes?.[id] ?? art.characters?.[Math.floor(id / 100)] ?? null;   // 新服装没有立绘时用角色头像
  }
  function icon(it, extra = '') {
    const path = artOf(it?.type, it?.id);
    const short = String(it?.char || it?.name || '?').slice(0, 2);
    return `<span class="gx-ic t${G.tierOf(it)}" title="${esc(`${G.itemLabel(it)} · ${G.gradeText(it)}`)}">${path ? `<img src="/assets/gear/${esc(path)}" alt="" loading="lazy">` : `<em>${esc(short)}</em>`}${it?.pickup ? '<i class="up">UP</i>' : ''}${extra}</span>`;
  }
  // 同一件合并计数，按最近出的先后，最多 max 件
  function tally(tops, max) {
    const map = new Map();
    for (const it of tops) {
      const k = `${it.type}-${it.id}`;
      if (!map.has(k)) { if (map.size >= max) continue; map.set(k, { it, n: 0 }); }
      map.get(k).n++;
    }
    return [...map.values()];
  }
  const countBadge = n => n > 1 ? `<b class="cnt">×${n}</b>` : '';
  const shortPool = name => String(name || '').replace(/\s*Pickup\s*抽抽乐$/i, '').replace(/抽抽乐$/, '') || String(name || '');
  const leftText = x => x.leftDays == null ? '' : x.leftDays < 1 ? `剩 ${Math.max(1, Math.round(x.leftDays * 24))} 小时` : `剩 ${Math.floor(x.leftDays)} 天`;

  function recentStrip(a) {
    const list = tally(a.logs.flatMap(r => r.tops), 15);
    if (!list.length) return '';
    return sec('最近出的彩', '最多 15 个，同一件合并计数', '', `<div class="gx-strip">${list.map(x => icon(x.it, countBadge(x.n))).join('')}</div>`, false);
  }

  function poolTile(x) {
    const p = x.pool;
    const path = p.pickup > 0 ? artOf(p.pickupType, p.pickup) : null;
    const got = tally(x.tops, 6);
    const left = leftText(x);
    const pts = p.exchange > 0 && Number.isFinite(p.points) ? `点数 ${p.points}/${p.exchange}` : '';
    const free = x.free === x.pulls ? '（免费）' : x.free ? `（免费 ${x.free}）` : '';
    return `<div class="gx-pool">${path ? `<img class="bg" src="/assets/gear/${esc(path)}" alt="" loading="lazy">` : ''}
      <div class="nm"><b>${esc(shortPool(p.name) || `卡池 #${x.group}`)}</b>${left ? `<small>${esc(left)}</small>` : ''}</div>
      <div class="sum">累计 <b>${num(x.pulls)}</b> 抽<small>${free}</small></div>
      <div class="got">${got.length ? `<small>获得</small>${got.map(g => icon(g.it, countBadge(g.n))).join('')}` : '<small class="faint">还没出彩</small>'}${pts ? `<small class="pts">${esc(pts)}</small>` : ''}</div></div>`;
  }

  // 出彩记录：最上面一行是「已抽 N 抽还没出彩」，下面每个彩一行，条长 = 隔了几抽（满格 = 保底抽数），颜色 = 这一彩快慢
  // chain：bd2-gacha.js 的保底链（同一张保底表下同类卡池的每一抽按真实先后连起来，含每日免费抽）
  function gapList(chain, order) {
    if (!chain?.rows.length) return '<div class="empty"><b>记录里还没有这类招募</b></div>';
    const tl = chain.timeline, nodes = tl.nodes, pity = chain.pity;
    // 「已抽」用游戏自己的保底计数；记录按真实先后数出来的应该和它一样，不一样就是有几抽没进记录（或那一批免费抽的先后推不出）
    const pending = pity ? pity.now : tl.pending;
    const drift = pity && nodes.length ? pity.now - tl.pending : 0;
    const driftNote = !drift ? '' : drift > 0
      ? `按记录数出来是 ${tl.pending} 抽，比游戏计数少 ${drift} 抽：这几抽没同步到记录里（服务器只给最近一段，隔几天没开游戏会漏），最近一个彩的间隔也会跟着多算。`
      : `按记录数出来是 ${tl.pending} 抽，比游戏计数多 ${-drift} 抽：以游戏计数为准${order?.unsure ? '（有免费抽的先后推不出，见下面说明）' : ''}。`;
    const scale = Math.max(pity?.max ?? 0, pending, ...nodes.map(n => n.n), 10);
    const w = n => Math.max(4, Math.min(100, n / scale * 100)).toFixed(1);
    const oldest = nodes[nodes.length - 1];
    const one = nd => {
      const tags = [nd.up ? '<i class="up">UP</i>' : '', nd.off ? '<i class="off">歪</i>' : '', nd.forced ? '<i class="fx">保底</i>' : '', nd.isNew ? '<i class="nw">NEW</i>' : ''].join('');
      const partial = nd === oldest;
      const tone = nd.forced ? 'fx' : nd.verdict.cls || 'mid';
      const tip = nd.forced ? '保底给的' : nd.luck != null ? `隔 ${nd.n} 抽出彩：比 ${pct(nd.luck, 0)} 的玩家快（${nd.verdict.text}）` : '';
      return `<div class="gx-row">${icon(nd.item)}<div class="body">
        <div class="who"><b>${esc(G.itemLabel(nd.item))}</b>${tags}<small>${esc(ms2text(nd.ms).slice(5))} · ${esc(shortPool(nd.poolName))}</small></div>
        <div class="track" title="${esc(tip)}"><span class="bar ${tone}" style="width:${w(nd.n)}%"><b>${partial ? '≥' : ''}${nd.n}</b></span>${partial ? '<small class="faint">最早一个：记录开始前的抽数不知道</small>' : ''}</div></div></div>`;
    };
    const list = moreTops ? nodes : nodes.slice(0, 20);
    const pend = `<div class="gx-row now"><span class="gx-ic none"><em>?</em></span><div class="body">
        <div class="who"><b>已抽</b><small>${pending ? '还没出彩' : '刚出过彩'}${pity ? ` · 再 ${Math.max(0, pity.max - pity.now)} 抽必出（游戏保底计数 ${pity.now}/${pity.max}）` : ''}</small></div>
        <div class="track"><span class="bar wait" style="width:${w(pending)}%"><b>${pending}</b></span></div></div></div>`;
    const orderNote = order?.unsure
      ? `有 ${order.unsure} 批每日免费抽（${order.unsureAt.map(ms => esc(ms2text(ms).slice(5, 10))).join('、')}）里有已下架的卡池，先后推不出，那几天的间隔可能差一两抽。`
      : '';
    return `<div class="gx-gaps">${pend}${list.map(one).join('') || '<div class="faint pad-y">记录里还没出过彩</div>'}</div>
      ${nodes.length > list.length ? `<div class="more-row"><button class="btn sm" data-act="gacha-more-tops">再显示 ${nodes.length - list.length} 个</button></div>` : ''}
      ${driftNote ? `<div class="note warn">${esc(driftNote)}</div>` : ''}
      <div class="more-row"><small class="faint">条越短越快：绿 = 比多数人快，橙 = 正常，红 = 慢，蓝 = 保底给的${pity ? `；满格 = ${pity.max} 抽保底` : ''}。和游戏保底计数一个口径：同类卡池共用计数，每日免费抽也算，所以各卡池的每一抽按先后连起来数（每日免费抽同一秒抽完所有卡池，按游戏的抽取顺序排：先服装后装备、各按卡池列表顺序）。${orderNote}</small></div>`;
  }

  function activeSection(a) {
    const cats = CATS.filter(([, t]) => a.logs.some(r => r.type === t) || a.active.some(x => x.type === t));
    if (cats.length && !cats.some(c => c[0] === cat)) cat = cats[0][0];
    const [, t, label] = CATS.find(c => c[0] === cat) ?? CATS[0];
    const seg = cats.map(([k, , l]) => `<a class="${k === cat ? 'on' : ''}" data-act="gacha-cat" data-c="${k}">${l}</a>`).join('');
    // 花过钻石 / 券、或出过彩的卡池给卡片；只用了每日免费抽又没出彩的收成一行
    const pulled = a.active.filter(x => x.type === t && x.pulls > 0).sort((x, y) => y.pulls - x.pulls || (y.topCount - x.topCount));
    const pools = pulled.filter(x => x.paid > 0 || x.topCount > 0), freeOnly = pulled.filter(x => !(x.paid > 0 || x.topCount > 0));
    const idle = a.active.filter(x => x.type === t && !x.pulls).length;
    const chain = t === 2 ? a.chains.equip : a.chains.costume;
    const rate = chain?.timeline.rate;
    const summary = chain?.pulls ? `记录里 ${num(chain.pulls)} 抽（免费 ${num(chain.free)}）出 ${chain.topCount} 彩${chain.topCount ? `，平均 ${G.fmt(chain.pulls / chain.topCount, 1)} 抽一个` : ''}${rate ? ` · 官方平均 ${G.fmt(1 / rate, 1)} 抽一个` : ''}` : '';
    const poolsHtml = !a.active.length
      ? '<div class="empty"><b>同步时游戏里没有开着的卡池</b>（或日程还没载入）：进一次招募界面再出来，3 秒后会重新同步。</div>'
      : `${pools.length ? `<div class="gx-pools">${pools.map(poolTile).join('')}</div>` : `<div class="empty"><b>${freeOnly.length ? '本期只用了每日免费抽，还没出彩' : '本期还没抽过这类卡池'}</b></div>`}
        ${freeOnly.length ? `<div class="more-row"><small class="muted">只用了每日免费抽、没出彩：${freeOnly.map(x => `${esc(shortPool(x.pool.name) || `卡池 #${x.group}`)}（${x.pulls} 抽）`).join('、')}</small></div>` : ''}`;
    return `${recentStrip(a)}
      ${sec('本期抽数', `同步时开着的${esc(label)}卡池${idle ? ` · 另有 ${idle} 个本期没抽` : ''}`, cats.length > 1 ? `<span class="seg">${seg}</span>` : '', poolsHtml, false)}
      ${sec('出彩记录', esc(summary), '', gapList(chain, a.order), false)}`;
  }

  // 往期卡池：当期卡片已经包含全部记录的不再重复；有出彩的按「出彩时间线」各一张卡片
  function poolsHistory(a) {
    const covered = new Set(a.active.filter(x => x.entries === x.allRows).map(x => x.group));
    const list = a.pools.filter(p => !covered.has(p.group));
    if (!list.length) return '';
    const withTop = list.filter(p => p.topCount > 0), none = list.filter(p => !p.topCount);
    const card = p => {
      const range = `${dayText(p.first)}${p.last && dayText(p.last) !== dayText(p.first) ? ` ~ ${dayText(p.last)}` : ''}`;
      return `<div class="hist"><div class="hist-head"><h3>${esc(p.pool.name || `卡池 #${p.group}`)}</h3>${typeTag(p.type)}<small class="muted">${esc(range)}</small><span class="pull-badge"><b>${num(p.pulls)}</b> 抽</span></div>
        ${p.pool.pickup > 0 && p.pool.pickupName ? `<div><small class="muted">UP：${esc(upName(p.pool))}</small></div>` : ''}
        <div class="hist-sum">${verdictTag(p.top.verdict)} <small class="muted">出彩 ${p.topCount} 个${p.forcedTops ? `（含保底 ${p.forcedTops}）` : ''}${p.free ? ` · 免费 ${p.free} 抽` : ''}</small></div>
        ${timelineHtml(p.timeline, p.pulls)}</div>`;
    };
    return sec('往期卡池', '按最近一次抽排序；复刻合在一起；每个彩隔了几抽按游戏保底计数的口径数（同类卡池含每日免费抽连起来算）', '', `${withTop.map(card).join('')}
      ${none.length ? `<div class="note">没出彩的卡池：${none.map(p => `${esc(p.pool.name || `卡池 #${p.group}`)}（${num(p.pulls)} 抽${p.free === p.pulls ? '，免费' : ''}）`).join('、')}</div>` : ''}`, false);
  }

  function lifetimeTable(a) {
    if (!a.lifetime.length) return '';
    const rows = a.lifetime.map(x => `<tr><td>${esc(x.name)}</td><td class="num">${num(x.n)}</td>
      <td class="num">${x.top}${x.pickup ? `<small class="faint">（UP ${x.up}）</small>` : ''}</td>
      <td class="num">${pct(x.actual)}</td><td class="num">${x.rate != null ? pct(x.rate) : '<span class="faint">—</span>'}</td>
      <td>${x.rate != null ? verdictTag(x.verdict) : '<span class="faint">没见过这类卡池的概率</span>'}</td></tr>`).join('');
    return sec('生涯统计', '服务器累计的每类招募（和游戏「招募记录 → 概率」页同源，比上面的记录更全；含保底给的）', '', `<table class="t"><thead><tr><th>类型</th><th class="num">总抽数</th><th class="num">出彩</th><th class="num">实际出率</th><th class="num">官方出率</th><th>欧非</th></tr></thead><tbody>${rows}</tbody></table>`, true);
  }

  function detailList(a) {
    const pass = {
      all: () => true, costume: r => r.type === 1, equip: r => r.type === 2, top: r => r.tops.length > 0,
    }[filter] ?? (() => true);
    const list = a.logs.filter(pass);
    const seg = [['all', '全部'], ['costume', '服装'], ['equip', '装备'], ['top', '只看出彩']]
      .map(([k, label]) => `<a role="tab" tabindex="0" class="${filter === k ? 'on' : ''}" data-act="gacha-filter" data-f="${k}">${label}</a>`).join('');
    const rows = list.slice(0, shown).map(r => {
      const name = r.pool?.name || `卡池 #${r.group}`;
      const buy = G.BUY[r.buy] ?? '';
      const cost = (r.cost ?? []).filter(c => Number(c.count) > 0).map(c => `${c.name || '道具'}×${c.count}`).join('、');
      const items = r.results.length ? r.results : (r.items ?? []);
      return `<div class="gacha-row"><div class="meta"><b>${esc(ms2text(r.ms))}</b>${r.pulls} 抽 · ${esc(buy)}${cost ? `<br>${esc(cost)}` : ''}</div>
        <div><div><small><b>${esc(name)}</b></small> ${typeTag(r.type)}</div><div class="chips">${items.map(chip).join('')}</div></div></div>`;
    }).join('');
    return sec('抽卡明细', `${list.length} 次招募，新的在前`, `<span class="seg">${seg}</span>`, list.length ? `<div>${rows}</div>${list.length > shown ? `<div class="more-row"><button class="btn sm" data-act="gacha-more">再显示 ${Math.min(60, list.length - shown)} 条（还有 ${list.length - shown} 条）</button></div>` : ''}` : '<div class="empty"><b>没有符合条件的记录</b>换个筛选看看。</div>', false);
  }

  function render(el) {
    const a = get();
    const pluginOn = App.status?.plugin?.state === 'on';
    const reloadBtn = `<button class="btn primary" data-act="gacha-reload" title="读本地记录；游戏开着时让助手马上向服务器要新记录">${gachaAsk ? `等助手同步…（${Math.round((Date.now() - gachaAsk.at) / 1000)} 秒）` : '重新读取'}</button>`;
    const head = sub => `<div class="ph"><div class="ph-titles"><h1>抽卡记录</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${reloadBtn}</div></div>`;
    if (!a?.available) {
      el.innerHTML = `${head('还没有可看的招募记录')}
        <div class="alert ${missing || !data ? 'warn' : 'bad'}"><b>${missing || !data ? '还没有招募记录' : '招募记录读不出来'}</b><span>${missing || !data ? '需要游戏内助手 0.5.5 起；进游戏约 30 秒后会写出记录。' : esc(a?.reason || '招募记录格式不对')}</span></div>
        <footer class="page-foot"><details open><summary>怎么开始有记录</summary><div class="foot-body"><div>关游戏后用 <code>tools/snapshot.ps1 -Action Install</code> 安装助手。进游戏约 30 秒后会写 <code>captures/account/gacha-log.json</code>，之后离开招募界面、跑完一键日常、每 15 分钟都会同步新记录；F10「日常」页「抽卡记录」卡片可以手动立即同步，助手 0.6.10 起点终端状态栏的「快照 · ⟳ 手动快照」也会顺带同步。</div></div></details></footer>`;
      return;
    }
    // 抽卡记录和账号快照是两条线：快照由采集器在状态变了后约 1 分钟内刷新（只读本地数据），招募记录要向服务器发请求，
    // 所以助手只在进游戏 30 秒后、离开招募界面、一键日常跑完、每 15 分钟同步一次；两边时间差几分钟是正常的
    const lag = App.snapshot?.capturedAt && a.at ? (new Date(App.snapshot.capturedAt) - new Date(a.at)) / 60e3 : 0;
    const lagNote = lag >= 2 ? ` · 比账号快照早 ${Math.round(lag)} 分钟：招募记录要向服务器请求，助手只在离开招募界面、一键日常跑完、每 15 分钟同步，期间没抽卡就不缺东西；想马上对齐点状态栏「⟳ 手动快照」（助手 0.6.10 起会顺带同步）` : '';
    const source = `游戏里的助手 ${esc(a.assistant || '')} 在 ${esc(when(a.at))} 同步${a.serverLogs != null ? `（服务器这次给了 ${a.serverLogs} 条）` : ''}；本地共 ${a.logs.length} 次招募、${num(a.pullCount)} 抽，最早 ${esc(dayText(a.earliest))}${lagNote}`;
    const adv = adviceOf(a);
    const tops = (a.overall.costume.topCount ?? 0) + (a.overall.equip.topCount ?? 0);
    const answer = `<div class="answer">
        <div class="fig"><span>记录里的抽数</span><b>${num(a.pullCount)}<small>抽</small></b></div>
        <div class="fig"><span>招募次数</span><b>${num(a.logs.length)}<small>次</small></b></div>
        <div class="fig"><span>出彩</span><b>${num(tops)}<small>个</small></b></div>
        ${Number.isFinite(a.mileage) && a.mileage >= 0 ? `<div class="fig"><span>抽卡里程</span><b>${num(a.mileage)}</b></div>` : ''}
      </div>`;
    const foot = `<footer class="page-foot"><details><summary>数据来源与算法</summary><div class="foot-body">
        <div>${source}${pluginOn ? '' : ' · 游戏没开，显示的是上次同步的结果'}</div>
        ${adv ? `<div>${planLineOf(adv)}</div>` : ''}
        ${a.active.length ? `<div>${ADVICE_HOW}</div>` : ''}
        <div><b>怎么算欧非</b>：每一抽出彩的概率取所在卡池的官方概率（游戏奖励表逐层算出，和游戏「概率」页一致；服装池看 5★ 服装，装备池看 5★ 角色的 UR 装备）。保底强制给的那一抽不算抽数也不算出货，其余每一抽相互独立，于是「同样抽数下出彩个数」有确定的分布。你的运气 = 比你出得少的玩家比例 + 一半和你一样的玩家，95% 以上算超级欧皇，80% 欧皇，60% 小欧，40%～60% 正常，20% 小非，5% 非酋，5% 以下大非酋；期望还不到 1 个又没出时只说「样本太少」。</div></div></details></footer>`;
    el.innerHTML = `${head(`${esc(a.active.length ? '当期卡池、每期抽了多少、出了什么，按官方概率算欧非' : '同步时游戏里没有开着的卡池')} · ${esc(when(a.at))} 同步`)}
      ${answer}
      <div class="layout"><div class="layout-main">
        ${activeSection(a)}
        ${adviceSection(a, adv)}
        ${lifetimeTable(a)}
        ${poolsHistory(a)}
        ${detailList(a)}
      </div><div class="layout-side">
        ${walletSec(adv)}
        ${overallCard('服装招募', a.overall.costume, 'UP')}
        ${overallCard('装备招募', a.overall.equip, 'UP')}
      </div></div>
      ${foot}`;
  }

  // 「重新读取」：先读本地文件；游戏开着就让助手马上向服务器要新记录（走手动快照的 request.snapshot，助手 0.6.10 起顺带同步），
  // 文件更新了再提示。助手 0.6.11 起在招募主界面也会同步，只有开着招募记录页 / 抽卡结果时等关掉
  async function reload() {
    await Promise.all([load(true), loadPlan(true)]);
    const s = App.status;
    if (!s?.game?.running || s.plugin?.state !== 'on') { App.toast(data ? `已读取：${when(data.at)} 同步的记录（游戏没开，没法向服务器要新的）` : '还没有招募记录文件'); return; }
    if (gachaAsk) { App.toast('已经在等助手同步了，一般 10 秒左右'); return; }
    if (!(await App.requestSnapshot({ quiet: true }))) return;
    gachaAsk = { at: Date.now(), before: data?.at ?? null };
    App.toast('已让游戏里的助手马上向服务器同步招募记录（一般 10 秒左右），到了自动刷新本页');
  }
  async function finishAsk() {
    if (!gachaAsk) return false;
    await load(true);
    if (data?.at && data.at !== gachaAsk.before) {
      gachaAsk = null;
      App.toast(`招募记录已同步（${when(data.at)}）${data.added > 0 ? `，新增 ${data.added} 次招募` : '，服务器没有新记录'}`);
      return true;
    }
    if (Date.now() - gachaAsk.at > GACHA_WAIT) {
      gachaAsk = null;
      App.toast('90 秒还没等到助手同步：开着招募记录页、抽卡结果，或在战斗 / 一键日常中时不发请求（助手 0.6.11 以前整个招募界面开着都不发），退出后 3 秒会自动同步');
      return true;
    }
    return true;   // 还在等：刷新等待秒数
  }

  App.register('gacha', {
    needsData: false,
    render(el) {
      render(el);
      if (!readAt) Promise.all([load(true), loadPlan(false)]).then(() => { if (App.view === 'gacha') { App.dirty.add('gacha'); App.keepScroll = true; App.render(); } });
    },
    async action(name, act) {
      if (name === 'gacha-reload') await reload();
      if (name === 'gacha-filter') { filter = act.dataset.f || 'all'; shown = 40; }
      if (name === 'gacha-more') shown += 60;
      if (name === 'gacha-cat') { cat = act.dataset.c || 'costume'; moreTops = false; }
      if (name === 'gacha-more-tops') moreTops = true;
      App.dirty.add('gacha');
      App.keepScroll = true;
      App.render();
    },
  });

  // 助手同步后文件会变：停在本页时 15 秒读一次，变了才重画
  setInterval(async () => {
    if (App.view !== 'gacha') return;
    const snapChanged = lastSnap !== App.snapshot;
    lastSnap = App.snapshot;
    if (await finishAsk() || await load(false) || snapChanged) { App.dirty.add('gacha'); App.keepScroll = true; App.render(); }
  }, 3000);
})();
