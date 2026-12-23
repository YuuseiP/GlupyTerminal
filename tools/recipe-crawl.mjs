// 抓取 GameKee BD2 wiki「角色/物品图鉴 / 食谱」每道菜的「食谱获取处」到 data/recipes.js（跑商页「食谱」页签用）
// 来源：/v1/wiki/entry 的食谱目录 + 每篇正文（正文由 tools/guide-crawl.mjs 抓到 captures/guides/lib/text/<id>.md，本脚本先让它重抓一遍）
// 用法：node tools/recipe-crawl.mjs [--cached]     --cached：不重抓正文，直接用本机已有的
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';
import { gkFetch } from './gk-fetch.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const TEXT = path.join(root, 'captures', 'guides', 'lib', 'text');
const H = { Referer: 'https://www.gamekee.com/zsca2/', 'game-alias': 'zsca2', 'User-Agent': 'Mozilla/5.0 BD2Planner', Accept: 'application/json' };

// wiki 用旧译名：词条名 → 游戏配方编号（CookingTable.Id），按材料和份数核对过
const ID = {
  蘑菇汤: 101, 炒蘑菇: 102, 巧克力面包: 103, 马铃薯汤: 104, 烤蜂蜜苹果: 105, 水果冰沙: 106,
  烤菇串: 201, 达雷普黑啤酒: 202, 桑格利亚酒: 203, 炸鲑鱼便当: 204, 哈密瓜雪酪: 205, 巧克力鸡尾酒: 206,
  豆奶酱意大利面: 301, 蘑菇烤肉牛肉火锅: 302, 蘑菇烤牛肉火锅: 302, 黑啤酒炖锅: 303, 喵拿铁: 304, 甜椒意式烘蛋: 305, 蔬菜三明治: 306, 玉米起司: 307, 酱炒牛排: 308,
  蜂蜜奶油杏仁: 309, 鲔鱼鸡胸肉三明治: 310, 火烤鱼板棒: 311, 鱼子酱蛋包饭: 312, 三角美乃滋饭团: 313,
  草药三明治: 401, 流浪美食家的烤肉: 402, 番红花甜茶: 403, 鲜血布丁: 404, 鲑鱼芥末寿司: 405, 炒马铃薯: 406, 甜辣鲜虾: 407, 凯洛养身汤: 408, 鸡肉卷: 409,
  卢戈烤山参串: 501, 煤炭饼干: 502, 闪耀西班牙蒜味虾: 503, 透明化沙拉: 504, 亚拉里克咖喱: 505, 能量藏红花烩饭: 506, 提神醒脑炖锅: 507, 魅惑三文鱼蔬菜卷: 508,
  幸运黄金披萨: 509, 能量葡萄汁: 510, 鲜奶油巧克力蛋糕: 511, 维生素B炸弹芭菲: 512, 能量松露薯条: 513, 地狱火海苔饭卷: 514,
  洛克菲勒生蚝: 515, 泰瑞丝派: 516, 三明治便当: 517, 手工蛋糕: 518, 香甜马卡龙: 519, 街头烤鸡肉串: 520, 香草牛排: 521, 冰镇甜点: 522, 炸猪排盖饭: 523, 橄榄油意面: 524, 汉堡排便当: 525,
};
// wiki 的卡带旧译名 → 卡带编号
const PACK = [['血骑士', 1], ['苍蓝魔女', 2], ['迷雾神射手', 3], ['眼镜与猫', 4], ['沙漠之花', 5], ['异教塔', 6], ['愤怒的天使', 7], ['血之狂想曲', 8], ['铁面具', 9], ['霍尔蒙克斯', 10],
  ['杰登之门', 1001], ['火片', 1002], ['不可能的美丽', 1003], ['大逃脱', 1004]];
const CAFE = 3007;   // 格鲁菲餐厅：客人相遇次数送食谱（游戏 CafeteriaCostumeTable）

// 「食谱获取处」后面那段 → { way, pack, where }。way：search 调查物 / story 主线奖励 / talent 料理天赋升级 / start 建号就有 / meet 餐厅客人 / '' wiki 没写
export function parseSource(text) {
  const raw = String(text).replace(/\|/g, ' ').replace(/\s+/g, ' ').split('食谱获取处')[1]?.trim() ?? '';
  if (!raw) return { way: '', pack: 0, where: '' };
  let m;
  if ((m = raw.match(/「(.+?)」第\s*(\d+)\s*次相遇/))) return { way: 'meet', pack: CAFE, where: m[1], need: Number(m[2]) };
  if ((m = raw.match(/料理天赋技能\s*[“"](.+?)[”"]/))) return { way: 'talent', pack: 0, where: m[1] };
  if (/首次创建账户/.test(raw)) return { way: 'start', pack: 0, where: '' };
  const pack = PACK.find(([name]) => raw.includes(name))?.[1] ?? 0;
  if (/主线(任务)?奖励/.test(raw)) return { way: 'story', pack, where: '' };
  if (!/调查/.test(raw)) return { way: '', pack, where: raw };
  // 去掉每条都一样的话（第几章、使用搜索技能、点击调查），只留地点
  const note = raw.match(/（(需要[^）]*)）/)?.[1] ?? '';
  const where = (raw.split(/(?:所在位置|获取方式)\s*[：:]/)[1] ?? '').replace(/（需要[^）]*）/, '')
    .split(/[，,。]/).map(s => s.replace(/使用搜索技能|点击调查/g, '').replace(/^\s*(第[一二三四五六七八九十]+章|外传)\s*/, '').trim())
    .map(s => PACK.reduce((t, [name]) => t.replace(new RegExp(`^${name}(游戏卡带)?`), ''), s).replace(/游戏卡带$/, '').trim()).filter(Boolean).join('，');
  return { way: 'search', pack, where, ...(note ? { note } : {}) };
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const res = await gkFetch('https://www.gamekee.com/v1/wiki/entry', { headers: H });
  let dir = null;
  const walk = o => { if (Array.isArray(o)) return o.forEach(walk); if (o && typeof o === 'object') { if (o.name === '食谱' && o.child?.length) dir = o; Object.values(o).forEach(v => { if (typeof v === 'object') walk(v); }); } };
  walk(JSON.parse(res.text).data);
  if (!dir) throw Error('wiki 目录里没找到「食谱」');
  const cids = dir.child.map(c => c.content_id).filter(Boolean);
  if (!process.argv.includes('--cached')) {
    const run = spawnSync(process.execPath, [path.join(root, 'tools', 'guide-crawl.mjs'), '--force', `--only=${cids.join(',')}`], { encoding: 'utf8' });
    if (run.status !== 0) throw Error(`正文抓取失败（退出码 ${run.status}）：\n${run.stdout}\n${run.stderr}`);
  }
  const recipes = [], odd = [];
  for (const c of dir.child) {
    const id = ID[c.name.trim()];
    if (!id) { odd.push(`${c.name}：没有对应的配方编号`); continue; }
    const file = path.join(TEXT, `${c.content_id}.md`);
    const src = c.content_id ? parseSource(fs.readFileSync(file, 'utf8')) : { way: '', pack: 0, where: '' };
    if (c.content_id && !src.way) odd.push(`${c.name}：没认出获取方式`);
    recipes.push({ id, cid: c.content_id ?? 0, ...src });
  }
  recipes.sort((a, b) => a.id - b.id);
  if (new Set(recipes.map(r => r.id)).size !== recipes.length) throw Error('有重复的配方编号');
  const day = new Date().toISOString().slice(0, 10);
  const file = path.join(root, 'data', 'recipes.js');
  fs.writeFileSync(file,
    `// 数据来源：gamekee BD2 wiki「角色/物品图鉴 / 食谱」每篇的「食谱获取处」，抓取于 ${day}；由 tools/recipe-crawl.mjs 生成，勿手改\n`
    + `// id = 游戏配方编号，cid = wiki 文章号，way = search 调查物 / story 主线奖励 / talent 料理天赋升级 / start 建号就有 / meet 餐厅客人相遇 / 空 = wiki 没写，pack = 卡带编号\n`
    + `(function (root) { const data = { fetchedAt: '${day}', recipes: [\n${recipes.map(r => '  ' + JSON.stringify(r)).join(',\n')},\n] };\n`
    + `  if (typeof module !== 'undefined' && module.exports) module.exports = data; else root.BD2Recipes = data; })(globalThis);\n`);
  console.log(`写入 ${file}：${recipes.length} 张食谱，${recipes.filter(r => !r.way).length} 张 wiki 没写获取方式`);
  if (odd.length) console.log(odd.join('\n'));
}
