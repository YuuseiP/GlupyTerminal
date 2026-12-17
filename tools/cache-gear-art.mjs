// 立绘索引：从 BD2DB 公开图鉴抓角色 / 服装 / 装备图，只补还没有的，写 assets/gear/index.js。终端「立即刷新立绘」和游戏版本变了时自动跑（tools/app/LocalServer.cs StartArtRefresh）。
// 联网走 gk-fetch.mjs：先直连，连不上（node 不读 Windows 系统代理）改走终端本地中转；图片按二进制原样传。
// 出错时打出完整原因再以退出码 1 结束：12-17 玩家只看到「Node.js v26.15.0」，就是这里 fetch 超时没接住（社区评论 #34）。
import { writeFile, mkdir, stat, rename } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { gkFetch, reasonOf } from './gk-fetch.mjs';

const output = resolve('assets', 'gear');
const site = 'https://browndust2-db.souseha.com';
const images = 'https://image-bd2db.souseha.com';
const thumbnails = 'https://img-bd2db.souseha.com/images';

// 抓一个网址，失败再试一次（404 和「很久都连不上」不再试）；报错写明域名和原因，原始错误留在 cause
async function request(url, { binary = false } = {}) {
  const host = new URL(url).host;
  let last;
  for (let attempt = 0; attempt < 2; attempt++) {
    try {
      const res = await gkFetch(url, { binary });
      if (!res.ok) throw Object.assign(new Error(`${host} 返回 HTTP ${res.status}${res.note ?? ''}：${url}`), { status: res.status });
      return res;
    } catch (error) {
      last = error.status || error.message.includes(host) ? error : new Error(`${host}：${reasonOf(error)}`, { cause: error });
      if (error.status === 404 || error.giveUp) break;
      if (attempt === 0) await new Promise(done => setTimeout(done, 1000));
    }
  }
  throw last;
}

try {
if (process.argv.length !== 2) throw Error('图鉴缓存只接受公开索引，无需账号文件');
const sourceCode = (await request(`${site}/cn/weapons`)).text;
const mainPath = sourceCode.match(/\bsrc="(\/assets\/main-[\w-]+\.js)"/)?.[1];
if (!mainPath) throw Error('找不到 BD2DB 公开数据入口');
const main = (await request(site + mainPath)).text;

async function publicData(prefix) {
  const path = main.match(new RegExp(`assets/${prefix}-[\\w-]+\\.js`))?.[0];
  if (!path) throw Error(`找不到公开索引 ${prefix}`);
  return (await request(`${site}/${path}`)).text;
}

const [characters, equipment] = await Promise.all([publicData('db-characters'), publicData('db-weapons')]);
const map = { characters: {}, costumes: {}, gear: {} };
const jobs = new Map();
const add = (kind, file, urls) => {
  if (!/^[\w.-]+$/.test(file)) throw Error(`图像文件名有误 ${file}`);
  const key = `${kind}/${file}.webp`;
  jobs.set(key, urls);
  return key;
};
// 先按角色记录切开再匹配：整条正则若跨记录，会把相邻角色（如黎维塔）的 gameId 误接到前一个角色（布莱德）头上
const characterIds = new Map();
for (const record of characters.split(/(?=\{characterId:")/)) {
  const entry = record.match(/^\{characterId:"([\w-]+)"[^{}]*?originalCostumeCode:"([\w-]+)"[\s\S]*?\bgameId:"(\d+)"(?=,(?:nickname|wrongNames|costumes):)/);
  if (entry) characterIds.set(entry[1], { code: entry[2], id: Number(entry[3]) });
}
const names = new Map(Array.from(characters.matchAll(/\{characterId:"([\w-]+)",character:"[^"\\]*",character_CN:"([^"\\]+)"/g), entry => [entry[1], entry[2]]));
for (const entry of characters.matchAll(/\{costumeId:"([\w-]+)",character:"[^"\\]*",costumeName:"[^"\\]*",characterId:"([\w-]+)",costumeCode:"([\w-]+)"[\s\S]*?\bgameId:"(\d+)",avatarId:/g)) {
  const [, file, characterKey, code, gameId] = entry;
  const icon = add('portrait', file, [`${images}/characters/${file}.webp`]);
  map.costumes[Number(gameId)] = icon;
  const character = characterIds.get(characterKey);
  // 服装 gameId 去掉末两位就是所属角色 ID，不一致说明解析串号，直接中止，不写入错误映射
  if (character && Math.floor(Number(gameId) / 100) !== character.id) throw Error(`服装 ${gameId} 与角色 ${characterKey}（ID ${character.id}）不一致，公开索引解析有误`);
  if (character && (code === character.code || !map.characters[character.id])) {
    map.characters[character.id] = icon;
    if (names.has(characterKey)) map.characters[names.get(characterKey)] = icon;
  }
}
const alias = new Map(Array.from(equipment.matchAll(/\b([\w$]+)=\{weaponId:"([\w-]+)"/g), entry => [entry[1], entry[2]]));
for (const item of equipment.matchAll(/(?:\{|,)(\d+):\{weaponData:(?:[\w$]+|\{[^{}]*(?:\{[^{}]*\}[^{}]*)*\}),name:"[^"\\]*",weaponId:(?:"([\w-]+)"|([\w$]+))\}/g)) {
  const [, id, literal, variable] = item;
  const key = literal ?? alias.get(variable);
  if (key) map.gear[id] = add('equipment', key, [
    `${thumbnails}/weapons_new/thumbs/${key}_thumb.webp`, `${images}/weapons_new/images/${key}.webp`
  ]);
}
if (!map.costumes[101] || !map.gear[43013] || !map.characters[1] || characterIds.size < 80) throw Error('公开索引结构已变化');

const used = new Set(jobs.keys());
await Promise.all(['portrait', 'equipment'].map(directory => mkdir(join(output, directory), { recursive: true })));
const missing = new Set();
const queue = [...used];
await Promise.all(Array.from({ length: 10 }, async () => {
  for (let key; (key = queue.pop());) {
    const destination = join(output, key);
    if ((await stat(destination).catch(() => null))?.size > 32) continue;
    let found = false;
    for (const url of jobs.get(key)) {
      try {
        const bytes = (await request(url, { binary: true })).bytes;
        if (bytes.toString('ascii', 0, 4) !== 'RIFF' || bytes.toString('ascii', 8, 12) !== 'WEBP') continue;
        await writeFile(`${destination}.tmp`, bytes);
        await rename(`${destination}.tmp`, destination);
        found = true;
        break;
      } catch { }
    }
    if (!found) missing.add(key);
  }
}));
for (const entries of Object.values(map)) {
  for (const [id, key] of Object.entries(entries)) {
    if (missing.has(key) || !used.has(key)) delete entries[id];
  }
}
await writeFile(join(output, 'index.js.tmp'), `globalThis.BD2Art = ${JSON.stringify(map, null, 2)};\n`);
await rename(join(output, 'index.js.tmp'), join(output, 'index.js'));
console.log(`本地图像 ${used.size - missing.size}/${used.size}，失败 ${missing.size}`);
if (missing.size) console.log([...missing].join('\n'));
} catch (error) {
  // 完整原因（含调用栈和 cause）进日志 captures/logs/art-refresh.log；最后一行是给状态栏的一句话
  console.error(error?.stack ?? String(error));
  for (let cause = error?.cause; cause; cause = cause.cause) console.error(`原因：${cause?.stack ?? cause}`);
  console.error(`立绘刷新失败：${error?.message ?? error}`);
  process.exitCode = 1;   // 不立刻 process.exit：让上面的输出写完；排着队的连接还拖着进程时，2 秒后强制退出
  setTimeout(() => process.exit(1), 2000).unref();
}
