#!/usr/bin/env node
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');
const GUIDE_DIR = path.join(ROOT, 'captures', 'guides');
const CID_CACHE_FILE = path.join(GUIDE_DIR, 'cid-names.json');
const PORT = Number(process.env.PORT || 4173);

const BD2Guide = require(path.join(ROOT, 'bd2-guide.js'));

// 加载本地 wiki 服装表 data/part1..3.js
function loadBdRows() {
  const ctx = { window: {} };
  ctx.window = ctx;
  for (const name of ['part1.js', 'part2.js', 'part3.js']) {
    const file = path.join(ROOT, 'data', name);
    if (fs.existsSync(file)) vm.runInNewContext(fs.readFileSync(file, 'utf8'), ctx);
  }
  return ctx.BD || [];
}

const BD_ROWS = loadBdRows();
const KNOWN_CIDS = new Set(BD_ROWS.map(row => String(row[15])));

function loadCidNames() {
  try { return JSON.parse(fs.readFileSync(CID_CACHE_FILE, 'utf8')); } catch { return {}; }
}
function saveCidNames(map) {
  fs.mkdirSync(GUIDE_DIR, { recursive: true });
  fs.writeFileSync(CID_CACHE_FILE, JSON.stringify(map, null, 2), 'utf8');
}

const GK_HEADERS = {
  'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36',
  'game-id': '50118',
  'game-alias': 'zsca2'
};

async function fetchJson(url, options = {}) {
  const res = await fetch(url, options);
  const text = await res.text();
  if (!res.ok) throw new Error(`HTTP ${res.status} (${url})`);
  try { return JSON.parse(text); } catch {
    throw new Error(`返回非 JSON（可能是防盗链或页面不存在）：${url}`);
  }
}

async function fetchArticleDetail(id) {
  const json = await fetchJson(`https://www.gamekee.com/v1/content/detail/${id}`, { headers: GK_HEADERS });
  if (json.code !== 0 || !json.data) throw new Error(json.msg || `攻略 ${id} 不存在`);
  return json.data;
}

async function fetchArticleContent(detail) {
  if (detail.content_cdn) {
    const url = detail.content_cdn.startsWith('//') ? `https:${detail.content_cdn}` : detail.content_cdn;
    const outer = await fetchJson(url, { headers: { 'User-Agent': GK_HEADERS['User-Agent'], Referer: 'https://www.gamekee.com/' } });
    if (typeof outer.content === 'string' && outer.content.trim().startsWith('[')) {
      return { contentNodes: JSON.parse(outer.content), contentHtml: '' };
    }
    if (Array.isArray(outer.content)) return { contentNodes: outer.content, contentHtml: '' };
    return { contentNodes: null, contentHtml: String(outer.content || '') };
  }
  if (detail.content_json) {
    try { return { contentNodes: JSON.parse(detail.content_json), contentHtml: '' }; } catch { }
  }
  return { contentNodes: null, contentHtml: String(detail.content || '') };
}

async function fetchBattle(ref) {
  if (ref.version >= 3) {
    const json = await fetchJson('https://www.gamekee.com/v1/bd2Battle/detail', {
      method: 'POST',
      headers: { ...GK_HEADERS, 'Content-Type': 'application/json' },
      body: JSON.stringify({ id: Number(ref.tempId) })
    });
    if (json.code !== 0 || !json.data) return null;
    return json.data;
  }
  const json = await fetchJson(`https://www.gamekee.com/v1/userBattleTemp/detail?id=${encodeURIComponent(ref.tempId)}`, { headers: GK_HEADERS });
  if (json.code !== 0 || !json.data) return null;
  return json.data;
}

async function mapLimit(items, limit, fn) {
  const out = Array(items.length);
  let cursor = 0;
  async function worker() {
    while (cursor < items.length) {
      const i = cursor++;
      out[i] = await fn(items[i], i);
    }
  }
  await Promise.all(Array.from({ length: Math.min(limit, items.length) }, worker));
  return out;
}

async function resolveUnknownCids(battlesByRef) {
  const cidNames = loadCidNames();
  const missing = new Set();
  for (const raw of Object.values(battlesByRef)) {
    if (!raw) continue;
    for (const team of raw.team || []) {
      for (const m of team || []) {
        const cid = String(m.name_code || '').split('-')[0];
        if (cid && !KNOWN_CIDS.has(cid) && !cidNames[cid]) missing.add(cid);
      }
    }
  }
  if (missing.size) {
    let changed = false;
    await mapLimit([...missing], 4, async cid => {
      try {
        const d = await fetchArticleDetail(cid);
        if (d?.title) {
          // 去掉角色页可能带有的后缀
          cidNames[cid] = String(d.title).trim();
          changed = true;
        }
      } catch { }
    });
    if (changed) saveCidNames(cidNames);
  }
  return cidNames;
}

function writeGuideCache(guide) {
  fs.mkdirSync(GUIDE_DIR, { recursive: true });
  const key = guide.id ? `${guide.sourceKind || 'article'}-${guide.id}` : `custom-${Date.now()}`;
  const file = path.join(GUIDE_DIR, `${key}.json`);
  fs.writeFileSync(file, JSON.stringify(guide, null, 2), 'utf8');

  // 重建浏览器离线可用的 latest-guides.js（按抓取时间倒序，保留最近 20 篇）
  const files = fs.readdirSync(GUIDE_DIR)
    .filter(name => name.endsWith('.json') && name !== 'cid-names.json')
    .map(name => {
      try { return JSON.parse(fs.readFileSync(path.join(GUIDE_DIR, name), 'utf8')); } catch { return null; }
    })
    .filter(g => g && g.axes?.length)
    .sort((a, b) => String(b.fetchedAt || '').localeCompare(String(a.fetchedAt || '')))
    .slice(0, 20);
  fs.writeFileSync(path.join(GUIDE_DIR, 'latest-guides.js'), `globalThis.BD2Guides = ${JSON.stringify(files)};\n`, 'utf8');
  return files;
}

export async function importGuide(input) {
  const target = BD2Guide.parseTarget(input);
  if (!target) throw new Error('请输入 GameKee 攻略链接或 ID');

  if (target.kind === 'battle') {
    const ref = { tempId: String(target.id), version: target.version };
    const battleRaw = await fetchBattle(ref);
    if (!battleRaw) throw new Error(`未找到排轴器阵容 #${target.id}`);
    const battlesByRef = { [`${ref.version}:${ref.tempId}`]: battleRaw };
    const extraNames = await resolveUnknownCids(battlesByRef);
    const catalog = BD2Guide.buildCatalog(BD_ROWS, extraNames);
    const battle = ref.version >= 3 ? BD2Guide.normalizeBattleV3(battleRaw, catalog) : BD2Guide.normalizeBattleV2(battleRaw, catalog);
    const axis = {
      index: 0,
      section: battle.kind === 'guild' ? '会战' : battle.kind === 'fiend' ? '魔兽' : '阵容',
      title: battle.title || `排轴 #${target.id}`,
      teamCode: '',
      text: battle.desc || '',
      foldText: '',
      images: [],
      battleRef: ref,
      battle
    };
    axis.rules = BD2Guide.parseRequirements(axis, '', catalog, axis.title);
    const guide = {
      schema: 1,
      sourceKind: 'battle',
      id: target.id,
      url: `https://www.gamekee.com/zsca2/battleParty/detail/${target.id}`,
      title: axis.title,
      summary: battle.desc || '',
      updatedAt: battleRaw.updated_at ? new Date(battleRaw.updated_at * 1000).toISOString() : null,
      fetchedAt: new Date().toISOString(),
      globalText: '',
      axes: [axis]
    };
    writeGuideCache(guide);
    return guide;
  }

  if (target.kind === 'article') {
    const detail = await fetchArticleDetail(target.id);
    const { contentNodes, contentHtml } = await fetchArticleContent(detail);
    const refsMap = new Map();
    if (Array.isArray(contentNodes)) {
      const parsed = BD2Guide.extractAxesFromSlate(contentNodes);
      for (const axis of parsed.axes) {
        if (axis.battleRef) refsMap.set(`${axis.battleRef.version}:${axis.battleRef.tempId}`, axis.battleRef);
      }
    }
    const battlesByRef = {};
    const refEntries = [...refsMap.entries()];
    await mapLimit(refEntries, 5, async ([key, ref]) => {
      try { battlesByRef[key] = await fetchBattle(ref); } catch { battlesByRef[key] = null; }
    });
    const extraNames = await resolveUnknownCids(battlesByRef);
    const guide = BD2Guide.assembleGuide({
      id: target.id,
      url: `https://www.gamekee.com/zsca2/${target.id}.html`,
      title: detail.title,
      summary: detail.summary,
      updatedAt: detail.updated_at ? new Date(detail.updated_at * 1000).toISOString() : null,
      contentNodes,
      contentHtml,
      battlesByRef,
      bdRows: BD_ROWS,
      extraNames
    });
    guide.sourceKind = 'article';
    writeGuideCache(guide);
    return guide;
  }

  // 纯文本直接解析
  const guide = BD2Guide.assembleGuide({
    id: 0,
    url: '',
    title: '粘贴的攻略文本',
    summary: '',
    contentHtml: target.raw,
    battlesByRef: {},
    bdRows: BD_ROWS,
    extraNames: loadCidNames()
  });
  return guide;
}

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.mjs': 'application/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.webp': 'image/webp',
  '.svg': 'image/svg+xml',
  '.ico': 'image/x-icon'
};

// MOD 设置（开发用，与 tools/app/LocalServer.cs 的 /api/modcfg 同协议）：BD2_GAME_DIR 可指定游戏目录（验证时指向一份配置副本）
function modCfgDir() {
  let dir = process.env.BD2_GAME_DIR || '';
  if (!dir) { try { dir = JSON.parse(fs.readFileSync(path.join(ROOT, 'captures', 'account', 'assistant-status.json'), 'utf8')).gameDir || ''; } catch { } }
  const cfg = dir ? path.join(dir, 'BepInEx', 'config') : '';
  return cfg && fs.existsSync(cfg) ? cfg : '';
}
const mtimeOf = file => String(Math.round(fs.statSync(file).mtimeMs));

function sendJson(res, status, data) {
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Access-Control-Allow-Origin': '*',
    'Access-Control-Allow-Headers': 'Content-Type',
    'Cache-Control': 'no-store'
  });
  res.end(JSON.stringify(data));
}

function startServer() {
  const server = http.createServer(async (req, res) => {
    try {
      const reqUrl = new URL(req.url, `http://127.0.0.1:${PORT}`);
      if (req.method === 'OPTIONS') {
        res.writeHead(204, {
          'Access-Control-Allow-Origin': '*',
          'Access-Control-Allow-Methods': 'GET, POST, OPTIONS',
          'Access-Control-Allow-Headers': 'Content-Type'
        });
        res.end();
        return;
      }

      if (reqUrl.pathname === '/favicon.ico') {
        res.writeHead(204); res.end(); return;
      }

      // 页面自动刷新（与 tools/app/LocalServer.cs 的 /api/files 同协议）：captures/account 顶层 .json / .log 的修改时间
      if (reqUrl.pathname === '/api/files') {
        const dir = path.join(ROOT, 'captures', 'account'), files = {};
        try { for (const n of fs.readdirSync(dir)) if (/\.(json|log)$/.test(n)) { try { const st = fs.statSync(path.join(dir, n)); if (st.isFile()) files[n] = Math.floor(st.mtimeMs); } catch { } } } catch { }
        return sendJson(res, 200, { ok: true, files });
      }

      if (reqUrl.pathname === '/api/ping') {
        return sendJson(res, 200, { ok: true, port: PORT, version: 1 });
      }

      // 配装页把当前计划交给游戏内助手（采集器插件读 captures/account/gear-plan.json）。只接受本机页面来源。
      if (reqUrl.pathname === '/api/gear-plan' && req.method === 'POST') {
        const origin = req.headers.origin;
        if (origin && !['null', `http://127.0.0.1:${PORT}`, `http://localhost:${PORT}`].includes(origin)) return sendJson(res, 403, { ok: false, error: '来源不被允许' });
        let body = '';
        for await (const chunk of req) { body += chunk; if (body.length > 1_000_000) return sendJson(res, 413, { ok: false, error: '计划过大' }); }
        let plan;
        try { plan = JSON.parse(body); } catch { return sendJson(res, 400, { ok: false, error: 'JSON 无效' }); }
        if (![1, 2].includes(plan?.version) || !Array.isArray(plan.teams) || !Array.isArray(plan.tasks)) return sendJson(res, 400, { ok: false, error: '计划格式不符' });
        const dir = path.join(ROOT, 'captures', 'account');
        fs.mkdirSync(dir, { recursive: true });
        const file = path.join(dir, 'gear-plan.json');
        fs.writeFileSync(file + '.tmp', JSON.stringify(plan, null, 1), 'utf8');
        fs.renameSync(file + '.tmp', file);
        return sendJson(res, 200, { ok: true });
      }

      // 战术教材：每关逐回合站位 / 技能 / 爆发给 F10 助手（captures/account/tactic-guide.json），不动配装计划
      // 末日之书穿戴：F10 助手读 captures/account/doom-plan.json 走游戏的末日独立穿戴，不动配装计划
      if (reqUrl.pathname === '/api/doom-plan' && req.method === 'POST') {
        const origin = req.headers.origin;
        if (origin && !['null', `http://127.0.0.1:${PORT}`, `http://localhost:${PORT}`].includes(origin)) return sendJson(res, 403, { ok: false, error: '来源不被允许' });
        let body = '';
        for await (const chunk of req) { body += chunk; if (body.length > 2_000_000) return sendJson(res, 413, { ok: false, error: '数据过大' }); }
        let data;
        try { data = JSON.parse(body); } catch { return sendJson(res, 400, { ok: false, error: 'JSON 无效' }); }
        if (data?.kind !== 'doom' || !Array.isArray(data.members)) return sendJson(res, 400, { ok: false, error: '格式不符' });
        const dir = path.join(ROOT, 'captures', 'account');
        fs.mkdirSync(dir, { recursive: true });
        const file = path.join(dir, 'doom-plan.json');
        fs.writeFileSync(file + '.tmp', JSON.stringify(data, null, 1), 'utf8');
        fs.renameSync(file + '.tmp', file);
        return sendJson(res, 200, { ok: true });
      }

      // 一键升级 / 精炼 / 分解：F10 助手读 captures/account/gear-ops.json；保护名单里的装备出现在分解清单就整份拒收
      if (reqUrl.pathname === '/api/gear-ops' && req.method === 'POST') {
        const origin = req.headers.origin;
        if (origin && !['null', `http://127.0.0.1:${PORT}`, `http://localhost:${PORT}`].includes(origin)) return sendJson(res, 403, { ok: false, error: '来源不被允许' });
        let body = '';
        for await (const chunk of req) { body += chunk; if (body.length > 4_000_000) return sendJson(res, 413, { ok: false, error: '数据过大' }); }
        let data;
        try { data = JSON.parse(body); } catch { return sendJson(res, 400, { ok: false, error: 'JSON 无效' }); }
        if (data?.kind !== 'gear-ops' || !Array.isArray(data.useful) || !Array.isArray(data.dismantle) || !Array.isArray(data.protect)) return sendJson(res, 400, { ok: false, error: '格式不符' });
        const keep = new Set(data.protect.map(String));
        const bad = data.dismantle.find(d => !d?.inst || keep.has(String(d.inst)));
        if (bad) return sendJson(res, 400, { ok: false, error: bad?.inst ? `有用的装备 ${bad.inst} 被列进分解` : '分解清单缺装备编号' });
        const dir = path.join(ROOT, 'captures', 'account');
        fs.mkdirSync(dir, { recursive: true });
        const file = path.join(dir, 'gear-ops.json');
        fs.writeFileSync(file + '.tmp', JSON.stringify(data, null, 1), 'utf8');
        fs.renameSync(file + '.tmp', file);
        return sendJson(res, 200, { ok: true });
      }

      if (reqUrl.pathname === '/api/tactic-guide' && req.method === 'POST') {
        const origin = req.headers.origin;
        if (origin && !['null', `http://127.0.0.1:${PORT}`, `http://localhost:${PORT}`].includes(origin)) return sendJson(res, 403, { ok: false, error: '来源不被允许' });
        let body = '';
        for await (const chunk of req) { body += chunk; if (body.length > 2_000_000) return sendJson(res, 413, { ok: false, error: '数据过大' }); }
        let data;
        try { data = JSON.parse(body); } catch { return sendJson(res, 400, { ok: false, error: 'JSON 无效' }); }
        if (!Array.isArray(data?.stages)) return sendJson(res, 400, { ok: false, error: '格式不符' });
        // 与 LocalServer.SaveTactic 相同：页面载入的选轴数据生成时间必须和磁盘上的 axes.js 一致
        let stamp = '';
        try { stamp = fs.readFileSync(path.join(ROOT, 'captures', 'guides', 'axes.js'), 'utf8').split('\n', 1)[0].match(/\d{4}-\d\d-\d\dT[\d:.]+Z/)?.[0] ?? ''; } catch { }
        if (stamp && data.axesAt !== stamp) return sendJson(res, 409, { ok: false, stale: true, error: '页面里的选轴数据已过期，请按 F5 刷新后再同步' });
        const dir = path.join(ROOT, 'captures', 'account');
        fs.mkdirSync(dir, { recursive: true });
        const file = path.join(dir, 'tactic-guide.json');
        fs.writeFileSync(file + '.tmp', JSON.stringify(data, null, 1), 'utf8');
        fs.renameSync(file + '.tmp', file);
        return sendJson(res, 200, { ok: true });
      }

      if (reqUrl.pathname === '/api/guides') {
        fs.mkdirSync(GUIDE_DIR, { recursive: true });
        const list = fs.readdirSync(GUIDE_DIR)
          .filter(name => name.endsWith('.json') && name !== 'cid-names.json')
          .map(name => { try { return JSON.parse(fs.readFileSync(path.join(GUIDE_DIR, name), 'utf8')); } catch { return null; } })
          .filter(Boolean)
          .sort((a, b) => String(b.fetchedAt || '').localeCompare(String(a.fetchedAt || '')));
        return sendJson(res, 200, { ok: true, guides: list });
      }

      if (reqUrl.pathname === '/api/gamekee') {
        const input = reqUrl.searchParams.get('url') || '';
        if (!input.trim()) return sendJson(res, 400, { ok: false, error: '缺少 url 参数' });
        const guide = await importGuide(input);
        return sendJson(res, 200, { ok: true, guide });
      }

      if (reqUrl.pathname === '/api/modcfg') {
        const dir = modCfgDir();
        if (!dir) return sendJson(res, 200, { ok: false, error: '还不知道游戏目录：设 BD2_GAME_DIR 或先启动一次游戏' });
        if (req.method !== 'POST') {
          const files = fs.readdirSync(dir).filter(f => /\.cfg$/i.test(f)).sort().map(name => ({ name, text: fs.readFileSync(path.join(dir, name), 'utf8').replace(/^\uFEFF/, ''), mtime: mtimeOf(path.join(dir, name)) }));
          let loaded = null;
          try { loaded = [...fs.readFileSync(path.join(dir, '..', 'LogOutput.log'), 'utf8').matchAll(/\] Loading \[(.+) \S+\]\r?$/gm)].map(m => m[1]); } catch { }
          return sendJson(res, 200, { ok: true, dir, running: false, loaded, files });
        }
        const origin = req.headers.origin;
        if (origin && ![`http://127.0.0.1:${PORT}`, `http://localhost:${PORT}`].includes(origin)) return sendJson(res, 403, { ok: false, error: '来源不被允许' });
        let body = '';
        for await (const chunk of req) body += chunk;
        let data;
        try { data = JSON.parse(body); } catch { return sendJson(res, 400, { ok: false, error: 'JSON 无效' }); }
        const name = String(data?.name ?? '');
        if (typeof data?.text !== 'string' || name !== path.basename(name) || !/\.cfg$/i.test(name)) return sendJson(res, 400, { ok: false, error: '文件名无效' });
        const file = path.join(dir, name);
        if (!fs.existsSync(file)) return sendJson(res, 200, { ok: false, error: `找不到配置文件 ${name}` });
        if (mtimeOf(file) !== String(data.mtime)) return sendJson(res, 200, { ok: false, conflict: true, error: `${name} 刚被游戏改写过，已重新读取，请再改一次` });
        const backup = path.join(ROOT, 'captures', 'modcfg-backup');
        fs.mkdirSync(backup, { recursive: true });
        fs.copyFileSync(file, path.join(backup, `${name.replace(/\.cfg$/i, '')}.${new Date().toISOString().replace(/[-:]/g, '').replace('T', '-').slice(0, 19)}.cfg`));
        fs.writeFileSync(file + '.tmp', data.text, 'utf8');
        fs.renameSync(file + '.tmp', file);
        return sendJson(res, 200, { ok: true, mtime: mtimeOf(file), running: false });
      }

      if (reqUrl.pathname === '/api/img') {
        const raw = reqUrl.searchParams.get('url') || '';
        const imgUrl = raw.startsWith('//') ? `https:${raw}` : raw;
        let parsed;
        try { parsed = new URL(imgUrl); } catch { res.writeHead(400); res.end('bad url'); return; }
        if (!/^cdnimg(?:-v\d+)?\.gamekee\.com$/i.test(parsed.hostname)) {
          res.writeHead(403); res.end('forbidden host'); return;
        }
        const upstream = await fetch(imgUrl, { headers: { 'User-Agent': GK_HEADERS['User-Agent'], Referer: 'https://www.gamekee.com/' } });
        res.writeHead(upstream.status, {
          'Content-Type': upstream.headers.get('content-type') || 'image/png',
          'Access-Control-Allow-Origin': '*',
          'Cache-Control': 'public, max-age=86400'
        });
        const buf = Buffer.from(await upstream.arrayBuffer());
        res.end(buf);
        return;
      }

      // 静态文件服务
      let pathname = decodeURIComponent(reqUrl.pathname);
      if (pathname === '/') pathname = '/ui/index.html';
      const filePath = path.resolve(ROOT, '.' + pathname);
      if (!filePath.startsWith(ROOT + path.sep) && filePath !== ROOT) {
        res.writeHead(403); res.end('Forbidden'); return;
      }
      if (!fs.existsSync(filePath) || fs.statSync(filePath).isDirectory()) {
        res.writeHead(404); res.end('Not Found'); return;
      }
      const ext = path.extname(filePath).toLowerCase();
      res.writeHead(200, {
        'Content-Type': MIME[ext] || 'application/octet-stream',
        'Cache-Control': ext === '.webp' || ext === '.png' ? 'public, max-age=3600' : 'no-store'
      });
      fs.createReadStream(filePath).pipe(res);
    } catch (error) {
      sendJson(res, 500, { ok: false, error: error.message || String(error) });
    }
  });

  server.listen(PORT, '127.0.0.1', () => {
    console.log(`格鲁菲终端开发服务已启动：http://127.0.0.1:${PORT}/ （开发用，正式入口是 格鲁菲终端.exe）`);
    console.log('保持此窗口运行，即可在页面中粘贴任意 GameKee 攻略链接一键导入。');
  });
}

// CLI 入口
const args = process.argv.slice(2);
if (args[0] === '--import') {
  const urls = args.slice(1);
  if (!urls.length) {
    console.error('用法: node tools/gear-server.mjs --import <GameKee链接或ID> [...]');
    process.exit(1);
  }
  (async () => {
    for (const u of urls) {
      const guide = await importGuide(u);
      console.log(`\n✓ 已导入：${guide.title} (${guide.url}) · 共 ${guide.axes.length} 个轴`);
      for (const axis of guide.axes) {
        const teamsDesc = axis.battle.teams.map((t, i) => `队${i + 1}(${t.members.length}人${axis.rules.skipTeams.includes(i) ? '/不穿装' : ''}): ${t.members.map(m => m.name).join('、')}`).join(' | ');
        const overrides = Object.entries(axis.rules.memberOverrides).map(([k, v]) => `${k}[${v.reasons.join(',')}]`).join('; ');
        console.log(`  [${axis.index + 1}] ${axis.section ? `[${axis.section}] ` : ''}${axis.title} ${axis.teamCode ? `(${axis.teamCode})` : ''}`);
        console.log(`      阵容: ${teamsDesc}`);
        console.log(`      全局: ${axis.rules.globalRule.reasons.join('、') || `默认${axis.rules.defaultDefenseType === 'magic' ? '魔抗' : '物抗'}${axis.rules.defaultDefenseTarget}%`}${axis.rules.supportRule.reasons.length ? ' | 辅助: ' + axis.rules.supportRule.reasons.join('、') : ''}${axis.rules.advantage ? ` | 克制(${axis.rules.bossAttr})` : ''}`);
        if (overrides) console.log(`      单人: ${overrides}`);
      }
    }
  })().catch(err => { console.error('导入失败:', err); process.exit(1); });
} else if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  startServer();
}
