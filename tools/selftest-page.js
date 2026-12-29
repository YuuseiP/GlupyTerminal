// 页面体检（0.5.0）：在格鲁菲终端页面里跑，检查各页渲染、旧链接跳转和「按轴配装」生成的计划。不改账号数据、不推送计划。
// 用法：打开 格鲁菲终端.exe（或浏览器打开 http://127.0.0.1:4173/），按 F12 打开控制台，粘贴本文件全部内容回车；
//      跑完控制台打印 { fail: [...], warn: [...], stat }，fail 为空才算通过。约 1～2 分钟。
// 原理：配装直接调 BD2Team.build + BD2Team.check（和「按此轴配装」同一套代码），只检查生成的计划，不 POST /api/gear-plan。
(async () => {
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const fail = [], warn = [], stat = { routes: 0, axes: 0, applies: 0, pvp: 0 };
  const errs = [];
  const oe = console.error; console.error = (...a) => { errs.push(a.join(' ')); oe(...a); };
  const onErr = e => errs.push('error: ' + e.message); window.addEventListener('error', onErr);
  for (let i = 0; i < 60 && !App.analysis; i++) await sleep(250);
  if (!App.analysis) return console.log('页面还没读到账号快照，稍后再跑');
  const BAD = /undefined|NaN|\[object Object\]|\bnull\b/g;

  // 1. 每个页面都能渲染
  const ROUTES = ['home', 'daily', 'axes/fiend', 'axes/guild', 'axes/challenge', 'axes/pvp', 'axes/tactic', 'axes/other', 'axes/tower', 'axes/castle',
    'grow', 'grow/lock', 'grow/wash', 'grow/dismantle', 'doom', 'doom/lineup', 'gear/excl', 'gear/carry', 'gear/monster', 'gear/all', 'gear/craft', 'outfits', 'outfits/pull', 'outfits/c', 'collection', 'gacha', 'soul', 'mods', 'settings', 'feedback'];
  for (const r of ROUTES) {
    const n = errs.length; location.hash = r; await sleep(1000); stat.routes++;
    const txt = document.querySelector(`#view-${r.split('/')[0]}`)?.innerText ?? '';
    const bad = [...new Set(txt.match(BAD) || [])];
    if (bad.length) fail.push(`${r} 页面文字里有 ${bad.join('、')}`);
    if (errs.length > n) fail.push(`${r} 控制台报错：${errs.slice(n).join(' | ')}`);
  }
  // 旧版链接要跳到新位置
  for (const [from, to] of [['legacy', 'axes'], ['gear/queue', 'grow'], ['gear/doom', 'doom'], ['gear/doom-craft', 'gear/craft'], ['doom/craft', 'gear/craft'], ['axes/doom', 'doom/lineup']]) {
    location.hash = from; await sleep(600); stat.routes++;
    if (location.hash !== `#${to}`) fail.push(`旧链接 #${from} 应跳到 #${to}，实际 ${location.hash}`);
  }

  // 2. 每条轴的详情都能渲染
  const st = App.store.axes, saved = JSON.stringify(st);
  for (const mode of ['fiend', 'guild', 'challenge', 'pvp', 'tactic', 'other']) for (const g of BD2Axes.modes[mode] || []) for (let i = 0; i < g.axes.length; i++) {
    st.mode = mode; st.guide[mode] = g.id; st.axis[g.id] = i; App.param = mode; App.view = 'axes'; App.dirty.add('axes');
    const n = errs.length; try { App.render(); } catch (e) { errs.push('throw ' + e.message); } stat.axes++;
    const bad = [...new Set((document.querySelector('#view-axes').innerText.match(BAD) || []))];
    if (bad.length || errs.length > n) fail.push(`选轴 ${mode}「${g.title.slice(0, 20)}」第 ${i + 1} 条：${[...bad, ...errs.slice(n)].join(' | ')}`);
  }
  Object.assign(st, JSON.parse(saved));

  // 3. 按轴配装 → 检查计划（直接调 BD2Team，不推送）
  const ctx = App.teamContext();
  if (!ctx) { fail.push('BD2Team 没有加载或没有快照'); return console.log({ fail, warn, stat }); }
  const snap = App.snapshot, missing = new Map();
  for (const mode of ['fiend', 'guild', 'challenge', 'other', 'pvp']) for (const g of BD2Axes.modes[mode] || []) {
    const n = g.axes.length, jobs = [];
    if (mode === 'pvp') { for (let a = 0; a < n; a++) for (let d = 0; d < n; d++) if (a !== d) jobs.push({ pvp: { attack: { index: g.axes[a].index, flip: a % 2 === 0 }, defense: { index: g.axes[d].index, flip: d % 2 === 1 } } }); jobs.length = Math.min(jobs.length, 12); }
    else for (const a of g.axes) jobs.push({ axis: a.index, hints: [], status: '' });
    for (const job of jobs) {
      const label = `${mode}「${g.title.slice(0, 20)}」${job.pvp ? `进攻 ${job.pvp.attack.index + 1} / 防守 ${job.pvp.defense.index + 1}` : `第 ${job.axis + 1} 条`}`;
      let r;
      try { r = BD2Team.build(ctx, g, job); } catch (e) { (/没有排轴数据|没有选/.test(e.message) ? warn : fail).push(`${label} 配装失败：${e.message}`); continue; }
      stat.applies++; if (job.pvp) stat.pvp++;
      const P = BD2Team.check(r.plan, snap);
      if (P.length) fail.push(`${label}：${P.slice(0, 4).join('；')}`);
      for (const t of r.plan.guide?.teams ?? []) for (const round of t.rounds ?? []) for (const a of round) if (a.costumeName === '缺服装') missing.set(`${a.name}（${a.note}）`, 1);
      if (stat.applies % 10 === 0) await sleep(0);
    }
  }
  console.error = oe; window.removeEventListener('error', onErr);
  if (missing.size) warn.push(`计划里标「缺服装」的出手：${[...missing.keys()].join('、')}（核对账号里是否真的没有）`);
  console.log(`页面体检：${fail.length} 项失败，${warn.length} 项提醒`, { fail, warn, stat });
  try { sessionStorage.setItem('bd2-selftest', JSON.stringify({ at: new Date().toISOString(), fail, warn, stat })); } catch { }
  location.hash = 'home';
  return { fail, warn, stat };
})();
