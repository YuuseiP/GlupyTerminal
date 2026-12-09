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
    ['goldLow', '「缺金币」线', '金币低于这个数，分解按省金币的档位', 1e6],
    ['talentLow', '「缺天赋药」线', '天赋药低于这个数，且缺金币时按最省的档位', 1e4],
    ['riceFull', '「米饭买满」线', '免费 + 额外米饭高于这个数，分解前多强化几级换返还', 100],
    ['minSamples', '攻略样本下限', '同款装备在攻略里少于这么多件时，改用同角色 / 定位默认词条', 1],
  ];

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
    if (!s) { artEl.innerHTML = `<header><h2>立绘更新</h2></header><small class="muted">${esc(err)}</small>`; return; }
    const auto = s.mode !== 'manual';
    const state = s.running ? esc('正在刷新（要联网，通常几十秒）…')
      : !s.refreshedAt ? esc('还没有刷新过')
      : `${when(s.refreshedAt)} · ${s.result === 'ok' ? '成功' : '失败'}：${esc(s.message || '')}`;
    artEl.innerHTML = `<header><h2>立绘更新</h2></header>
      <p class="muted">角色和服装立绘来自 BD2DB 公开图鉴，只补还没有的图。新服装没有立绘时，页面会暂时用角色的基础立绘。</p>
      <div class="toolbar" style="margin:8px 0 12px">
        <button class="btn sm ${auto ? 'primary' : 'ghost'}" data-act="art-mode" data-mode="auto">跟随游戏版本更新自动</button>
        <button class="btn sm ${auto ? 'ghost' : 'primary'}" data-act="art-mode" data-mode="manual">手动（只在这里点刷新）</button>
        <button class="btn sm primary" data-act="art-refresh" ${s.running ? 'disabled' : ''}>立即刷新立绘</button>
      </div>
      <ul class="list">
        <li><div class="grow"><div><b>当前游戏版本</b></div><small>${esc(s.gameKey || '没找到游戏目录，先启动一次游戏')}</small></div></li>
        <li><div class="grow"><div><b>上次刷新时的版本</b></div><small>${esc(s.client || '从没刷新过')}${s.stale ? ' · <b>游戏版本已变，立绘还没刷新</b>' : ''}</small></div></li>
        <li><div class="grow"><div><b>刷新状态</b></div><small>${state}</small></div></li>
      </ul>`;
  }
  async function setArtMode(mode) {
    const r = await artPost('/api/art-status', { mode });
    App.toast(r?.ok ? (mode === 'auto' ? '已改为跟随游戏版本更新自动' : '已改为手动') : (r?.error || '本地服务没有响应'));
    loadArt();
  }
  async function refreshArt() {
    const r = await artPost('/api/art-refresh', {});
    if (!r?.ok) { App.toast(r?.error || '本地服务没有响应'); return; }
    App.toast('开始刷新立绘（要联网）');
    await loadArt();
    let tries = 0;
    const timer = setInterval(async () => {
      const s = await loadArt();
      if ((s && !s.running) || ++tries > 150) {
        clearInterval(timer);
        if (s) App.toast(s.result === 'ok' ? '立绘已刷新，按 F5 刷新页面后生效' : '立绘刷新出错：' + (s.message || ''));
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
    launchEl.innerHTML = `<header><h2>启动</h2></header>
      <p class="muted">打开格鲁菲终端时，是否顺带通过官方启动器启动游戏（游戏已在运行时不会重复启动）。改完下次打开终端生效。</p>
      ${on === null ? `<small class="muted">${esc(err)}</small>` : `<div class="toolbar" style="margin:8px 0 0">
        <button class="btn sm ${on ? 'ghost' : 'primary'}" data-act="launch-pref" data-on="0">不自动启动游戏（默认）</button>
        <button class="btn sm ${on ? 'primary' : 'ghost'}" data-act="launch-pref" data-on="1">打开终端时自动启动游戏</button>
      </div>`}`;
  }
  async function setLaunch(on) {
    const r = await artPost('/api/app-prefs', { launchGameOnStart: on });
    App.toast(r?.ok ? (on ? '已开启：下次打开终端时自动启动游戏' : '已关闭：打开终端时不再自动启动游戏') : (r?.error || '本地服务没有响应'));
    loadLaunch();
  }

  App.register('settings', {
    render(el) {
      const s = App.analysis.settings;
      el.innerHTML = `<div class="page-head"><div class="titles"><div class="eyebrow">系统 · 设置</div><h1>设置</h1><p class="lede">这些参数只影响本地分析，保存后立即重算。资源档位的三条线是经验值，攻略没有给出具体数字。</p></div></div>
        <section class="card" id="appearance" style="max-width:920px;margin-bottom:16px"></section>
        <section class="card" id="launch" style="max-width:920px;margin-bottom:16px"></section>
        <section class="card" style="max-width:920px">
          <header><h2>装备分析参数</h2><button class="btn sm ghost more" data-act="reset">恢复默认</button></header>
          ${FIELDS.map(([key, label, help, step]) => `<div class="field"><label for="f-${key}"><b>${label}</b></label>
            <input id="f-${key}" type="number" step="${step}" min="0" value="${s[key]}" data-key="${key}">
            <small>${help}（默认 ${AI.DEFAULTS[key]}）</small></div>`).join('')}
          <div class="toolbar" style="margin:12px 0 0"><button class="btn primary" data-act="save">保存并重算</button></div>
        </section>
        <section class="card" id="art" style="max-width:920px;margin-top:16px"></section>
        <section class="card" style="max-width:920px;margin-top:16px">
          <header><h2>数据</h2></header>
          <ul class="list">
            <li><div class="grow"><div><b>格鲁菲终端版本</b></div><small>${App.status?.version ? esc(App.status.version) : '未知（不是从 格鲁菲终端.exe 打开的）'} · 游戏内助手插件随 tools/snapshot.ps1 安装</small></div></li>
            <li><div class="grow"><div><b>账号快照</b></div><small>captures/account/latest-snapshot.js · 采集器 ${esc(App.snapshot.generator)} · ${when(App.snapshot.capturedAt)}</small></div><button class="btn sm" data-act="open" data-target="account">打开目录</button></li>
            <li><div class="grow"><div><b>攻略装备偏好</b></div><small>captures/guides/gear-prefs.js · ${globalThis.BD2GearPrefs ? `${when(globalThis.BD2GearPrefs.builtAt)} 生成 · ${globalThis.BD2GearPrefs.articles} 篇 / ${globalThis.BD2GearPrefs.battles} 个轴` : '未生成：运行 node tools/gear-prefs.mjs'}</small></div><button class="btn sm" data-act="open" data-target="guides">打开目录</button></li>
            <li><div class="grow"><div><b>本地装备锁</b></div><small>captures/account/gear-locks.json · ${Object.keys(App.locks).length} 件</small></div></li>
            <li><div class="grow"><div><b>游戏日志</b></div><small>BepInEx/LogOutput.log（助手连不上时看这里）</small></div><button class="btn sm" data-act="open" data-target="gamelog">打开</button></li>
          </ul>
        </section>`;
      globalThis.BD2Themes?.mount(el.querySelector('#appearance'));
      artEl = el.querySelector('#art');
      loadArt();
      launchEl = el.querySelector('#launch');
      loadLaunch();
    },
    action(name, act) {
      if (globalThis.BD2Themes?.action(name, act)) return;
      if (name === 'art-mode') return setArtMode(act.dataset.mode);
      if (name === 'art-refresh') return refreshArt();
      if (name === 'launch-pref') return setLaunch(act.dataset.on === '1');
      if (name === 'save') {
        const settings = {};
        for (const input of document.querySelectorAll('#view-settings input[data-key]')) {
          const value = Number(input.value);
          if (Number.isFinite(value) && value >= 0 && value !== AI.DEFAULTS[input.dataset.key]) settings[input.dataset.key] = value;
        }
        App.store.settings = settings;
        App.saveStore();
        App.reanalyze();
        App.toast('已保存并重新分析');
      }
      if (name === 'reset') {
        App.store.settings = {};
        App.saveStore();
        App.reanalyze();
        App.toast('已恢复默认参数');
      }
    },
  });
})();
