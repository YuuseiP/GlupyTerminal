// 设置页：分析参数、版本与数据目录
(function () {
  'use strict';
  const h = App.h;
  const { esc, when } = h;
  const AI = globalThis.BD2GearAI;
  const FIELDS = [
    ['monsterCount', '魔兽常规人数', '活动魔兽最多上场人数；按近期魔兽轴出场频次取这么多人，各备物抗 / 魔抗一套', 1],
    ['doomCount', '末日之书上场人数', '末日之书上场 20 人；支援 bonus 另按全员计算', 1],
    ['doomSpare', '末日垫位件数', '末日之书里没穿上的 SR 以上通用装备，每部位按装备分留这么多件给以后的新角色（只留不投入，超出的才分解）', 1],
    ['refineCap', '精炼目标上限', '一键精炼最多精到几分（18 = B/B/S）；毕业面板要求更高也只精到这里，要求更低按面板；填 0 完全跟毕业面板', 1],
    ['washBudgetShare', '洗词条水晶上限', '本期最多计划花掉现有精炼水晶的比例（0–1）', .05],
    ['goldLow', '「缺金币」线', '决定分解前先强化到几级：金币不低于这个数就多强化几级换返还，低于它按省金币的档位。wiki 没写多少算缺，默认 5,000 万是估的', 1e6],
    ['talentLow', '「缺天赋神药」线', '金币已经低于上面那条线时才看：天赋神药也低于这个数，按两样都缺的档位。默认 50 万也是估的', 1e4],
    ['minSamples', '攻略样本下限', '同款装备在攻略里少于这么多件时，改用同角色 / 定位默认词条', 1],
  ];

  // 设置行：标签 + 一句小字、控件、最右问号放长说明
  const hp = t => (t ? `<span class="help" title="${esc(t)}">?</span>` : '<span></span>');
  const frow = (label, small, ctl, help = '', cls = '') => `<div class="frow${cls ? ' ' + cls : ''}"><div class="f-label">${label}${small ? `<small>${small}</small>` : ''}</div><div class="f-ctl">${ctl}</div>${hp(help)}</div>`;
  const fhead = (title, sub = '', tools = '') => `<header><h3>${title}</h3>${sub ? `<small>${sub}</small>` : ''}${tools ? `<span class="sec-tools">${tools}</span>` : ''}</header>`;
  const text = t => `<span class="muted">${t}</span>`;

  // ---- 立绘更新卡片：接口 /api/art-status、/api/art-refresh 由 tools/app/LocalServer.cs 提供 ----
  let artEl = null;
  const artPost = (url, body) => fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json()).catch(() => null);
  async function loadArt() {
    if (!artEl) return null;
    let s = null, err = '';
    try {
      const r = await fetch('/api/art-status', { cache: 'no-store' });
      if (r.ok) s = await r.json(); else err = '这个功能需要重开一次「格鲁菲终端.exe」才有';
    } catch { err = '本地服务没有响应'; }
    paintArt(s, err);
    return s;
  }
  function paintArt(s, err) {
    if (!artEl) return;
    if (!s) { artEl.innerHTML = `${fhead('立绘更新', '角色和服装立绘，只补还没有的图')}<div class="empty">${esc(err)}</div>`; return; }
    const auto = s.mode !== 'manual';
    const state = s.running ? esc('正在刷新（要联网，通常几十秒）…')
      : !s.refreshedAt ? esc('还没有刷新过')
      : `${when(s.refreshedAt)} · ${s.result === 'ok' ? '成功' : '失败'}：${esc(s.message || '')}`;
    artEl.innerHTML = `${fhead('立绘更新', '角色和服装立绘，只补还没有的图', `<button class="btn sm primary" data-act="art-refresh" ${s.running ? 'disabled' : ''}>立即刷新立绘</button>`)}
      ${frow('更新方式', '自动跟随游戏版本，或只在这里手动刷新', `<button class="btn sm ${auto ? 'primary' : 'ghost'}" data-act="art-mode" data-mode="auto">跟随游戏版本更新自动</button>
        <button class="btn sm ${auto ? 'ghost' : 'primary'}" data-act="art-mode" data-mode="manual">手动（只在这里点刷新）</button>`, '立绘来自 BD2DB 公开图鉴，只补还没有的图。新服装没有立绘时，页面会暂时用角色的基础立绘。')}
      ${frow('当前游戏版本', '', text(esc(s.gameKey || '没找到游戏目录，先启动一次游戏')))}
      ${frow('上次刷新时的版本', '', `${text(esc(s.client || '从没刷新过'))}${s.stale ? ' <span class="tag warn">游戏版本已变，立绘还没刷新</span>' : ''}`)}
      ${frow('刷新状态', '', `${text(state)}${!s.running && s.result === 'error' ? App.scriptErrorDetail(s) : ''}`)}`;
  }
  async function setArtMode(mode) {
    const r = await artPost('/api/art-status', { mode });
    App.toast(r?.ok ? (mode === 'auto' ? '已改为跟随游戏版本更新自动' : '已改为手动') : (r?.error || '本地服务没有响应'));
    loadArt();
  }
  async function refreshArt() {
    const r = await artPost('/api/art-refresh', {});
    if (!r?.ok) { App.showScriptError('立绘刷新没能开始', { error: r?.error || '本地服务没有响应' }); loadArt(); return; }
    App.toast('开始刷新立绘（要联网）');
    await loadArt();
    let tries = 0;
    const timer = setInterval(async () => {
      const s = await loadArt();
      if ((s && !s.running) || ++tries > 150) {
        clearInterval(timer);
        if (s?.result === 'ok') App.toast('立绘已刷新，按 F5 刷新页面后生效');
        else if (s) App.showScriptError('立绘刷新失败', s);   // 弹出完整报错：原因、退出码、输出末尾、日志路径
      }
    }, 2000);
  }

  // ---- 启动卡片：接口 /api/app-prefs 由 tools/app/LocalServer.cs 提供，存在 captures/app-prefs.json，默认关 ----
  let launchEl = null;
  async function loadLaunch() {
    if (!launchEl) return;
    let on = null, err = '';
    try {
      const r = await fetch('/api/app-prefs', { cache: 'no-store' });
      if (r.ok) on = !!(await r.json()).launchGameOnStart; else err = '这个功能需要重开一次「格鲁菲终端.exe」才有';
    } catch { err = '本地服务没有响应'; }
    launchEl.innerHTML = `${fhead('启动', '打开终端时是否顺带启动游戏')}
      ${on === null ? `<div class="empty">${esc(err)}</div>` : frow('打开终端时启动游戏', '改完下次打开终端生效', `<button class="btn sm ${on ? 'ghost' : 'primary'}" data-act="launch-pref" data-on="0">不自动启动游戏（默认）</button>
        <button class="btn sm ${on ? 'primary' : 'ghost'}" data-act="launch-pref" data-on="1">打开终端时自动启动游戏</button>`, '通过官方启动器启动游戏；游戏已在运行时不会重复启动。')}`;
  }
  async function setLaunch(on) {
    const r = await artPost('/api/app-prefs', { launchGameOnStart: on });
    App.toast(r?.ok ? (on ? '已开启：下次打开终端时自动启动游戏' : '已关闭：打开终端时不再自动启动游戏') : (r?.error || '本地服务没有响应'));
    loadLaunch();
  }

  // ---- 自动更新卡片：接口 /api/update 由 tools/app/Updater.cs 提供，设置存 captures/app-prefs.json 的 updateMode（默认 auto） ----
  let updEl = null, updTimer = null;
  const UPD_STATE = { idle: '还没检查过（终端启动约 20 秒后自动检查）', checking: '正在检查…', available: '有新版本', downloading: '正在下载…', ready: '已下载好，等待安装', uptodate: '已是最新版本', error: '出错' };
  const mb = n => (n / 1048576).toFixed(1);
  async function loadUpdate() {
    if (!updEl) return null;
    let s = null, err = '';
    try {
      const r = await fetch('/api/update', { cache: 'no-store' });
      if (r.ok) s = await r.json(); else err = '这个功能要终端 0.0.5 以上：关掉终端（托盘右键「退出」）重开一次';
    } catch { err = '本地服务没有响应'; }
    paintUpdate(s, err);
    clearTimeout(updTimer);   // 检查 / 下载中每 2 秒刷新一次
    if (s && (s.busy || s.state === 'checking' || s.state === 'downloading') && updEl.isConnected) updTimer = setTimeout(loadUpdate, 2000);
    return s;
  }
  function paintUpdate(s, err) {
    if (!updEl) return;
    if (!s) { updEl.innerHTML = `${fhead('自动更新', '检查、下载、安装新版本')}<div class="empty">${esc(err)}</div>`; return; }
    const auto = s.mode === 'auto' && !s.dev;
    const busy = s.busy || s.state === 'checking' || s.state === 'downloading';
    const state = s.state === 'downloading' ? `正在下载 ${esc(s.latest)}…${s.total > 0 ? ` ${Math.round(s.done / s.total * 100)}%（${mb(s.done)} / ${mb(s.total)} MB）` : ''}`
      : s.staged ? `新版本 ${esc(s.staged)} 已下载好、哈希核对一致。${auto ? '终端缩到托盘且游戏没开时会自动重启安装，托盘「退出」或下次打开终端时也会先装好' : '点右上角的「立即重启并更新」安装'}`
      : s.state === 'available' ? `有新版本 ${esc(s.latest)}${s.dev ? '（开发目录：用 git 更新）' : '，点「下载新版本」'}`
      : s.state === 'error' ? `<b>出错</b>：${esc(s.error)}`
      : esc(UPD_STATE[s.state] || s.state);
    const plugin = (s.dirRestart ? `<b>重启游戏后生效</b>：${esc(s.dirRestart)}<br>` : '') + (s.dev ? '开发目录不自动安装 / 替换（插件由开发者自己编译、用 install-plugin.ps1 装）；快照目录仍按「正在运行的终端」接管'
      : s.pluginPending ? `<b>等游戏关掉</b>：${esc(s.pluginPending)}`
      : s.plugin ? `${when(s.plugin.at)} · ${s.plugin.ok ? '' : '<b>没装好</b>：'}${esc(s.plugin.message)}` : '还没核对过（终端启动约 5 秒后核对）');
    const last = s.lastApply ? `${when(s.lastApply.at)} · ${esc(s.lastApply.from)} → ${esc(s.lastApply.to)} · ${s.lastApply.ok ? '成功' : '<b>失败</b>'}：${esc(s.lastApply.message)}` : '还没有自动更新过';
    const tools = `<button class="btn sm" data-act="upd-check" ${busy ? 'disabled' : ''}>立即检查</button>
      ${s.releaseUrl ? `<a class="btn sm ghost" href="${esc(s.releaseUrl)}" target="_blank" rel="noopener">打开发布页</a>` : ''}
      ${!s.dev && !s.staged && s.state === 'available' ? `<button class="btn sm primary" data-act="upd-download" ${busy ? 'disabled' : ''}>下载新版本 ${esc(s.latest)}</button>` : ''}
      ${!s.dev && s.staged ? `<button class="btn sm primary" data-act="upd-apply">立即重启并更新到 ${esc(s.staged)}</button>` : ''}`;
    updEl.innerHTML = `${fhead('自动更新', '定期到 GitHub 发布页检查新版本', tools)}
      ${s.dev ? frow('开发目录', '只检查、提示', '<span class="tag info">有 .git</span>', '这是开发目录（有 .git）：只检查、提示，不自动下载和覆盖文件，插件也不自动替换。') : ''}
      ${frow('更新方式', '自动下载安装 / 只提示 / 关闭', `<button class="btn sm ${s.mode === 'auto' ? 'primary' : 'ghost'}" data-act="upd-mode" data-mode="auto">自动下载并安装（默认）</button>
        <button class="btn sm ${s.mode === 'notify' ? 'primary' : 'ghost'}" data-act="upd-mode" data-mode="notify">只提示，不自动安装</button>
        <button class="btn sm ${s.mode === 'off' ? 'primary' : 'ghost'}" data-act="upd-mode" data-mode="off">关闭（不检查）</button>`, '终端启动约 20 秒后查一次，之后每 6 小时；游戏更新导致助手停用时每 30 分钟。新版本下载后先核对 SHA-256，终端退出时再覆盖文件：快照、设置和计划都在 captures 文件夹里，不会动；被换掉的旧文件留有备份，中途出错整批还原。新版本带来的游戏内助手插件（AccountSnapshot.dll）会自动换进游戏：游戏开着就等关掉再换，旧插件先备份。')}
      ${s.dev ? '' : frow('自动安装游戏内助手', '缺 BepInEx / 插件时自动装', `<button class="btn sm ${s.autoInstall !== false ? 'primary' : 'ghost'}" data-act="upd-autoinstall" data-on="1">自动安装游戏内助手（默认）</button>
        <button class="btn sm ${s.autoInstall === false ? 'primary' : 'ghost'}" data-act="upd-autoinstall" data-on="0">不自动安装，只提示</button>`, '终端每次启动时检查游戏目录，缺 BepInEx 5.4.22 就用终端自带的那份装上，缺助手插件就复制进去，并打开 BepInEx.cfg 的 HideManagerGameObject、把快照目录指向本终端。游戏开着就等关掉再装。快照目录归正在运行的终端：原来指向的终端没在运行（旧文件夹没删、新版解压到别处时常见）就改成本终端，之后每分钟再核对一次；游戏开着时改的，要重启游戏才生效（状态栏会提示）。关掉这个开关后，缺了也不装，只在状态栏提示（可以运行 install-plugin.cmd 手动装）。')}
      ${frow('当前版本', '', text(esc(s.current)))}
      ${frow('最新版本', '', text(`${s.latest ? esc(s.latest) : '还没查到'}${s.checkedAt ? ` · ${when(s.checkedAt)}检查` : ''}`))}
      ${frow('状态', '', text(state))}
      ${frow('游戏内助手', 'BepInEx + 插件', text(plugin))}
      ${frow('上次自动更新', '', text(last))}
      ${s.notes && s.latest && s.latest !== s.current ? `<div class="frow"><div class="f-label">${esc(s.latest)} 更新内容</div><div class="f-ctl"><details><summary>展开</summary><pre class="upd-notes">${esc(s.notes)}</pre></details></div><span></span></div>` : ''}`;
  }
  async function updPost(body, okText) {
    const r = await artPost('/api/update', body);
    App.toast(r?.ok ? okText : (r?.error || '本地服务没有响应'));
    setTimeout(loadUpdate, 400);
    return r?.ok;
  }

  App.register('settings', {
    needsData: false,   // 新装还没快照时也要能打开（「自动安装游戏内助手」开关和安装结果在这里）
    render(el) {
      const s = App.analysis?.settings ?? { ...AI.DEFAULTS, ...(App.store?.settings ?? {}) };
      el.innerHTML = `<div class="ph"><div class="ph-titles"><h1>设置</h1><p class="ph-sub">外观、启动、更新和装备分析参数；分析参数只影响本地分析，保存后立即重算。</p></div>
        <div class="ph-actions"><button class="btn" data-act="reset">恢复默认</button><button class="btn primary" data-act="save">保存并重算</button></div></div>
        <div class="layout single"><div class="layout-main">
        <section class="sec" id="appearance"></section>
        <section class="fgroup" id="launch"></section>
        <section class="fgroup" id="update"></section>
        <section class="fgroup">
          ${fhead('装备分析参数', '资源档位的两条线是经验值，攻略没有给出具体数字')}
          ${FIELDS.map(([key, label, help, step]) => frow(`<label for="f-${key}">${label}</label>`, `默认 ${AI.DEFAULTS[key]}`, `<input id="f-${key}" class="w6" type="number" step="${step}" min="0" value="${s[key]}" data-key="${key}">`, help)).join('')}
        </section>
        <section class="fgroup" id="art"></section>
        <section class="fgroup">
          ${fhead('数据', '版本、快照和日志的位置')}
          ${frow('格鲁菲终端版本', '游戏内助手由终端启动时自动安装、随自动更新替换', text(App.status?.version ? esc(App.status.version) : '未知（不是从 格鲁菲终端.exe 打开的）'))}
          ${frow('账号快照', 'captures/account/latest-snapshot.js', `${text(App.snapshot ? `采集器 ${esc(App.snapshot.generator)} · ${when(App.snapshot.capturedAt)}` : '还没有快照（启动游戏进到大厅后自动出现）')} <button class="btn sm" data-act="open" data-target="account">打开目录</button>`)}
          ${frow('攻略装备偏好', 'captures/guides/gear-prefs.js', `${text(globalThis.BD2GearPrefs ? `${when(globalThis.BD2GearPrefs.builtAt)} 生成 · ${globalThis.BD2GearPrefs.articles} 篇 / ${globalThis.BD2GearPrefs.battles} 个轴` : '未生成：运行 node tools/gear-prefs.mjs')} <button class="btn sm" data-act="open" data-target="guides">打开目录</button>`)}
          ${frow('本地装备锁', 'captures/account/gear-locks.json', text(`${Object.keys(App.locks ?? {}).length} 件`))}
          ${frow('游戏日志', 'BepInEx/LogOutput.log', `${text('助手连不上时看这里')} <button class="btn sm" data-act="open" data-target="gamelog">打开</button>`)}
        </section>
        </div></div>`;
      globalThis.BD2Themes?.mount(el.querySelector('#appearance'));
      artEl = el.querySelector('#art');
      loadArt();
      launchEl = el.querySelector('#launch');
      loadLaunch();
      updEl = el.querySelector('#update');
      loadUpdate();
    },
    action(name, act) {
      if (globalThis.BD2Themes?.action(name, act)) return;
      if (name === 'art-mode') return setArtMode(act.dataset.mode);
      if (name === 'art-refresh') return refreshArt();
      if (name === 'launch-pref') return setLaunch(act.dataset.on === '1');
      if (name === 'upd-mode') {
        const mode = act.dataset.mode;
        return updPost({ mode }, mode === 'auto' ? '已改为自动下载并安装新版本' : mode === 'notify' ? '已改为只提示：有新版本时在这里点下载、安装' : '已关闭自动更新：不再检查');
      }
      if (name === 'upd-autoinstall') {
        const on = act.dataset.on === '1';
        setTimeout(loadUpdate, 5000);   // 改完终端马上重新核对一次（约 2～4 秒），再刷新一次看结果
        return updPost({ autoInstall: on }, on ? '已打开：缺 BepInEx / 助手插件时自动装（马上核对一次）' : '已关闭：缺了也不装，只在状态栏提示');
      }
      if (name === 'upd-check') return updPost({ action: 'check' }, '正在检查更新…');
      if (name === 'upd-download') return updPost({ action: 'download' }, '开始下载新版本…');
      if (name === 'upd-apply') return App.applyUpdate();
      if (name === 'save') {
        const settings = {};
        for (const input of document.querySelectorAll('#view-settings input[data-key]')) {
          const value = Number(input.value);
          if (Number.isFinite(value) && value >= 0 && value !== AI.DEFAULTS[input.dataset.key]) settings[input.dataset.key] = value;
        }
        App.store.settings = settings;
        App.saveStore();
        if (App.snapshot) App.reanalyze(); else App.invalidate();
        App.toast(App.snapshot ? '已保存并重新分析' : '已保存，有快照后按新参数分析');
      }
      if (name === 'reset') {
        App.store.settings = {};
        App.saveStore();
        if (App.snapshot) App.reanalyze(); else App.invalidate();
        App.toast('已恢复默认参数');
      }
    },
  });
})();
