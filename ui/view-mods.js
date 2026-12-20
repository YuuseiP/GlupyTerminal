// 「MOD 设置」页：中文管理游戏 BepInEx/config 下所有插件的设置（读写走 /api/modcfg，解析 / 改写在 bd2-modcfg.js，翻译在 ui/modcfg-zh.js）。
// BepInEx 只在游戏启动时读配置，所以改动都是「下次启动生效」；游戏运行时如果又在 F8 窗口里改设置，游戏会用内存里的值整份重写文件。
(function () {
  'use strict';
  const h = App.h;
  const { esc } = h;
  const M = globalThis.BD2ModCfg;
  const ZH = globalThis.BD2ModCfgZh ?? { values: {}, valueRules: [], plugins: {}, sections: {}, entries: {}, names: {} };
  const NUMERIC = /^(Int32|Int64|Int16|Byte|UInt32|Single|Double|Decimal)$/;

  const state = { data: null, error: '', loading: false, files: [], pending: new Map(), query: '', onlyChanged: false, closed: new Set(), opened: new Set(), saving: false };

  // ---------- 数据 ----------
  async function load() {
    state.loading = true;
    try {
      const data = await fetch('/api/modcfg').then(r => r.json());
      if (!data.ok) { state.error = data.error || '读取失败'; state.data = null; state.files = []; return; }
      state.error = '';
      state.data = data;
      const loaded = data.loaded ? new Set(data.loaded) : null;
      state.files = data.files.map(f => {
        const parsed = M.parse(f.text, f.name);
        const plugin = ZH.plugins[parsed.guid] ?? {};
        return { ...f, parsed, plugin, unloaded: !!(loaded && parsed.plugin && !loaded.has(parsed.plugin)) };
      }).sort((a, b) => rank(a) - rank(b) || a.name.localeCompare(b.name));
      // 文件变了（重新读取 / 保存后）就丢掉对不上的待保存改动
      for (const [id, change] of state.pending) {
        const file = state.files.find(f => f.name === change.file);
        const entry = file?.parsed.entries.find(e => e.line === change.line && e.key === change.key);
        if (!entry || entry.value === change.value) state.pending.delete(id);
      }
    } catch {
      state.error = '本地服务没有响应（不是从 格鲁菲终端.exe 打开的，或服务版本太旧）';
    } finally {
      state.loading = false;
    }
  }
  // 排序：本项目插件、BDX 系列、其他插件、未加载的残留、BepInEx 加载器
  function rank(file) {
    if (file.parsed.guid === 'BepInEx') return 9;
    if (file.unloaded) return 8;
    if (file.parsed.guid === 'local.browndust.snapshot') return 0;
    if (file.parsed.guid.startsWith('lynesth.')) return 1;
    return 2;
  }

  // ---------- 翻译 ----------
  const entryId = (file, entry) => `${file.name}:${entry.line}`;
  const zhEntry = (file, entry) => ZH.entries[`${file.parsed.guid}|${entry.section}|${entry.key}`] ?? {};
  function entryName(file, entry) {
    const zh = zhEntry(file, entry);
    if (zh.name) return zh.name;
    if (file.parsed.guid === 'lynesth.bd2.selectivetitlecall' && ZH.names[entry.key]) return ZH.names[entry.key];
    return entry.key;
  }
  const sectionName = (file, name) => ZH.sections[`${file.parsed.guid}|${name}`] ?? (name || '基础');
  const pluginName = file => file.plugin.name ?? file.parsed.plugin ?? file.name;
  function valueName(file, entry, value) {
    if (entry.type === 'Boolean') return { true: '开', false: '关' }[String(value).toLowerCase()] ?? value;
    const zh = zhEntry(file, entry);
    let text = zh.values?.[value] ?? ZH.values[value];
    if (text == null) {
      text = value;
      for (const [pattern, to] of ZH.valueRules) text = text.replace(pattern, to);
    }
    return text;
  }
  const valueLabel = (file, entry, value) => { const zh = valueName(file, entry, value); return zh === value ? value : `${zh}（${value}）`; };

  const currentValue = (file, entry) => state.pending.get(entryId(file, entry))?.value ?? entry.value;
  const changedFromDefault = (file, entry) => entry.def != null && currentValue(file, entry) !== entry.def;
  const isYesNo = entry => entry.values?.length === 2 && entry.values.includes('Yes') && entry.values.includes('No');
  const locked = entry => entry.values?.length === 1;  // BDX 赞助者功能：可选值只有一个

  // ---------- 渲染 ----------
  function control(file, entry) {
    const zh = zhEntry(file, entry);
    const value = currentValue(file, entry);
    const id = entryId(file, entry);
    const data = `data-id="${esc(id)}"`;
    if (zh.readonly || zh.action || locked(entry)) {
      const note = zh.action ? '一次性操作：请在游戏内 F8 窗口里点' : locked(entry) ? '需赞助解锁' : '只读';
      return `<span class="mod-ro">${esc(valueLabel(file, entry, value))}</span><small class="faint">${note}</small>`;
    }
    if (entry.type === 'Boolean' || isYesNo(entry)) {
      const on = entry.type === 'Boolean' ? value.toLowerCase() === 'true' : value === 'Yes';
      return `<input type="checkbox" class="sw" ${data} data-kind="${entry.type === 'Boolean' ? 'bool' : 'yesno'}" aria-label="${on ? '开' : '关'}" ${on ? 'checked' : ''}>`;
    }
    if (entry.values?.length && entry.flags) {
      const set = new Set(value.split(',').map(v => v.trim()));
      return `<div class="mod-flags">${entry.values.filter(v => v !== 'None' && v !== 'All').map(v => `<label><input type="checkbox" ${data} data-kind="flag" value="${esc(v)}" ${set.has(v) || set.has('All') ? 'checked' : ''}>${esc(valueName(file, entry, v))}</label>`).join('')}</div>`;
    }
    if (entry.values?.length && entry.values.length <= 60) {
      const options = entry.values.includes(value) ? entry.values : [value, ...entry.values];
      return `<select ${data} data-kind="text">${options.map(v => `<option value="${esc(v)}" ${v === value ? 'selected' : ''}>${esc(valueLabel(file, entry, v))}</option>`).join('')}</select>`;
    }
    if (entry.values?.length) return `<input ${data} data-kind="text" list="mod-keycodes" value="${esc(value)}" spellcheck="false" placeholder="如 F10、Insert">`;
    if (NUMERIC.test(entry.type)) {
      const [min, max] = entry.range ?? [];
      return `<input type="number" ${data} data-kind="text" value="${esc(value)}" ${min != null ? `min="${min}" max="${max}"` : ''} step="${/^(Single|Double|Decimal)$/.test(entry.type) ? 'any' : 1}">`;
    }
    const hint = entry.type === 'KeyboardShortcut' ? 'placeholder="如 F8、LeftControl + F8"' : '';
    return `<input ${data} data-kind="text" value="${esc(value)}" spellcheck="false" ${hint}>`;
  }

  function row(file, entry) {
    const zh = zhEntry(file, entry);
    const name = entryName(file, entry);
    const desc = zh.desc ?? entry.desc;
    const pending = state.pending.has(entryId(file, entry));
    const changed = changedFromDefault(file, entry);
    const range = entry.range ? ` · 范围 ${entry.range[0]} ~ ${entry.range[1]}` : '';
    const defText = entry.def == null ? '' : valueName(file, entry, entry.def) || '（空）';
    const def = entry.def != null ? `<span title="${esc(defText)}">默认 ${esc(defText.length > 28 ? `${defText.slice(0, 12)}…${defText.slice(-12)}` : defText)}</span>${range}` : '';
    const reset = changed && !zh.readonly && !zh.action && !locked(entry) ? `<button class="btn sm ghost" data-act="mod-default" data-id="${esc(entryId(file, entry))}">恢复默认</button>` : '';
    const longDesc = desc && (desc.length > 36 || desc.includes('\n'));
    const small = desc && !longDesc ? esc(desc) : '';
    const help = longDesc ? `<span class="help" title="${esc(desc)}">?</span>` : '<span></span>';
    const keyNote = name !== entry.key ? `<span class="faint mkey">${esc(entry.key)}</span>` : '';
    return `<div class="frow mrow${pending ? ' pending' : changed ? ' changed' : ''}">
      <div class="f-label">${esc(name)}${keyNote}${small ? `<small>${small}</small>` : ''}</div>
      <div class="f-ctl">${control(file, entry)}${def ? `<small class="faint mdef">${def}</small>` : ''}${pending ? '<span class="tag warn">未保存</span>' : changed ? '<span class="tag info">已改</span>' : ''}${reset}</div>
      ${help}
    </div>`;
  }

  function matches(file, section, entry, query) {
    if (!query) return true;
    const zh = zhEntry(file, entry);
    return [entryName(file, entry), entry.key, zh.desc, entry.desc, section.name, sectionName(file, section.name)].some(t => t && String(t).toLowerCase().includes(query));
  }

  function card(file) {
    const query = state.query.trim().toLowerCase();
    const pluginHit = query && [pluginName(file), file.parsed.plugin, file.parsed.guid].some(t => t && t.toLowerCase().includes(query));
    let shown = 0, changed = 0;
    const sections = file.parsed.sections.map(section => {
      const live = section.entries.filter(e => !e.orphan);
      changed += live.filter(e => changedFromDefault(file, e)).length;
      const rows = live.filter(e => (pluginHit || matches(file, section, e, query)) && (!state.onlyChanged || changedFromDefault(file, e) || state.pending.has(entryId(file, e))));
      shown += rows.length;
      if (!rows.length) return '';
      const zhName = sectionName(file, section.name);
      return `<div class="sec-sub">${esc(zhName)}${zhName !== section.name && section.name ? ` <small class="faint">${esc(section.name)}</small>` : ''}</div>${rows.map(e => row(file, e)).join('')}`;
    }).join('');
    const orphans = file.parsed.orphans;
    if (!shown && (query || state.onlyChanged)) return '';
    const filtering = !!(query || state.onlyChanged);
    const open = filtering || state.opened.has(file.name) || (!state.closed.has(file.name) && !file.plugin.adv && !file.unloaded);
    const tags = [
      file.unloaded ? '<span class="tag warn" title="上次启动游戏时 BepInEx 日志里没有加载它：插件可能已卸载，这份配置不起作用">未加载</span>' : '',
      changed ? `<span class="tag info">${changed} 项改过默认值</span>` : '',
      orphans.length ? `<span class="tag">${orphans.length} 条残留</span>` : '',
    ].join('');
    return `<details class="fgroup mod" data-file="${esc(file.name)}" ${open ? 'open' : ''}>
      <summary><h3>${esc(pluginName(file))}</h3><small>${esc(file.parsed.plugin || file.name)}${file.parsed.version ? ` v${esc(file.parsed.version)}` : ''}${file.plugin.desc ? ` · ${esc(file.plugin.desc)}` : ''}</small>${tags}</summary>
      ${file.unloaded ? '<div class="alert warn"><b>未加载</b><span>上次启动游戏时没有加载这个插件（BepInEx 日志里没有它），改这里不会有任何效果。确认不用了可以到配置目录里删掉这份文件。</span></div>' : ''}
      ${sections || '<div class="empty">没有可改的选项</div>'}
      ${orphans.length && !filtering ? `<details class="mod-orphan"><summary>${orphans.length} 条残留：插件已经不读这些键，改了不会生效</summary>
        <ul class="list mod-orphans">${orphans.map(e => `<li><div class="grow"><div><span class="faint">[${esc(e.section)}]</span> ${esc(e.key)} = <b>${esc(e.value)}</b></div></div></li>`).join('')}</ul>
        <div class="mod-orphan-tools"><button class="btn sm" data-act="mod-clean" data-file="${esc(file.name)}">清理这份文件的残留</button><small class="muted">清理前会自动备份原文件</small></div>
      </details>` : ''}
    </details>`;
  }

  function render(el) {
    if (!el.dataset.bound) bind(el);
    const head = (sub, actions = '') => `<div class="ph"><div class="ph-titles"><h1>MOD 设置</h1><p class="ph-sub">${sub}</p></div><div class="ph-actions">${actions}</div></div>`;
    if (state.error) {
      el.innerHTML = `${head('读不到游戏的 MOD 配置', '<button class="btn" data-act="mod-reload">重新读取</button>')}<div class="alert bad"><b>读取失败</b><span>${esc(state.error)}</span></div>`;
      return;
    }
    if (!state.data) {
      el.innerHTML = `${head('正在读取游戏的 MOD 配置…')}<div class="empty">正在读取…</div>`;
      if (!state.loading) load().then(() => refresh());
      return;
    }
    const running = state.data.running;
    const orphanTotal = state.files.reduce((n, f) => n + f.parsed.orphans.length, 0);
    const cards = state.files.map(card).join('');
    const keycodes = state.files.flatMap(f => f.parsed.entries).find(e => e.values?.length > 60);
    el.innerHTML = `${head('游戏 BepInEx/config 下全部插件的设置，中文显示；改完点底部「保存」，每次保存前原文件都备份到 captures/modcfg-backup。', `<button class="btn" data-act="mod-reload">重新读取</button>
        <button class="btn ghost" data-act="open" data-target="modcfg">打开配置目录</button>
        <button class="btn ghost" data-act="open" data-target="modcfg-backup">打开备份目录</button>
        ${orphanTotal ? `<button class="btn ghost" data-act="mod-clean-all" title="删掉所有插件已经不读的旧键（比如之前直接在 cfg 里加的中文键）">清理全部残留（${orphanTotal} 条）</button>` : ''}`)}
      ${running ? '<div class="alert warn"><b>游戏正在运行</b><span>BepInEx 只在启动时读配置，这里的改动下次启动游戏才生效。在那之前别在游戏内 F8 窗口里改设置：游戏会用它内存里的值整份重写文件，把这里的改动冲掉。</span></div>' : '<div class="alert info"><b>游戏没在运行</b><span>保存后下次启动游戏生效。</span></div>'}
      <div class="mod-filter">
        <input type="search" id="modQuery" placeholder="搜索选项（中文或英文）" value="${esc(state.query)}">
        <span class="seg"><button data-act="mod-filter" data-only="0" class="${state.onlyChanged ? '' : 'on'}">全部</button><button data-act="mod-filter" data-only="1" class="${state.onlyChanged ? 'on' : ''}">只看改过的</button></span>
      </div>
      <div class="mod-list">${cards || '<div class="empty">没有匹配的选项</div>'}</div>
      ${keycodes ? `<datalist id="mod-keycodes">${keycodes.values.map(v => `<option value="${esc(v)}">`).join('')}</datalist>` : ''}
      <div class="mod-savebar${state.pending.size ? ' show' : ''}">
        <span><b>${state.pending.size}</b> 项改动未保存${running ? '（下次启动游戏生效）' : ''}</span>
        <button class="btn" data-act="mod-discard">撤销</button>
        <button class="btn primary" data-act="mod-save" ${state.saving ? 'disabled' : ''}>保存</button>
      </div>`;
  }

  function refresh(keepScroll = true) {
    App.dirty.add('mods');
    App.keepScroll = keepScroll;
    if (App.view === 'mods') App.render();
  }

  // ---------- 交互 ----------
  function findEntry(id) {
    const at = id.lastIndexOf(':');
    const file = state.files.find(f => f.name === id.slice(0, at));
    const line = Number(id.slice(at + 1));
    return file ? { file, entry: file.parsed.entries.find(e => e.line === line) } : {};
  }

  function stage(file, entry, value) {
    const id = entryId(file, entry);
    if (value === entry.value) state.pending.delete(id);
    else state.pending.set(id, { file: file.name, line: entry.line, key: entry.key, value });
  }

  function bind(el) {
    el.dataset.bound = '1';
    el.addEventListener('change', event => {
      const input = event.target.closest('[data-id]');
      if (!input || input.matches('button')) return;
      const { file, entry } = findEntry(input.dataset.id);
      if (!entry) return;
      let raw;
      const kind = input.dataset.kind;
      if (kind === 'bool') raw = input.checked ? 'true' : 'false';
      else if (kind === 'yesno') raw = input.checked ? 'Yes' : 'No';
      else if (kind === 'flag') raw = [...el.querySelectorAll(`input[data-kind="flag"][data-id="${CSS.escape(input.dataset.id)}"]:checked`)].map(i => i.value).join(', ') || 'None';
      else raw = input.value;
      const { value, error } = M.normalize(entry, raw);
      if (error) { App.toast(`「${entryName(file, entry)}」${error}`); input.classList.add('invalid'); return; }
      stage(file, entry, value);
      refresh();
    });
    const onQuery = event => {
      if (event.target.id !== 'modQuery' || event.isComposing) return;  // 中文输入法拼写中不重绘
      state.query = event.target.value;
      clearTimeout(state.queryTimer);
      state.queryTimer = setTimeout(() => {
        refresh();
        const box = document.getElementById('modQuery');
        if (box) { box.focus(); box.setSelectionRange(box.value.length, box.value.length); }
      }, 200);
    };
    el.addEventListener('input', onQuery);
    el.addEventListener('compositionend', onQuery);
    el.addEventListener('compositionstart', event => { if (event.target.id === 'modQuery') clearTimeout(state.queryTimer); });
    // 记住每个插件的展开 / 收起（toggle 不冒泡，用捕获）
    el.addEventListener('toggle', event => {
      const card = event.target;
      if (!card.matches?.('details.mod') || state.query || state.onlyChanged) return;
      const name = card.dataset.file;
      if (card.open) { state.closed.delete(name); state.opened.add(name); } else { state.opened.delete(name); state.closed.add(name); }
    }, true);
  }

  // 一份文件的最终文本：先套用待保存的改动，需要时再清理残留
  function buildText(file, clean) {
    const changes = [...state.pending.values()].filter(c => c.file === file.name);
    let text = changes.length ? M.apply(file.text, changes) : file.text;
    let removed = 0;
    if (clean) ({ text, removed } = M.removeOrphans(text, file.name));
    return { text, changes: changes.length, removed };
  }

  async function writeFiles(files, clean) {
    if (state.saving) return;
    state.saving = true;
    const done = [], failed = [];
    let conflict = false, running = false;
    try {
      for (const file of files) {
        let built;
        try { built = buildText(file, clean); } catch (error) { failed.push(`${file.name}：${error.message}`); continue; }
        if (built.text === file.text) continue;
        try {
          const r = await fetch('/api/modcfg', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name: file.name, text: built.text, mtime: file.mtime }) }).then(x => x.json());
          if (r.ok) { done.push(pluginName(file)); running = running || r.running; for (const [id, c] of state.pending) if (c.file === file.name) state.pending.delete(id); }
          else { failed.push(r.error || file.name); conflict = conflict || !!r.conflict; }
        } catch { failed.push(`${file.name}：本地服务没有响应`); }
      }
    } finally {
      state.saving = false;
    }
    await load();
    refresh();
    if (failed.length) App.toast(`没保存成功：${failed.join('；')}`);
    else if (done.length) App.toast(`已保存 ${done.join('、')}${running ? '，下次启动游戏生效' : ''}`);
    else App.toast('没有需要保存的改动');
  }

  App.register('mods', {
    needsData: false,
    render,
    action(name, act) {
      if (name === 'mod-reload') {
        state.data = null; state.error = '';
        App.dirty.add('mods'); App.render();
        return;
      }
      if (name === 'mod-filter') { state.onlyChanged = act.dataset.only === '1'; return refresh(); }
      if (name === 'mod-default') {
        const { file, entry } = findEntry(act.dataset.id);
        if (entry?.def != null) { stage(file, entry, entry.def); refresh(); }
        return;
      }
      if (name === 'mod-discard') { state.pending.clear(); return refresh(); }
      if (name === 'mod-save') {
        const names = new Set([...state.pending.values()].map(c => c.file));
        return writeFiles(state.files.filter(f => names.has(f.name)), false);
      }
      if (name === 'mod-clean' || name === 'mod-clean-all') {
        const files = name === 'mod-clean' ? state.files.filter(f => f.name === act.dataset.file) : state.files.filter(f => f.parsed.orphans.length);
        const count = files.reduce((n, f) => n + f.parsed.orphans.length, 0);
        if (!count) return;
        const pending = files.some(f => [...state.pending.values()].some(c => c.file === f.name));
        if (!confirm(`删掉 ${files.length} 份配置里的 ${count} 条残留键？\n\n这些键插件已经不读，删掉不影响任何功能；原文件会先备份到 captures/modcfg-backup。${pending ? '\n\n这些文件里未保存的改动会一起保存。' : ''}`)) return;
        return writeFiles(files, true);
      }
    },
  });
})();
