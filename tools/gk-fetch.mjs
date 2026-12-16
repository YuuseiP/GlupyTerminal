// 抓 GameKee 的共用请求：先由 node 直连，连不上再改走终端的本地中转（tools/app/LocalServer.cs 的 /api/gk，用系统代理和 Windows 自己的 TLS）。
// 有的电脑上 node 直连 www.gamekee.com 一直超时，终端却连得上（https://github.com/YuuseiP/GlupyTerminal/issues/5）。
// 「连不上」指没拿到网站的回应；网站回了错误状态码不算，原样交给调用方。
// 环境变量：
//   GLUPY_PORT      终端本地服务的端口，终端启动脚本时给；没有（手动跑脚本）就只直连
//   GLUPY_GK_RELAY  已经确认直连不通的域名和原因（JSON），guide-sync 传给后面的步骤，免得每步都再等一遍
const HEADERS_MS = 20000;   // 直连 20 秒还没等到回应头就算连不上（连接和 TLS 握手本身 10 秒超时）
const RELAY_MS = 120000;   // 中转自己有 20 秒超时；这个只防终端卡死或已经退出
const GIVE_UP_MS = 25000;   // 这么久一次都没连上，就不用再重试了

// 改走中转时打印的那一行；guide-sync 按同一格式认
export const relayLine = (host, reason) => `直连 ${host} 不通（${reason}），改走终端中转`;
export const parseRelayLine = line => { const m = /^直连 (\S+) 不通（(.*)），改走终端中转$/.exec(line.trim()); return m && { host: m[1], reason: m[2] }; };

const REASONS = [
  [/CONNECT_TIMEOUT|ETIMEDOUT/, '连接超时'], [/ENOTFOUND|EAI_AGAIN/, '域名解析失败'], [/ECONNREFUSED/, '对方拒绝连接'],
  [/ECONNRESET|EPIPE|UND_ERR_SOCKET/, '连接被断开'], [/CERT|SIGNATURE|ISSUER/, '证书不被信任'],
];
function reasonOf(error) {
  const cause = error?.cause?.errors?.[0] ?? error?.cause ?? error;
  const code = String(cause?.code ?? ''), known = REASONS.find(([re]) => re.test(code))?.[1];
  return known ? `${known}，${code}` : String(cause?.message ?? error).replace(/\s+/g, ' ').slice(0, 80);
}

export function createGk({ port = '', relayed = {}, fetch = globalThis.fetch, log = console.log, now = Date.now } = {}) {
  const hosts = new Map(Object.entries(relayed).map(([host, reason]) => [host, { reason, relay: true, ok: false, fails: 0, relayFails: 0 }]));

  async function direct(url, { method, headers, body }) {
    const abort = new AbortController();
    const timer = setTimeout(() => abort.abort(new Error(`${HEADERS_MS / 1000} 秒没有回应`)), HEADERS_MS);
    try {
      const res = await fetch(url, { method, headers, body, signal: abort.signal });
      clearTimeout(timer);
      return { status: res.status, ok: res.ok, text: await res.text(), note: '' };
    } finally { clearTimeout(timer); }
  }

  async function relay(url, { method, headers, body }) {
    let reply;
    try {
      const res = await fetch(`http://127.0.0.1:${port}/api/gk`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ url, method, body, referer: headers.Referer }), signal: AbortSignal.timeout(RELAY_MS) });
      reply = await res.json();
    } catch (error) { throw new Error(`终端没有回应（${reasonOf(error)}）`); }
    if (!reply.ok) throw new Error(String(reply.error ?? '没有说明原因').replace(/^GameKee 请求失败：/, ''));
    return { status: reply.status, ok: reply.status >= 200 && reply.status < 300, text: reply.text };
  }

  // 返回 { status, ok, text, note }，note 说明是不是走的中转（给报错用）；两条路都没连上时抛错，giveUp = true 表示这个域名已经很久没连上过，不用再试
  return async function gkFetch(url, { method = 'GET', headers = {}, body = null } = {}) {
    const host = new URL(url).host, request = { method, headers, body };
    const at = hosts.get(host) ?? { reason: '', relay: false, ok: false, fails: 0, relayFails: 0 };
    hosts.set(host, at);
    at.okAt ??= now();
    // 还没直连成功过的域名，一次只让一个请求去试，别的等它的结果：node 26 对同一个网站是一条一条连的，一起试就要排队各等 10 秒
    while (!at.relay && !at.ok && at.probe) await at.probe;
    let settle = () => { };
    if (!at.relay && !at.ok) at.probe = new Promise(done => { settle = () => { at.probe = null; done(); }; });
    try { return await attempt(url, host, request, at); } finally { settle(); }
  };

  async function attempt(url, host, request, at) {
    const failed = why => Object.assign(new Error(`连不上 ${host}。直连：${at.reason}；终端中转：${why}`), { giveUp: now() - at.okAt >= GIVE_UP_MS });
    if (!at.relay) {
      try {
        const result = await direct(url, request);
        at.ok = true; at.fails = 0; at.okAt = now();
        return result;
      } catch (error) { at.reason = reasonOf(error); at.fails++; }
      if (!port) throw failed('没有用（不是由终端启动的）');
    }
    let result;
    try { result = await relay(url, request); }
    catch (error) { if (++at.relayFails >= 2) at.relay = false; throw failed(error.message); }   // 中转连着两次不行：下次从直连重新试起
    at.okAt = now(); at.relayFails = 0;
    // 从没直连成功过，或连着 3 次直连失败，才认定直连不通；偶尔断一次只有这一个请求走中转
    if (!at.relay && (!at.ok || at.fails >= 3)) { at.relay = true; at.ok = false; log(relayLine(host, at.reason)); }
    return { ...result, note: `，经终端中转；直连：${at.reason}` };
  }
}

const known = () => { try { return JSON.parse(process.env.GLUPY_GK_RELAY || '{}'); } catch { return {}; } };
export const gkFetch = createGk({ port: process.env.GLUPY_PORT, relayed: known() });
