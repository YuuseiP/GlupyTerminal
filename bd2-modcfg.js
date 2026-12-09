// BepInEx 配置文件（BepInEx/config/*.cfg）解析与改写，供「MOD 设置」页（ui/view-mods.js）和体检脚本使用。
// 只改值所在的那一行，注释、空行、各行原有的换行符（CRLF / LF 混用）都原样保留。
// 「残留条目」= 前面没有 `# Setting type:` 注释的键：插件已经不读它（BepInEx 把插件没再绑定的旧键原样写回文件），改了也不会生效。
(function (root) {
  'use strict';

  function splitLines(text) {
    const parts = String(text ?? '').split(/(\r?\n)/);
    const lines = [], eols = [];
    for (let i = 0; i < parts.length; i += 2) { lines.push(parts[i]); eols.push(parts[i + 1] ?? ''); }
    return { lines, eols };
  }
  const joinLines = (lines, eols) => lines.map((line, i) => line + (eols[i] ?? '')).join('');

  // 解析一份 cfg：返回 { guid, plugin, version, sections:[{ name, entries }], entries, orphans }
  // entry: { line, section, key, value, desc, type, def, values, flags, range, orphan }
  function parse(text, fileName = '') {
    const { lines } = splitLines(text);
    const out = { file: fileName, guid: '', plugin: '', version: '', sections: [], entries: [], orphans: [] };
    let section = null, desc = [], meta = {};
    const reset = () => { desc = []; meta = {}; };
    lines.forEach((raw, index) => {
      const line = raw.trim();
      if (!line) return;
      if (!section) {
        let m = /^##\s*Settings file was created by plugin (.+?) v(\S+)\s*$/.exec(line);
        if (m) { out.plugin = m[1]; out.version = m[2]; return; }
        m = /^##\s*Plugin GUID:\s*(.+)$/.exec(line);
        if (m) { out.guid = m[1].trim(); return; }
      }
      if (/^\[.*\]$/.test(line)) {
        section = { name: line.slice(1, -1), line: index, entries: [] };
        out.sections.push(section);
        reset();
        return;
      }
      if (line.startsWith('##')) { desc.push(line.replace(/^##\s?/, '')); return; }
      if (line.startsWith('#')) {
        const body = line.replace(/^#\s?/, '');
        let m;
        if ((m = /^Setting type:\s*(.+)$/.exec(body))) meta.type = m[1].trim();
        else if ((m = /^Default value:\s?(.*)$/.exec(body))) meta.def = m[1].trim();
        else if ((m = /^Acceptable values:\s*(.+)$/.exec(body))) meta.values = m[1].split(',').map(v => v.trim()).filter(Boolean);
        else if ((m = /^Acceptable value range:\s*From\s+(\S+)\s+to\s+(\S+)/i.exec(body))) meta.range = [Number(m[1]), Number(m[2])];
        else if (/^Multiple values can be set/i.test(body)) meta.flags = true;
        return;
      }
      const eq = raw.indexOf('=');
      if (eq < 0) { reset(); return; }
      if (!section) { section = { name: '', line: -1, entries: [] }; out.sections.push(section); }
      const entry = {
        line: index, section: section.name, key: raw.slice(0, eq).trim(), value: raw.slice(eq + 1).trim(),
        desc: desc.join('\n').trim(), type: meta.type ?? '', def: meta.def ?? null, values: meta.values ?? null,
        flags: !!meta.flags, range: meta.range ?? null, orphan: !meta.type,
      };
      section.entries.push(entry);
      (entry.orphan ? out.orphans : out.entries).push(entry);
      reset();
    });
    if (!out.guid) out.guid = String(fileName).replace(/\.cfg$/i, '');
    return out;
  }

  // 把若干条目改成新值：changes = [{ line, key, value }]。行号对不上（文件被别人改过）就抛错，不盲改。
  function apply(text, changes) {
    const { lines, eols } = splitLines(text);
    for (const change of changes) {
      const raw = lines[change.line];
      const eq = raw == null ? -1 : raw.indexOf('=');
      if (eq < 0 || raw.slice(0, eq).trim() !== change.key) throw new Error(`第 ${change.line + 1} 行不是「${change.key}」，文件可能已被改写`);
      const value = String(change.value ?? '');
      if (/[\r\n]/.test(value)) throw new Error(`「${change.key}」的值不能换行`);
      lines[change.line] = `${raw.slice(0, eq).replace(/\s+$/, '')} = ${value}`;
    }
    return joinLines(lines, eols);
  }

  // 删掉全部残留条目；删完只剩标题的分组连标题一起删，并收拢多余空行。
  function removeOrphans(text, fileName = '') {
    const parsed = parse(text, fileName);
    if (!parsed.orphans.length) return { text, removed: 0 };
    const { lines, eols } = splitLines(text);
    const drop = new Set(parsed.orphans.map(e => e.line));
    for (const section of parsed.sections) {
      if (section.line >= 0 && section.entries.length && section.entries.every(e => e.orphan)) drop.add(section.line);
    }
    const keptLines = [], keptEols = [];
    lines.forEach((line, i) => {
      if (drop.has(i)) return;
      // 连续空行只留一行
      if (!line.trim() && keptLines.length && !keptLines[keptLines.length - 1].trim()) return;
      keptLines.push(line); keptEols.push(eols[i]);
    });
    // 最后一行若变成了带换行的空行，保持文件以单个换行结尾
    while (keptLines.length > 1 && !keptLines[keptLines.length - 1].trim() && !keptLines[keptLines.length - 2].trim()) { keptLines.pop(); keptEols.pop(); }
    return { text: joinLines(keptLines, keptEols), removed: parsed.orphans.length };
  }

  // 值的规整：布尔统一小写；数字检查范围；枚举检查可选值（多选按逗号拆开逐个查）。返回 { value, error }
  function normalize(entry, input) {
    const value = String(input ?? '').trim();
    const type = entry.type;
    if (type === 'Boolean') {
      if (!/^(true|false)$/i.test(value)) return { value, error: '只能是开或关' };
      return { value: value.toLowerCase() };
    }
    if (/^(Int32|Int64|Int16|Byte|UInt32|Single|Double|Decimal)$/.test(type)) {
      const n = Number(value);
      if (value === '' || !Number.isFinite(n)) return { value, error: '需要数字' };
      if (/^(Int|Byte|UInt)/.test(type) && !Number.isInteger(n)) return { value, error: '需要整数' };
      if (entry.range && (n < entry.range[0] || n > entry.range[1])) return { value, error: `范围 ${entry.range[0]} ~ ${entry.range[1]}` };
      return { value: String(n) };
    }
    if (entry.values?.length && type !== 'KeyboardShortcut') {
      const parts = entry.flags ? value.split(',').map(v => v.trim()).filter(Boolean) : [value];
      const bad = parts.filter(v => !entry.values.includes(v));
      if (bad.length || !parts.length) return { value, error: `可选值：${entry.values.slice(0, 12).join('、')}${entry.values.length > 12 ? '…' : ''}` };
      return { value: parts.join(', ') };
    }
    return { value };
  }

  const isChanged = entry => entry.def != null && !entry.orphan && entry.value !== entry.def;

  const api = { parse, apply, removeOrphans, normalize, isChanged, splitLines };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2ModCfg = api;
})(globalThis);
