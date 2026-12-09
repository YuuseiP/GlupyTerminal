// 主题与背景（ui/themes.js）：三套配色 + 每套主题各自的背景（无 / 游戏预设 / 自己加的图片或视频）
// 选中的主题存在 App.store.theme，每套主题的背景存在 App.store.themeBg[主题 id]（随设置同步到 captures/app-state.json）。
// 自己加的图片 / 视频是文件本体，存在这台电脑的浏览器本地库（IndexedDB），不进账号快照、不同步。
(function () {
  'use strict';
  const esc = value => String(value ?? '').replace(/[&<>"']/g, ch => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[ch]);

  // 配色的变量写在 ui/themes.css；这里只放名字、色块和默认背景
  const THEMES = [
    { id: 'glupy', name: '格鲁菲', note: '原来的深色，琥珀金强调', swatch: ['#0d0f13', '#171a21', '#e2a65a', '#ebe6dc'], bg: { kind: 'none' } },
    { id: 'endfield-dark', name: '终末地 · 深', note: '近黑底 + 点阵，白色胶囊键；黄色只留给选中项和主要动作', swatch: ['#0b0b0b', '#2e2e2e', '#feec00', '#edebec'], bg: { kind: 'none' } },
    { id: 'endfield-light', name: '终末地 · 浅', note: '灰白纸面、深色字；黄色只做记号', swatch: ['#edebec', '#fdfbfc', '#feec00', '#4a4849'], bg: { kind: 'none' } },
  ];
  // 预设背景（任何主题都能选）。目前是空的：终末地 skill 已不再带游戏底图，设置页改成了「浮在糊掉的当前画面上」（skill 的 .ef-page--veil，不给图）。
  // 以后找到合适的图，放进 ui/bg/，在这里加一行：{ id, name, src, kind: 'image' 或 'video', note }，「游戏预设」标签会自动出现。
  const PRESETS = [];
  const MAX_BYTES = 800 * 1024 * 1024;   // 再大的视频就拒绝，免得把浏览器的本地库塞满

  const themeOf = id => THEMES.find(t => t.id === id) ?? THEMES[0];
  const currentTheme = () => themeOf(globalThis.App?.store?.theme).id;
  const bgOf = themeId => {
    const bg = globalThis.App?.store?.themeBg?.[themeId] ?? themeOf(themeId).bg;
    // 存的预设已经不在 PRESETS 里（比如换过预设表）：当作「无」，免得面板和页面对不上
    return bg.kind === 'preset' && !PRESETS.some(p => p.id === bg.ref) ? { ...bg, kind: 'none' } : bg;
  };
  const clamp = (value, lo, hi, fallback) => Number.isFinite(Number(value)) ? Math.min(hi, Math.max(lo, Number(value))) : fallback;
  const fileSize = bytes => (bytes ?? 0) >= 1048576 ? `${(bytes / 1048576).toFixed(1)} MB` : `${Math.max(1, Math.round((bytes ?? 0) / 1024))} KB`;

  // ---------- 自己加的素材：IndexedDB ----------
  const DB_NAME = 'bd2-backgrounds', STORE = 'media';
  let dbPromise = null;
  function openDb() {
    dbPromise ??= new Promise((resolve, reject) => {
      const req = indexedDB.open(DB_NAME, 1);
      req.onupgradeneeded = () => req.result.createObjectStore(STORE);
      req.onsuccess = () => resolve(req.result);
      req.onerror = () => { dbPromise = null; reject(req.error); };
    });
    return dbPromise;
  }
  async function run(mode, makeRequest) {
    const db = await openDb();
    return new Promise((resolve, reject) => {
      const tx = db.transaction(STORE, mode);
      const req = makeRequest(tx.objectStore(STORE));
      tx.oncomplete = () => resolve(req?.result);
      tx.onerror = () => reject(tx.error);
      tx.onabort = () => reject(tx.error);
    });
  }
  const putMedia = (id, blob) => run('readwrite', store => store.put(blob, id));
  const delMedia = id => run('readwrite', store => store.delete(id));
  const getMedia = id => run('readonly', store => store.get(id));

  const urls = new Map();   // 素材 id → blob: 地址（只在本页面里用）
  async function mediaUrl(id) {
    if (urls.has(id)) return urls.get(id);
    const blob = await getMedia(id);
    if (!blob) return null;
    const url = URL.createObjectURL(blob);
    urls.set(id, url);
    return url;
  }
  async function forgetMedia(id) {
    if (!id) return;
    if (urls.has(id)) { URL.revokeObjectURL(urls.get(id)); urls.delete(id); }
    await delMedia(id).catch(() => { });
  }

  // ---------- 应用到页面 ----------
  let token = 0;
  async function apply() {
    const mine = ++token;
    const root = document.documentElement;
    const themeId = currentTheme();
    const bg = bgOf(themeId);
    root.dataset.theme = themeId;
    root.style.setProperty('--bg-dim', String(clamp(bg.dim, 0, 90, 0) / 100));
    root.style.setProperty('--bg-blur', `${clamp(bg.blur, 0, 20, 0)}px`);

    let src = null, kind = null;
    if (bg.kind === 'preset') {
      const preset = PRESETS.find(p => p.id === bg.ref);
      if (preset) { src = preset.src; kind = preset.kind; }
    } else if (bg.kind === 'custom' && bg.ref) {
      src = await mediaUrl(bg.ref).catch(() => null);
      kind = String(bg.mime ?? '').startsWith('video/') ? 'video' : 'image';
    }
    if (mine !== token) return;   // 等待的时候又换了主题或背景，这一次作废

    const layer = document.getElementById('bg');
    if (!src) { delete root.dataset.bg; layer?.replaceChildren(); return; }
    root.dataset.bg = kind;
    const shown = layer?.firstElementChild;
    if (shown && shown.dataset.src === src) return;   // 同一个素材：只改遮罩和模糊，不重开视频
    const el = kind === 'video' ? document.createElement('video') : document.createElement('img');
    el.dataset.src = src;
    el.setAttribute('aria-hidden', 'true');
    el.src = src;
    if (kind === 'video') {
      el.muted = true; el.loop = true; el.autoplay = true; el.playsInline = true; el.preload = 'auto';
      el.play?.().catch(() => { });
    } else {
      el.alt = '';
    }
    layer?.replaceChildren(el);
  }

  // ---------- 改设置（都会立即生效） ----------
  function setTheme(id) {
    App.store.theme = themeOf(id).id;
    App.saveStore();
    apply();
  }
  function setBg(themeId, next) {
    App.store.themeBg = { ...(App.store.themeBg ?? {}), [themeId]: next };
    App.saveStore();
    apply();
  }
  function setMode(themeId, mode) {
    const prev = bgOf(themeId);
    const keep = { dim: prev.dim, blur: prev.blur };
    if (mode === 'preset') {
      if (!PRESETS.length) return;   // 没有预设时这个标签不显示，也不该被点到
      return setBg(themeId, { kind: 'preset', ref: prev.kind === 'preset' && prev.ref ? prev.ref : PRESETS[0].id, ...keep });
    }
    if (mode === 'custom') return setBg(themeId, { kind: 'custom', ref: prev.kind === 'custom' ? prev.ref ?? null : null, mime: prev.mime, name: prev.name, size: prev.size, ...keep });
    return setBg(themeId, { kind: 'none', ...keep });
  }
  async function addCustom(themeId, file) {
    if (!file) return;
    if (!/^(image|video)\//.test(file.type)) { App.toast('只能选图片或视频文件'); return; }
    if (file.size > MAX_BYTES) { App.toast('这个文件太大了（超过 800 MB），换一个小一点的'); return; }
    const id = `bg-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 7)}`;
    try {
      await putMedia(id, file);
    } catch {
      App.toast('存不下这个素材：这台电脑的浏览器本地库不可用或已满');
      return;
    }
    const prev = bgOf(themeId);
    if (prev.kind === 'custom' && prev.ref && prev.ref !== id) await forgetMedia(prev.ref);
    setBg(themeId, { kind: 'custom', ref: id, name: file.name, mime: file.type, size: file.size, dim: prev.dim ?? 30, blur: prev.blur ?? 0 });
    App.toast(`已设为「${themeOf(themeId).name}」的背景`);
  }
  async function clearCustom(themeId) {
    const prev = bgOf(themeId);
    if (prev.kind === 'custom' && prev.ref) await forgetMedia(prev.ref);
    setBg(themeId, { kind: 'none', dim: prev.dim, blur: prev.blur });
    App.toast('已删除这个素材');
  }

  // ---------- 设置页的面板 ----------
  let host = null;   // 面板所在的容器（设置页每次渲染都会重新挂上）
  const MODES = [['none', '无'], ['preset', '游戏预设'], ['custom', '自己的图片 / 视频']];
  function panelHtml() {
    const themeId = currentTheme();
    const theme = themeOf(themeId);
    const bg = bgOf(themeId);
    const dim = clamp(bg.dim, 0, 90, 0);
    const blur = clamp(bg.blur, 0, 20, 0);
    const mode = bg.kind === 'custom' ? 'custom' : (bg.kind === 'preset' && PRESETS.length) ? 'preset' : 'none';
    const fileInput = '<input type="file" accept="image/*,video/*" data-bg-file hidden>';
    let body = '';
    if (mode === 'preset') {
      body = `<div class="bg-presets">${PRESETS.map(p => `<button class="bg-tile${bg.ref === p.id ? ' on' : ''}" data-act="bg-preset" data-ref="${esc(p.id)}" aria-pressed="${bg.ref === p.id}">
        <img src="${esc(p.src)}" alt="">
        <span><b>${esc(p.name)}</b><br><small>${esc(p.note)}</small></span></button>`).join('')}</div>`;
    } else if (mode === 'custom') {
      body = bg.ref
        ? `<div class="bg-custom"><span>当前：<b>${esc(bg.name ?? '自己的素材')}</b> <small>${bg.mime?.startsWith('video/') ? '视频' : '图片'} · ${fileSize(bg.size)}</small></span>
           <label class="btn sm">换一个${fileInput}</label><button class="btn sm danger" data-act="bg-clear">删除这个素材</button></div>
           <small class="muted">素材只存在这台电脑的浏览器本地库里，不进账号快照；换了电脑或清了浏览器数据就要重新添加。</small>`
        : `<div class="bg-custom"><label class="btn primary sm">选择图片或视频…${fileInput}</label>
           <small class="muted">图片或视频（mp4 / webm 等）都可以，最大 800 MB。视频会静音循环播放。</small></div>`;
    }
    return `<header><h2>主题与背景</h2><span class="muted">只影响这台电脑上的界面</span></header>
      <div class="th-grid">${THEMES.map(t => `<button class="th-card${t.id === themeId ? ' on' : ''}" data-act="theme" data-theme-id="${esc(t.id)}" aria-pressed="${t.id === themeId}">
        <span class="th-sw">${t.swatch.map(c => `<i style="background:${esc(c)}"></i>`).join('')}</span>
        <b>${esc(t.name)}</b><small>${esc(t.note)}</small></button>`).join('')}</div>
      <h3>「${esc(theme.name)}」的背景</h3>
      <div class="seg bg-tabs">${MODES.filter(([key]) => key !== 'preset' || PRESETS.length).map(([key, label]) => `<button data-act="bg-mode" data-mode="${key}" class="${mode === key ? 'on' : ''}" aria-pressed="${mode === key}">${label}</button>`).join('')}</div>
      ${body}
      <div class="bg-levels">
        <label>遮罩 <input type="range" min="0" max="90" step="5" value="${dim}" data-bg-level="dim"><output>${dim}%</output></label>
        <label>模糊 <input type="range" min="0" max="20" step="1" value="${blur}" data-bg-level="blur"><output>${blur}px</output></label>
      </div>
      <p class="note">背景是视频时会一直播放，比图片多占一点 CPU 和显卡；选「无」就停下来。</p>`;
  }
  function mount(el) {
    host = el ?? host;
    if (!host) return;
    host.innerHTML = panelHtml();
    host.querySelector('[data-bg-file]')?.addEventListener('change', async event => {
      const file = event.target.files?.[0];
      event.target.value = '';
      if (file) { await addCustom(currentTheme(), file); mount(); }
    });
    for (const input of host.querySelectorAll('[data-bg-level]')) {
      input.addEventListener('input', () => {
        const themeId = currentTheme();
        const key = input.dataset.bgLevel;
        input.nextElementSibling.textContent = key === 'dim' ? `${input.value}%` : `${input.value}px`;
        setBg(themeId, { ...bgOf(themeId), [key]: Number(input.value) });   // 拖动时不重画面板，免得滑块跟着被换掉
      });
    }
  }
  // 设置页里的点击：返回 true 表示这个动作归外观面板管
  function action(name, act) {
    const themeId = currentTheme();
    if (name === 'theme') { setTheme(act.dataset.themeId); mount(); return true; }
    if (name === 'bg-mode') { setMode(themeId, act.dataset.mode); mount(); return true; }
    if (name === 'bg-preset') { setBg(themeId, { ...bgOf(themeId), kind: 'preset', ref: act.dataset.ref }); mount(); return true; }
    if (name === 'bg-clear') { clearCustom(themeId).then(() => mount()); return true; }
    return false;
  }

  globalThis.BD2Themes = { THEMES, PRESETS, apply, setTheme, mount, action, currentTheme };
})();
