// GameKee 面板模拟器 / 副词条配比器的计算逻辑，移植到本地（浏览器 / node 通用）。
// 出处：https://www.gamekee.com/zsca2/cultiva-card 页面脚本（chunk 8225，模块 12251 与 subEntry 配比器），2026-11-25 逆向。
// 本文件只放「wiki 怎么算」，不放数据；毕业 / 顶配面板数据在 data/panels.js（tools/panel-crawl.mjs 生成）。
(function (root) {
  'use strict';

  // 本地副词条编号（与快照 OPT 一致）：1 生命 2 生命% 3 攻击 4 攻击% 5 魔法力 6 魔法力% 7 物抗 8 魔抗 9 暴击率 10 爆伤
  const NAMES = { 1: '生命', 2: '生命%', 3: '攻击', 4: '攻击%', 5: '魔法力', 6: '魔法力%', 7: '物抗', 8: '魔抗', 9: '暴击率', 10: '爆伤' };
  // wiki 副词条池（顺序即 propertyData 的下标）：制作 / 专用装备用 CRAFT，魔兽装备用 BEAST，数值为单条副词条
  const POOL = [
    { id: 2, label: '生命力', craft: 10.8, beast: 8.64, pct: true },
    { id: 1, label: '生命力', craft: 96, beast: 76, pct: false },
    { id: 4, label: '攻击力', craft: 9, beast: 7.2, pct: true },
    { id: 3, label: '攻击力', craft: 12, beast: 10, pct: false },
    { id: 6, label: '魔法力', craft: 9, beast: 7.2, pct: true },
    { id: 5, label: '魔法力', craft: 12, beast: 10, pct: false },
    { id: 7, label: '防御力', craft: 4.32, beast: 3.45, pct: true },
    { id: 8, label: '魔法抵抗', craft: 4.32, beast: 3.45, pct: true },
    { id: 9, label: '致命率', craft: 3, beast: 2.4, pct: true },
    { id: 10, label: '致命伤害', craft: 18, beast: 14.4, pct: true },
  ];

  // getPropertyOptions：饰品用全池；其它部位看 mainAttr.jbnl1.label + mainAttr.jbnl2.label 拼起来的文字
  // （专武的 jbnl2 是数组，拼进去是 "undefined"，所以只看 jbnl1），带攻击力 / 防御力 → 去掉魔法力两条，否则带魔法力 / 魔法抵抗 → 去掉攻击力两条
  function subOptions(slot, mainText) {
    if (slot === 3) return POOL.slice();
    const s = String(mainText ?? '');
    const drop = s.includes('攻击力') || s.includes('防御力') ? '魔法力' : s.includes('魔法力') || s.includes('魔法抵抗') ? '攻击力' : '';
    return drop ? POOL.filter(o => o.label !== drop) : POOL.slice();
  }

  // 毕业面板里的 propertyData（三个下标）→ 本地编号与名称、单条数值
  function decodeSubs(slot, type, mainText, indices) {
    const pool = subOptions(slot, mainText);
    return (indices ?? []).map(i => {
      const o = pool[i];
      return o ? { id: o.id, name: NAMES[o.id], value: type === '魔兽' ? o.beast : o.craft } : { id: null, name: `#${i}`, value: 0 };
    });
  }

  // 精炼评分：三位 C/B/A/S = 1/2/3/4，按位置权重 1/2/3 相加（ABS = 19，BBS = 18，SSS = 24）
  const GRADE = { C: 1, B: 2, A: 3, S: 4 };
  function refineScore(abcs) {
    const s = String(abcs ?? '').toUpperCase();
    if (s.length !== 3) return 0;
    return [...s].reduce((sum, ch, i) => sum + (GRADE[ch] ?? 0) * (i + 1), 0);
  }

  // UR4 主词条精炼后数值 = 每点成长 × (精炼分 + 6)（例：攻击 2.5 × 25 = 62.5，致命伤害 3.36% × 25 = 84%）
  const GROWTH_UR4 = {
    '攻击力': 2.5, '魔法力': 2.5, '攻击力%': 1.68, '魔法力%': 1.68, '生命力': 18, '生命力%': 2,
    '防御力%': .6, '魔法抵抗%': .6, '致命伤害%': 3.36, '致命率%': .56,
  };
  function refinedMain(label, pct, abcs) {
    const g = GROWTH_UR4[`${label}${pct ? '%' : ''}`];
    return g ? +(g * (refineScore(abcs) + 6)).toFixed(2) : null;
  }

  // 致命率溢出：超过 100% 的整数部分每 1% 转成 6% 致命伤害
  function critOverflow(crit, critDamage) {
    if (!(crit > 100)) return { crit, critDamage, overflow: 0 };
    const overflow = Math.floor(crit - 100);
    return { crit: 100, critDamage: critDamage + 6 * overflow, overflow };
  }

  // 副词条配比器（wiki ge/be）：总条数 total 在「固定值 / 百分比 / 致命伤害」三类里穷举，取期望伤害最大的分配。
  // mode 1 = 攻击（魔法）输出带爆伤，2 = 固伤（不吃爆伤），3 = 生命 c。F0/P0/D0 为不含副词条时的固定值、百分比（小数）、爆伤（小数）。
  function ratio({ F0, P0, D0, mode = 1, total = 15 }) {
    const hp = mode === 3;
    const step = hp ? 98 : 12, pstep = hp ? .108 : .09, dstep = .18;
    let best = -1, pick = [0, 0, 0];
    for (let f = 0; f <= total; f++) for (let p = 0; p <= total - f; p++) {
      const d = total - f - p;
      const power = Math.floor((F0 + f * step) * (1 + P0 + p * pstep));
      const value = mode === 2 ? power : power * (1 + D0 + d * dstep);
      if (value > best) { best = value; pick = [f, p, d]; }
    }
    return { flat: pick[0], percent: pick[1], crit: pick[2], value: best };
  }

  // 毕业面板的「推荐配比」文字（如「百分比魔法」「致命伤害」）→ 本地编号
  function ratioIds(text) {
    const s = String(text ?? '').replace(/\s/g, '');
    const ids = [];
    const pct = /%|％|百分比/.test(s);
    if (/致命伤害|暴击伤害|爆伤/.test(s)) ids.push(10);
    if (/致命率|暴击率/.test(s)) ids.push(9);
    if (/魔法抵抗|魔抗/.test(s)) ids.push(8);
    if (/防御|物抗/.test(s)) ids.push(7);
    const flat = /固定|数值/.test(s);
    // 只写「攻击力」「魔法力」时按百分比算（wiki 配比器只在固定值与百分比之间二选一，标题里不写百分比的都是百分比推荐）
    for (const [re, p, f] of [[/魔法(?!抵抗)/, 6, 5], [/攻击/, 4, 3], [/生命|血/, 2, 1]]) {
      if (!re.test(s)) continue;
      if (pct || !flat) ids.push(p);
      if (flat) ids.push(f);
    }
    return ids;
  }

  // wiki 词条名 + 数值（带不带 %）→ 本地编号
  function labelId(label, value) {
    const pct = String(value ?? '').includes('%');
    const s = String(label ?? '');
    if (s.includes('致命伤害') || s.includes('暴击伤害')) return 10;
    if (s.includes('致命率') || s.includes('暴击率')) return 9;
    if (s.includes('魔法抵抗')) return 8;
    if (s.includes('防御')) return 7;
    if (s.includes('魔法力')) return pct ? 6 : 5;
    if (s.includes('攻击力')) return pct ? 4 : 3;
    if (s.includes('生命力')) return pct ? 2 : 1;
    return null;
  }

  // 一个角色的毕业面板 → 「要刷的词条」：配比里写的（毕业配比）+ 毕业 / 顶配面板里实际放的；配比为空或写「无 / 别刷」= 任意词条
  function wantFromPanel(role) {
    const grad = role?.grad;
    if (!grad) return null;
    const ratioText = (grad.ratio ?? []).map(([k, v]) => `${k}${v ? ` ${v}` : ''}`.trim()).join('，');
    const primary = [...new Set((grad.ratio ?? []).flatMap(([k]) => ratioIds(k)))];
    if (!primary.length) return { any: true, primary: [], ids: [], ratioText, tips: grad.tips ?? '' };
    const seen = [...(grad.slots ?? []), ...(role.top?.slots ?? [])].flatMap(s => s?.subs ?? []);
    const topRatio = (role.top?.ratio ?? []).flatMap(([k]) => ratioIds(k));
    const ids = [...new Set([...primary, ...topRatio, ...seen])].filter(Boolean);
    return { any: false, primary, ids, ratioText, tips: grad.tips ?? '' };
  }

  const api = { NAMES, POOL, labelId, wantFromPanel, subOptions, decodeSubs, refineScore, refinedMain, critOverflow, ratio, ratioIds, GROWTH_UR4 };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2WikiCalc = api;
})(globalThis);
