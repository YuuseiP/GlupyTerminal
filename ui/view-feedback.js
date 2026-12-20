// 问题反馈页：选类型、写两句 → 「开始记录」后把出问题的操作再做一遍 → 「结束并打包」→ 预填好的 GitHub issue / 复制文字版。
// 接口 /api/feedback（GET 状态 / POST start | cancel | pack）和 /api/open?target=feedback 由 tools/app/Feedback.cs 提供；
// 页面报错由 ui/index.html 开头的脚本收集（__glupyErrors），弹出过的提示由 App.toast 记下（__glupyToasts），打包时一起带上。
// 表单只建一次（重画时不重建，打字时不丢焦点），草稿存 localStorage，切去游戏再回来还在。
(function () {
  'use strict';
  const { esc, hhmm } = App.h;
  // 没有 GitHub 账号时收反馈的邮箱（公开；换地址只改这里和 README「反馈问题」）。留空则不显示邮件按钮
  const FEEDBACK_EMAIL = 'y2457136@163.com';
  const mailUrl = r => `mailto:${FEEDBACK_EMAIL}?subject=${encodeURIComponent(r.issueTitle || '格鲁菲终端问题反馈')}&body=${encodeURIComponent(`${r.text || ''}\n\n（请把附件 ${r.name} 加到这封邮件里：终端已经在资源管理器里选中了它）`)}`;
  // 和 tools/app/Feedback.cs 的 FeedbackKinds 一一对应（tools/selftest.mjs「问题反馈」核对）；第三项是「录一遍」时要做什么
  const KINDS = [
    ['fishing', '自动钓鱼（F11）', '进游戏到钓点按 F11 开自动钓鱼，等问题出现（比如一直弹「体力耗尽」）后再回来。'],
    ['daily', '一键日常', '在「日常」页点出问题那一项的「▶ 执行」，或在游戏里按 F7 跑一轮，跑完再回来。'],
    ['guides', '攻略库 / 毕业面板同步', '点「开始记录」时终端会马上重新同步一次攻略库，等状态栏不再显示「正在同步」再回来。'],
    ['gear', '配装 / 穿戴 / 养成', '把出问题的配装、一键穿戴或一键升级 / 精炼 / 分解再做一遍。'],
    ['doom', '末日之书', '把末日之书配装或一键穿戴再做一遍。'],
    ['gacha', '抽卡记录', '在「抽卡记录」页点「重新读取」，或者在游戏里打开一次招募记录。'],
    ['plugin', '游戏内助手没反应 / 连不上', '关掉游戏，再从终端点「▶ 启动游戏」，进到大厅后等 1～2 分钟。'],
    ['ui', '终端页面显示不对', '打开出问题的页面，把出错的操作做一遍。'],
    ['other', '其他', '把出问题的操作完整做一遍。'],
  ];
  const DRAFT_KEY = 'glupy-feedback-draft';
  let draft = { kind: 'other', desc: '', steps: '', snapshot: false };
  try { draft = { ...draft, ...JSON.parse(localStorage.getItem(DRAFT_KEY) || '{}') }; } catch { }
  let state = null;    // GET /api/feedback 的结果；null = 还没读到，false = 没有这个接口（旧 exe 或网页预览）
  let result = null;   // 这次打开页面后最近一次打包的结果
  let busy = '';       // 正在进行的操作：start / pack
  let root = null;
  const saveDraft = () => { try { localStorage.setItem(DRAFT_KEY, JSON.stringify(draft)); } catch { } };
  const kindOf = id => KINDS.find(k => k[0] === id) ?? KINDS[KINDS.length - 1];
  const size = n => n < 1024 ? `${n} B` : n < 1048576 ? `${Math.round(n / 1024)} KB` : `${(n / 1048576).toFixed(1)} MB`;
  const elapsed = from => {
    const s = Math.max(0, Math.round((Date.now() - new Date(from).getTime()) / 1000));
    return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
  };
  App.feedbackElapsed = elapsed;   // 状态栏「● 正在记录问题」也用

  const post = body => fetch('/api/feedback', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json());

  async function load() {
    try {
      const r = await fetch('/api/feedback', { cache: 'no-store' });
      state = r.ok ? await r.json() : false;
    } catch { state = false; }
    paint();
  }

  // 页面带给作者的信息：当前页、内核、页面报错、弹过的提示、状态栏数据（不含账号数据）
  function pageInfo() {
    const s = App.status ?? {};
    const pick = keys => Object.fromEntries(keys.filter(k => s[k] !== undefined).map(k => [k, s[k]]));
    return {
      route: location.hash, userAgent: navigator.userAgent,
      viewport: `${innerWidth}x${innerHeight} @${devicePixelRatio}`, theme: document.documentElement.dataset.theme,
      codeStale: !!App.codeStale, analysisError: App.error ? String(App.error) : null,
      snapshot: App.snapshot ? { generator: App.snapshot.generator, schema: App.snapshot.schema, capturedAt: App.snapshot.capturedAt } : null,
      settings: App.store?.settings ?? {},
      errors: globalThis.__glupyErrors ?? [], toasts: globalThis.__glupyToasts ?? [],
      status: pick(['version', 'game', 'plugin', 'snapshot', 'plan', 'assistant', 'guides', 'guideSync']),
    };
  }

  // ---- 骨架：表单只建一次 ----
  function build(el) {
    el.innerHTML = `<div id="fb-root">
      <div class="ph"><div class="ph-titles"><h1>问题反馈</h1><p class="ph-sub">选类型、写两句，开始记录后把出问题的操作再做一遍，回来结束并打包，发给作者。</p></div></div>
      <div class="layout single"><div class="layout-main">
      <section class="fgroup" data-fold="fb-form">
        <header><h3>① 说说遇到了什么</h3><small>写两句，作者定位会快很多</small></header>
        <div class="frow"><div class="f-label"><label for="fb-kind">问题类型</label></div><div class="f-ctl"><select id="fb-kind">${KINDS.map(([id, name]) => `<option value="${id}">${esc(name)}</option>`).join('')}</select></div><span></span></div>
        <div class="frow"><div class="f-label"><label for="fb-desc">发生了什么</label></div><div class="f-ctl"><textarea id="fb-desc" class="fb-input" rows="4" maxlength="4000" placeholder="比如：自动钓鱼开着，每条鱼钓完都弹「已耗尽体力」，然后就停住不动了"></textarea></div><span></span></div>
        <div class="frow"><div class="f-label"><label for="fb-steps">怎么触发的</label><small>可以不填</small></div><div class="f-ctl"><textarea id="fb-steps" class="fb-input" rows="3" maxlength="4000" placeholder="比如：进 3 号钓点 → 按 F11 → 第 2 条鱼开始出现"></textarea></div><span></span></div>
        <div class="frow"><div class="f-label"><label for="fb-snap">附上账号快照</label><small>默认不附</small></div><div class="f-ctl"><input type="checkbox" class="sw" id="fb-snap"></div><span class="help" title="含整个账号的角色和装备。配装 / 养成类问题作者可能要它来复现，其他问题不用勾。">?</span></div>
      </section>
      <section class="sec" id="fb-rec" data-fold="fb-rec"></section>
      <section class="sec" id="fb-result" data-fold="fb-result"></section>
      </div></div>
      <footer class="page-foot"><details><summary>打包里有什么、怎么保护隐私</summary><div class="foot-body"><div>终端会把「开始记录」到「结束并打包」这段时间的日志、状态和环境信息打成一个 zip（自动隐去用户名、电脑名和用户目录，默认不含账号快照），再帮你打开预填好的 GitHub 反馈页。上传前可以打开 zip 自己看一遍。</div></div></details></footer>
    </div>`;
    const $ = sel => el.querySelector(sel);
    $('#fb-kind').value = kindOf(draft.kind)[0];
    $('#fb-desc').value = draft.desc;
    $('#fb-steps').value = draft.steps;
    $('#fb-snap').checked = !!draft.snapshot;
    $('#fb-kind').addEventListener('change', e => { draft.kind = e.target.value; saveDraft(); paint(); });
    $('#fb-desc').addEventListener('input', e => { draft.desc = e.target.value; saveDraft(); });
    $('#fb-steps').addEventListener('input', e => { draft.steps = e.target.value; saveDraft(); });
    $('#fb-snap').addEventListener('change', e => { draft.snapshot = e.target.checked; saveDraft(); });
    root = el;
  }

  // ---- 记录卡片和结果卡片：每次状态变化都重画 ----
  function paint() {
    if (!root) return;
    const recEl = root.querySelector('#fb-rec'), resEl = root.querySelector('#fb-result');
    if (!recEl || !resEl) return;
    const rec = state?.recording;
    const hint = kindOf(rec?.kind ?? draft.kind)[2];
    if (state === null) recEl.innerHTML = '<div class="sec-head"><h2>② 把问题再做一遍</h2></div><div class="empty">正在读取…</div>';
    else if (state === false) recEl.innerHTML = `<div class="sec-head"><h2>② 把问题再做一遍</h2></div><div class="empty">${App.status ? '这个功能要重开一次「格鲁菲终端.exe」才有（托盘右键「退出」后再打开）。' : '要从「格鲁菲终端.exe」打开才能用（网页预览没有本地服务）。'}</div>`;
    else if (rec) recEl.innerHTML = `<div class="sec-head"><h2>② 正在记录 <span class="tag bad">● <span id="fb-elapsed">${elapsed(rec.startedAt)}</span></span></h2></div><div class="sec-body">
      <p>从 ${esc(hhmm(rec.startedAt))} 开始记录「${esc(rec.kindName ?? kindOf(rec.kind)[1])}」。现在切到游戏里，把出问题的操作再做一遍：</p>
      <div class="alert info"><span>${esc(hint)}</span></div>
      <div class="toolbar"><button class="btn primary" data-act="fb-pack" ${busy ? 'disabled' : ''}>${busy === 'pack' ? '正在打包…' : '■ 结束并打包'}</button><button class="btn ghost" data-act="fb-cancel" ${busy ? 'disabled' : ''}>取消记录</button></div>
      <small class="muted">记录时切去别的页面也没关系：状态栏会一直显示红色的「● 正在记录问题」，点它就回到这里。</small></div>`;
    else recEl.innerHTML = `<div class="sec-head"><h2>② 把问题再做一遍</h2></div><div class="sec-body">
      <p class="muted">点「开始记录」后，切到游戏里把出问题的操作再做一遍，做完回到这一页点「结束并打包」。包里会单独放这段时间新写的日志，作者最好定位。</p>
      <div class="alert info"><b>这类问题这样录</b><span>${esc(hint)}</span></div>
      <div class="toolbar"><button class="btn primary" data-act="fb-start" ${busy ? 'disabled' : ''}>${busy === 'start' ? '正在开始…' : '● 开始记录'}</button><button class="btn" data-act="fb-pack" ${busy ? 'disabled' : ''}>${busy === 'pack' ? '正在打包…' : '直接打包（不录）'}</button></div>
      <small class="muted">问题已经录不出来，或者是安装、打不开这类问题，直接打包也行：会带上最近的完整日志。</small></div>`;
    resEl.hidden = state === false;
    resEl.innerHTML = result ? resultHtml(result) : packagesHtml(state?.packages ?? []);
  }

  function resultHtml(r) {
    const files = r.files ?? [];
    return `<div class="sec-head"><h2>③ 发给作者</h2></div><div class="sec-body">
      <p>已打包 <b>${esc(r.name)}</b>（${size(r.size)}），在终端文件夹的 <code>captures/feedback/</code> 里。</p>
      ${r.suspects?.length ? `<div class="alert warn fb-sus"><b>终端自动发现</b><ul>${r.suspects.map(s => `<li>${esc(s)}</li>`).join('')}</ul></div>` : ''}
      <ol class="fb-steps">
        <li><a class="btn primary" href="${esc(r.issueUrl)}" target="_blank" rel="noopener" data-act="fb-issue">在 GitHub 提交反馈 ↗</a><span>用系统浏览器打开预填好的反馈页（要登录 GitHub），同时在资源管理器里选中这个 zip。</span></li>
        <li><span>把选中的 zip 拖进网页的输入框，等它上传完（出现一行链接），再点网页右下角的提交按钮。</span></li>
      </ol>
      <div class="toolbar"><button class="btn" data-act="fb-copy">复制文字版</button><button class="btn" data-act="fb-reveal" data-name="${esc(r.name)}">打开 zip 所在文件夹</button></div>
      ${FEEDBACK_EMAIL ? `<div class="alert info"><b>没有 GitHub 账号</b><span>发邮件到 <code>${esc(FEEDBACK_EMAIL)}</code>，把 zip 作为附件。点「用邮件发送」会打开电脑上的邮件程序并填好标题和正文；用网页邮箱（QQ 邮箱、163 等）的话，点「复制邮箱地址」和「复制文字版」，自己贴进去再加附件。</span></div>
      <div class="toolbar"><a class="btn" href="${esc(mailUrl(r))}" target="_blank" data-act="fb-issue" data-name="${esc(r.name)}">用邮件发送 ✉</a><button class="btn" data-act="fb-copy-mail">复制邮箱地址</button></div>`
      : `<small class="muted">没有 GitHub 账号：点「复制文字版」贴到评论区或群里，zip 按作者说的方式发过去。</small>`}
      <details class="fb-files"><summary>包里有什么（${files.length} 个文件）</summary>
        <ul class="list">${files.map(f => `<li><div class="grow"><div><code>${esc(f.name)}</code></div>${f.note ? `<small class="muted">${esc(f.note)}</small>` : ''}</div><span class="end muted">${size(f.size)}</span></li>`).join('')}</ul></details>
      <small class="muted">已隐去用户名、电脑名、用户目录、令牌和邮箱；${files.some(f => f.name.startsWith('snapshot/')) ? '<b>附上了账号快照</b>' : '不含账号快照'}。上传前可以打开 zip 自己看一遍。</small></div>`;
  }

  function packagesHtml(list) {
    return `<div class="sec-head"><h2>③ 发给作者</h2></div><div class="sec-body">
      <p class="muted">打包后这里会出现「在 GitHub 提交反馈」按钮和可复制的文字版。</p>
      ${list.length ? `<h3>最近的反馈包</h3><ul class="list">${list.map(p => `<li><div class="grow"><div><code>${esc(p.name)}</code></div><small class="muted">${esc(App.h.when(p.at))} · ${size(p.size)}</small></div><button class="btn sm" data-act="fb-reveal" data-name="${esc(p.name)}">在文件夹里显示</button></li>`).join('')}</ul>` : ''}</div>`;
  }

  async function copy(text) {
    try { await navigator.clipboard.writeText(text); return true; } catch { }
    const area = document.createElement('textarea');
    area.value = text;
    area.style.position = 'fixed'; area.style.opacity = '0';
    document.body.appendChild(area);
    area.select();
    let ok = false;
    try { ok = document.execCommand('copy'); } catch { }
    area.remove();
    return ok;
  }

  const reveal = name => fetch(`/api/open?target=feedback&name=${encodeURIComponent(name ?? '')}`, { method: 'POST' }).then(r => r.json()).then(r => { if (!r.ok) App.toast(r.error); }).catch(() => App.toast('本地服务没有响应'));

  async function start() {
    busy = 'start'; paint();
    try {
      const r = await post({ action: 'start', kind: draft.kind });
      if (!r.ok) throw new Error(r.error || '本地服务拒收');
      state = { ...state, recording: r.recording };
      result = null;
      App.toast(r.sync ? `开始记录了，但攻略库没能重新同步：${r.sync}` : '开始记录：现在去把问题再做一遍，做完回来点「结束并打包」');
    } catch (error) { App.toast(`没能开始记录：${error.message}`); }
    busy = ''; paint();
  }

  async function pack() {
    if (!draft.desc.trim() && !confirm('还没写「发生了什么」，直接打包吗？\n\n作者看日志也能猜，但写两句会快很多。')) return root.querySelector('#fb-desc')?.focus();
    busy = 'pack'; paint();
    try {
      const r = await post({ action: 'pack', kind: draft.kind, desc: draft.desc, steps: draft.steps, includeSnapshot: !!draft.snapshot, page: pageInfo() });
      if (!r.ok) throw new Error(r.error || '本地服务拒收');
      result = r;
      App.toast(`已打包 ${r.name}：点「在 GitHub 提交反馈」发给作者`);
    } catch (error) { App.toast(`打包失败：${error.message}`); }
    busy = '';
    await load();
    root?.querySelector('#fb-result')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  // 记录中每秒走一下计时（只改数字，不重画）
  setInterval(() => {
    const span = root?.querySelector('#fb-elapsed');
    if (span && state?.recording) span.textContent = elapsed(state.recording.startedAt);
  }, 1000);

  App.register('feedback', {
    needsData: false,   // 新装还没快照、数据读不出来时也要能交反馈
    render(el) {
      if (!el.querySelector('#fb-root')) build(el);
      paint();
      load();
    },
    action(name, act) {
      if (name === 'fb-start') return start();
      if (name === 'fb-pack') return pack();
      if (name === 'fb-cancel') {
        return post({ action: 'cancel' }).then(() => { App.toast('已取消记录'); return load(); }).catch(() => App.toast('本地服务没有响应'));
      }
      if (name === 'fb-issue') return reveal(result?.name);   // 链接本身照常交给系统浏览器打开
      if (name === 'fb-reveal') return reveal(act.dataset.name);
      if (name === 'fb-copy-mail') return copy(FEEDBACK_EMAIL).then(ok => App.toast(ok ? `已复制 ${FEEDBACK_EMAIL}` : `复制失败，邮箱是 ${FEEDBACK_EMAIL}`));
      if (name === 'fb-copy') return copy(result?.text ?? '').then(ok => App.toast(ok ? '已复制文字版，贴到评论区或群里就行' : '复制失败：请在 zip 里的 report.md 里复制'));
    },
  });
})();
