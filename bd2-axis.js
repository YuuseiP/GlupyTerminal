// 选轴推荐（v5 第 2 批）：拿 GameKee 攻略的排轴和我的账号快照对比，判断「这条轴我能不能抄」。浏览器 / node 通用。
// 输入：bd2-guide.js 组装好的攻略（assembleGuide 输出，排轴带 sp / lv / pot / panel），快照，wiki 行 window.BD，BD2Outfit.matchSnapshot。
// 口径（docs/planner/v5-rebuild.md §3–§4）：
//   - 缺角色、缺服装 → blocked（排在最后，仍展示）。
//   - 能不能抄只看 SP / CD（用户 2026-11-26 定）：按我的破度和已点的减费 / 减 CD 潜能算出每个技能的实际 SP 和 CD，
//     我的剩余 SP_r = 攻略 spRemaining_r − 我比作者累计多花的 SP，差任何一点或技能没转好都算抄不了（sp）。
//   - 破度比作者低本身不挡抄轴（它对 SP / CD 的影响已在上一条算进去），和潜能、面板、抗性一样算养成差距 → growth，只标出来。
//   - 能抄的（ok / growth）按标题分数从高到低，其后 sp（按缺口从小到大）、blocked。默认选能抄的最高分；一条都没有时选差距最小的。
(function (root) {
  'use strict';

  // ---------- 玩法 ----------
  const MODES = [
    { key: 'fiend', name: '魔兽讨伐', re: /魔兽/ },
    { key: 'guild', name: '公会会战', re: /会战/, cap: 30, start: 15 },
    { key: 'challenge', name: '挑战战斗', re: /挑战战斗/ },
    { key: 'pvp', name: 'PVP', re: /pvp|竞技场|镜中/i, auto: true },
    // 战术教材：官方固定角色，不看账号、不配装，只在战斗界面按攻略换位和选技能（697611）
    { key: 'tactic', name: '战术教材', re: /战术教材/, auto: true },
    { key: 'other', name: '卡带与其他', re: /./ },
  ];
  const MODE_BY_KEY = new Map(MODES.map(m => [m.key, m]));
  function modeOf(title, category = '') {
    const s = `${title} ${category}`;
    for (const m of MODES) if (m.key !== 'other' && m.re.test(s)) return m.key;
    return 'other';
  }
  // 标题里的分数：「（151e）」「超杀48.5e+」「120亿」→ 亿
  function scoreOf(...texts) {
    for (const t of texts) {
      const m = String(t ?? '').match(/(\d+(?:\.\d+)?)\s*(?:e|E|亿)/);
      if (m) return Number(m[1]);
    }
    return null;
  }
  const TIERS = ['低保', '标准', '超杀', '卷分'];
  function tierOf(section = '', title = '') {
    const s = `${section} ${title}`;
    if (/卷分|冲榜|极限/.test(s)) return '卷分';
    if (/超杀/.test(s)) return '超杀';
    if (/低保|萌新|低配|平民|入门/.test(s)) return '低保';
    if (/标准|常规|通用/.test(s)) return '标准';
    return section ? section.replace(/轴$/, '') : '其他';
  }
  const DIFF = /绝望|噩梦|地狱|挑战|困难|普通/;
  function difficultyOf(title = '') { const m = String(title).match(DIFF); return m ? m[0] : ''; }

  // ---------- 账号 ----------
  const SKILL_NODE = /CpntSpDecreaseNode|CpntCoolDownDecreaseNode|CpntBuffModifyNode|CpntAttackRangeNode|CpntBuffAddNode/;
  const nums = s => String(s ?? '').split('/').map(Number);
  function prepare(snapshot, rows, outfitApi) {
    const rowByCode = new Map((rows ?? []).map(r => [`${r[15]}-${r[16]}`, r]));
    const nameByCid = new Map();
    for (const r of rows ?? []) if (!nameByCid.has(String(r[15]))) nameByCid.set(String(r[15]), r[0]);
    const matched = outfitApi && snapshot ? outfitApi.matchSnapshot(snapshot) : { outfits: {} };
    const charByUid = new Map((snapshot?.characters ?? []).map(c => [c.UniqueCharId, c]));
    const costumes = new Map(), chars = new Map();
    const taken = new Map(); // 快照服装实例 → 已对上的服装代码；adopt 给 wiki 没收录的服装找对应时要避开这些
    for (const [code, o] of Object.entries(matched.outfits ?? {})) {
      const row = rowByCode.get(code);
      if (!row) continue;
      const skill = (o.nodes ?? []).filter(n => SKILL_NODE.test(n.type));
      let spDec = 0, cdDec = 0, spFull = 0, cdFull = 0;
      for (const n of skill) {
        const sp = Number(n.definition?.SpDecreaseValue) || 0, cd = Number(n.definition?.CooldownDecreaseValue) || 0;
        spFull += sp; cdFull += cd;
        if (n.unlocked) { spDec += sp; cdDec += cd; }
      }
      const sp = nums(row[13]), cd = nums(row[14]);
      // 快照没有技能树（没点开过）时退回 wiki：+5 与满潜的差即满潜减费 / 减 CD
      if (!skill.length) { spFull = Math.max(0, (sp[5] || 0) - (sp[6] || 0)); cdFull = Math.max(0, (cd[5] || 0) - (cd[6] || 0)); }
      costumes.set(code, {
        code, row, sp, cd, level: Math.max(0, Math.min(5, Number(o.Level) || 0)), skin: row[4], who: row[0],
        burst: Math.max(0, Number(o.BurstLevel) || 0), // 已解锁的最高爆发级（攻略里的「N 火」）
        spDec, cdDec, spFull, cdFull, pot: skill.filter(n => n.unlocked).length, potMax: skill.length || 3,
        spNode: skill.some(n => n.type === 'CpntSpDecreaseNode'), cdNode: skill.some(n => n.type === 'CpntCoolDownDecreaseNode'),
      });
      taken.set(o.instance, code);
      const ch = charByUid.get(o.UseUniqueCharId);
      if (ch) chars.set(String(row[15]), ch);
    }
    // 快照里剧情试用角色（Temporary、没有服装）和正式角色重名（艾玛、悠丝缇亚等十来个）：正式的排在后面，盖掉试用的
    const formal = c => (c.Normal !== false && !c.Temporary ? 1 : 0);
    const charByName = new Map((snapshot?.characters ?? []).slice().sort((a, b) => formal(a) - formal(b)).map(c => [nameKey(c.name), c]));
    const wikiCids = new Set((rows ?? []).map(r => String(r[15])));
    return { rowByCode, nameByCid, costumes, chars, snapshot, rows, charByName, wikiCids, taken };
  }
  const nameKey = n => String(n ?? '').replace(/[\s·・]/g, '').replace(/娅/g, '亚');
  // wiki 数据表（data/part*.js）没收录的服装对不上服装行，这里直接对快照。两种情况：
  //   - 整名角色都没收录（克莱、辛西亚、卢克雷齐亚、3★ 的艾玛…），原来一律判「缺角色」；
  //   - 角色收录了、新服装还没录入，攻略排轴却已经在用它的代码（神圣悠丝缇亚 626508-2「纯白圣诞」），原来一律判「缺服装」。
  // 角色按攻略成员名对快照；服装按攻略自带的服装名对快照服装。这类服装没有 wiki 的 SP / CD，不做费用检查（check 的 notes 里会说明）。
  // wiki 表里有这一行的代码不走这里：有行说明 matchSnapshot 已经按名字对过，没对上就是真的没有
  function adopt(ctx, axis) {
    const taken = ctx.taken ??= new Map();
    for (const team of axis.battle?.teams ?? []) for (const m of team.members ?? []) {
      const cid = String(m.cid ?? '');
      if (!cid) continue;
      const ch = ctx.chars.get(cid) ?? ctx.charByName?.get(nameKey(m.name));
      if (!ch) continue;
      ctx.chars.set(cid, ch);
      const codes = new Set([m.code, ...(m.skins ?? []).map(x => x.code)].filter(Boolean));
      for (const t of axis.battle.teams) for (const mm of t.members ?? []) if (String(mm.cid) === cid) for (const x of mm.skins ?? []) if (x.code) codes.add(x.code);
      for (const acts of team.rounds ?? []) for (const a of acts) if (String(a.cid) === cid && a.code) codes.add(a.code);
      const unknown = [...codes].filter(code => !ctx.costumes.has(code) && !ctx.rowByCode.has(code));
      if (!unknown.length) continue;
      const mine = (ctx.snapshot?.costumes ?? []).filter(o => o.UseUniqueCharId === ch.UniqueCharId);
      // 快照序号（Id 末两位）和 GameKee「角色-序号」多数一致，但不是全部（马莫尼勒「奇迹海洋」快照是 3、wiki 是 2）：
      // 这名角色已对上的服装里只要有一套不一致，就不按序号认
      const idxOk = mine.every(o => { const c = taken.get(o.instance); return !c || Number(String(c).split('-')[1]) === Number(o.Id) % 100; });
      for (const code of unknown) {
        // 已经对上别的代码的服装不能再认一次
        const free = mine.filter(o => !taken.has(o.instance));
        const left = unknown.filter(c => !ctx.costumes.has(c)).length;
        const skinName = (axis.battle.teams.flatMap(t => t.members ?? []).flatMap(mm => mm.skins ?? []).find(x => x.code === code && x.name) ?? {}).name;
        const key = n => String(n ?? '').replace(/[\s·・「」]/g, '');
        // 先按服装名；攻略不带服装名时（v3 攻略、wiki 还没录入的新服装）按序号；
        // 都对不上时，攻略只剩这一套没认出来、我也只剩一套没对上，就认作同一套
        const idx = Number(String(code).split('-')[1]);
        const o = (skinName ? free.find(c => key(c.name) === key(skinName)) ?? free.find(c => key(c.name).includes(key(skinName)) || key(skinName).includes(key(c.name))) : idxOk ? free.find(c => Number(c.Id) % 100 === idx) : null)
          ?? ((skinName ? mine.length === 1 && codes.size === 1 : left === 1) && free.length === 1 ? free[0] : null);
        if (!o) continue;
        taken.set(o.instance, code);
        const skill = (o.nodes ?? []).filter(n => SKILL_NODE.test(n.type));
        ctx.costumes.set(code, { code, row: null, sp: [], cd: [], level: Math.max(0, Math.min(5, Number(o.Level) || 0)), skin: o.name, who: ch.name, burst: Math.max(0, Number(o.BurstLevel) || 0),
          spDec: 0, cdDec: 0, spFull: 0, cdFull: 0, pot: skill.filter(n => n.unlocked).length, potMax: skill.length || 3, spNode: false, cdNode: false, noWiki: true, guess: !skinName });
      }
    }
  }
  const liveStat = (ch, key) => Number((ch?.liveEquippedStats ?? ch?.currentStats ?? {})[key]) || 0;

  // ---------- SP / CD ----------
  function costOf(ctx, code, lv, pot, mine) {
    const info = ctx.costumes.get(code);
    const row = info?.row ?? ctx.rowByCode.get(code);
    if (!row) return null;
    const sp = info?.sp ?? nums(row[13]), cd = info?.cd ?? nums(row[14]);
    if (mine) {
      if (!info) return null;
      return { sp: (sp[info.level] ?? sp[0]) - info.spDec, cd: (cd[info.level] ?? cd[0]) - info.cdDec, guess: false };
    }
    const L = Math.max(0, Math.min(5, lv ?? 5));
    const spFull = info ? info.spFull : Math.max(0, (sp[5] || 0) - (sp[6] || 0));
    const cdFull = info ? info.cdFull : Math.max(0, (cd[5] || 0) - (cd[6] || 0));
    const p = pot ?? 3;
    // 作者只点了 1–2 个技能潜能时不知道点的是哪个：按点了减费 / 减 CD 算（对我更严格），标「推测」
    const dec = p >= 3 ? 1 : p <= 0 ? 0 : 1;
    return { sp: (sp[L] ?? sp[0]) - dec * spFull, cd: (cd[L] ?? cd[0]) - dec * cdFull, guess: p > 0 && p < 3 && (spFull > 0 || cdFull > 0) };
  }

  function skinLabel(ctx, code) {
    const row = ctx.rowByCode.get(code);
    const info = row ? null : ctx.costumes.get(code);
    return row ? `${row[0]}「${row[4]}」` : info ? `${info.who}「${info.skin}」` : code;
  }

  // 一支队伍的回合检查：时间线 + SP 缺口 + CD 没转好
  function checkTeam(team, ctx, mode) {
    const cap = MODE_BY_KEY.get(mode)?.cap ?? Math.max(20, ...(team.sp ?? []).filter(Number.isFinite));
    const rounds = team.rounds ?? [];
    const spRows = [];
    const contrib = new Map(); // code → 累计多花的 SP
    let surplus = 0, firstShort = null, guess = false, missingSp = false;
    rounds.forEach((acts, r) => {
      let delta = 0;
      const parts = [];
      for (const a of acts) {
        if (a.pet || a.act !== 'skill' || !a.code) continue;
        const mine = costOf(ctx, a.code, null, null, true), author = costOf(ctx, a.code, a.lv, a.pot, false);
        if (!mine || !author) continue;
        if (author.guess) guess = true;
        const d = mine.sp - author.sp;
        if (d) { delta += d; parts.push({ code: a.code, d }); contrib.set(a.code, (contrib.get(a.code) ?? 0) + d); }
      }
      surplus -= delta;
      const authorSp = team.sp?.[r];
      if (Number.isFinite(authorSp)) surplus = Math.min(surplus, cap - authorSp);
      else missingSp = true;
      const mineSp = Number.isFinite(authorSp) ? authorSp + surplus : null;
      const short = mineSp != null ? mineSp < 0 : surplus < 0;
      if (short && firstShort == null) firstShort = { round: r, lack: mineSp != null ? -mineSp : -surplus, parts };
      spRows.push({ round: r, author: Number.isFinite(authorSp) ? authorSp : null, mine: mineSp, extra: -surplus, delta, short });
    });
    // CD：同一套服装两次放技能之间的回合差。库里统计「间隔 − 冷却」的众数是 −1（冷却 c 的技能隔 c − 1 回合可再放）；
    // 作者间隔比这还短说明靠队友减 CD，我也吃得到。所以只在我的 CD 比作者长、且作者没有富余时判没转好。
    const cdIssues = [];
    const last = new Map();
    rounds.forEach((acts, r) => {
      for (const a of acts) {
        if (a.pet || a.act !== 'skill' || !a.code) continue;
        if (last.has(a.code)) {
          const prev = last.get(a.code);
          const mine = costOf(ctx, a.code, null, null, true), author = costOf(ctx, a.code, prev.lv, prev.pot, false);
          if (mine && author) {
            const diff = mine.cd - author.cd, slack = (r - prev.r) - (author.cd - 1);
            if (diff > 0 && diff > Math.max(slack, 0)) cdIssues.push({ round: r, code: a.code, mine: mine.cd, author: author.cd, need: diff - Math.max(slack, 0) });
          }
        }
        last.set(a.code, { r, lv: a.lv, pot: a.pot });
      }
    });
    return { spRows, firstShort, contrib, cdIssues, guess, missingSp, cap };
  }

  // SP 缺口的原因与补法：「第 5 回合差 2 SP：海伦娜「客栈晴晖」+2，攻略是 +4，少一档减费；升到 +4 或点减费潜能可补上」
  function spAdvice(ctx, team, code) {
    const info = ctx.costumes.get(code);
    if (!info) return '';
    const acts = (team.rounds ?? []).flat().filter(a => a.code === code && a.act === 'skill');
    const lv = Math.max(...acts.map(a => a.lv ?? 5)), pot = Math.max(...acts.map(a => a.pot ?? 3));
    const bits = [], fixes = [];
    if (info.level < lv && (info.sp[info.level] ?? 0) > (info.sp[lv] ?? 0)) {
      const cuts = info.sp[info.level] - info.sp[lv];
      bits.push(`破度 +${info.level}，攻略是 +${lv}，少 ${cuts} 档减费`);
      let fix = null;
      for (let L = info.level + 1; L <= lv; L++) if (info.sp[L] - info.spDec <= costOf(ctx, code, lv, pot, false).sp) { fix = L; break; }
      fixes.push(`升到 +${fix ?? lv}`);
    }
    if (info.spDec < info.spFull && pot > 0) { bits.push(`减费潜能没点（攻略点了 ${pot}/3）`); fixes.push('点减费潜能'); }
    if (!bits.length) return `${skinLabel(ctx, code)}比攻略贵`;
    return `${skinLabel(ctx, code)}${bits.join('，')}；${fixes.join('或')}可补上`;
  }
  function cdAdvice(ctx, code) {
    const info = ctx.costumes.get(code);
    if (!info) return '';
    const fixes = [];
    if (info.cdDec < info.cdFull) fixes.push('点减 CD 潜能');
    for (let L = info.level + 1; L <= 5; L++) if (info.cd[L] < info.cd[info.level]) { fixes.push(`升到 +${L}`); break; }
    return fixes.length ? `${fixes.join('或')}可补上` : '只能换轴或调整出手回合';
  }

  // ---------- 文字里的硬性要求 ----------
  const HARD = /刚需|必须|至少|需要|要求|不能|只能|必带|≥|>=|以上|以下|满潜|全点|抗/;
  function textLines(axis) {
    return `${axis.text ?? ''}\n${axis.foldText ?? ''}\n${axis.battle?.desc ?? ''}`
      .split(/\n|。|；|;/).map(s => s.trim()).filter(s => s && s.length < 120 && s !== axis.title && !/^队伍代码|^配置[:：]?$/.test(s));
  }
  function membersOf(axis, skip) {
    return (axis.battle?.teams ?? []).filter(t => !skip?.has(t.index)).flatMap(t => t.members);
  }
  function findMember(axis, name) {
    const all = (axis.battle?.teams ?? []).flatMap(t => t.members.map(m => ({ ...m, team: t })));
    const n = String(name).replace(/[\s「」]/g, '');
    return all.find(m => m.name === n) ?? all.find(m => n.includes(m.name) || m.name.includes(n)) ?? null;
  }
  function memberCodes(member) {
    const codes = new Set([member.code, ...(member.skins ?? []).map(s => s.code)]);
    for (const acts of member.team?.rounds ?? []) for (const a of acts) if (a.cid === member.cid && a.code) codes.add(a.code);
    return [...codes].filter(Boolean);
  }

  // ---------- 「N 火」= N 级爆发 ----------
  // 攻略库里的「3火」都是「这套服装开到 3 级爆发」（爆发用火种解锁；快照 costumes[].BurstLevel = 已解锁的最高级），「无火」= 不开爆发。
  // 实际写法：「黑妹和斐杰刚需3火」「克蕾西亚刚需3级爆发」「木乃伊皮刚需爆发1」「13T海伦娜2火」「冰盾至少开2火，建议3火」
  // 「帕莱特3火不必要，1火就够」「（刚需3火）」（省略主语，沿用前一句的人）。
  // 和「刚需 X+N」一样只打 ✓ / ✗、不挡抄轴：少开的爆发只少这部分效果，SP 会比攻略多剩（SP / CD 检查不受影响）。
  const guideLib = () => root.BD2Guide ?? (typeof module !== 'undefined' && module.exports ? (() => { try { return require('./bd2-guide.js'); } catch { return null; } })() : null);
  let aliasList = null;
  const aliases = () => (aliasList ??= Object.entries(guideLib()?.CHAR_ALIASES ?? {}).filter(([a]) => a.length >= 2).sort((a, b) => b[0].length - a[0].length));
  const skinHints = () => guideLib()?.BINDING_HINTS ?? {};
  const CN_NUM = { 一: 1, 二: 2, 两: 2, 三: 3 };
  // 「3火」「三火」「3级爆发」「爆发1」；排除「3火轴」「火种 / 火属性」、「爆发1：火焰左侧变白」这种说明
  const BURST_RE = /(?<![\d.])([1-3一二两三])\s*(?:火(?![种属系力轴兔焰把])|级(?:的)?爆发)|爆发\s*([1-3])(?!\s*[:：级])/g;
  const BURST_VERBS = /刚需|必须|必点|必备|至少|需要|要|开了|开到|开|点出|点满|点|全程|最好|都|的|有|但是|并且|而且|爆发|只|输出[:：]?|辅助[:：]?/g;
  const commonLen = (a, b) => {
    let best = 0;
    for (let i = 0; i < a.length; i++) for (let j = 0; j < b.length; j++) { let k = 0; while (a[i + k] && a[i + k] === b[j + k]) k++; if (k > best) best = k; }
    return best;
  };
  // 简称和服装名够像：公共片段 ≥ 3 字，或简称整个（2 字）都在服装名里（「客栈」→「客栈晴晖」）；「魔法棉被」和「魔法匠心」只共「魔法」两字，不算
  const skinLike = (q, name) => { const n = commonLen(q, name); return n >= 3 || (n >= 2 && n === q.length) ? n : 0; };
  function axisMembers(axis) {
    return (axis.battle?.teams ?? []).flatMap(t => (t.members ?? []).map(m => ({ ...m, team: t })));
  }
  function skinsOf(ctx, m) {
    return memberCodes(m).map(code => ({ code, name: m.skins?.find(s => s.code === code)?.name || ctx.rowByCode.get(code)?.[4] || ctx.costumes.get(code)?.skin || '' }));
  }
  // 一段文字里点名的服装：「原皮」= 序号 1；「泳装 / 婚皮…」按 bd2-guide.js 的 BINDING_HINTS；否则和服装名有 ≥ 2 字的公共片段（「客栈」→「客栈晴晖」）
  function pickSkin(ctx, m, text) {
    const skins = skinsOf(ctx, m).filter(s => s.name);
    if (!text) return null;
    if (/原皮/.test(text)) { const s = skins.find(x => /-1$/.test(x.code)); if (s) return s; }
    for (const [key, words] of Object.entries(skinHints())) {
      if (!text.includes(key)) continue;
      const s = skins.find(x => words.some(w => w !== '__BASE__' && x.name.includes(w)));
      if (s) return s;
    }
    const q = text.replace(BURST_VERBS, '').replace(/[\s:：+＋\d]/g, '');
    let best = null, len = 0;
    for (const s of skins) { const n = skinLike(q, s.name); if (n > len) { best = s; len = n; } }
    return best;
  }
  // 「黑妹和斐杰」「佣兵内肯达莉亚刚需点出范围」「客栈」→ [{ member, skin }]；认不出的人（黑妹、bo 这类没收录的昵称）跳过
  function whoIn(axis, ctx, seg) {
    const all = axisMembers(axis);
    const out = [];
    for (const part of String(seg ?? '').split(/和|与|、|\/|跟|及/)) {
      const raw = part.replace(/^\s*(?:第?\s*\d+\s*(?:t|回合)|\d+\s*队|全队|全员)\s*/i, '').trim();
      if (!raw) continue;
      const k = foldName(raw);
      let member = all.filter(m => m.name && k.includes(foldName(m.name))).sort((a, b) => b.name.length - a.name.length)[0] ?? null;
      let rest = member ? raw.replace(member.name, '') : raw;
      if (!member) for (const [alias, to] of aliases()) {
        if (!raw.toLowerCase().includes(alias.toLowerCase())) continue;
        const m = all.find(x => x.name === to);
        if (m) { member = m; break; }
      }
      if (member) { out.push({ member, skin: pickSkin(ctx, member, rest) }); continue; }
      // 只写了服装简称：在全部成员的服装里找唯一一个公共片段最长的
      const q = raw.replace(BURST_VERBS, '').replace(/[\s:：+＋\d]/g, '');
      if (q.length < 2) continue;
      let best = null, len = 0, tie = false;
      for (const m of all) for (const s of skinsOf(ctx, m)) {
        if (!s.name) continue;
        const n = skinLike(q, s.name);
        if (n > len) { best = { member: m, skin: s }; len = n; tie = false; } else if (n && n === len && best && best.member.cid !== m.cid) tie = true;
      }
      if (best && !tie) out.push(best);
    }
    return out.filter((w, i) => out.findIndex(x => x.member.cid === w.member.cid && x.skin?.code === w.skin?.code) === i);
  }
  // 一行攻略文字 → 爆发要求，累计进 state；返回 { any: 解析出了谁, missed: 有几处「N 火」认不出是谁（黑妹、bo 这类昵称）}
  function burstLine(axis, ctx, line, state) {
    let last = null, any = false, missed = 0;
    for (const clause of line.split(/[，,；;。！!？?（）()【】[\]]/)) {
      const c = clause.trim();
      if (!c) continue;
      const neg = /不必要|不刚需|没必要|不需要|不用开|可不开|可以不开|不开也|不重要|作用不大|不是必须|别开/.test(c);
      const soft = /建议|最好|推荐|可以|可选|尽量|也可|如果|见仁见智/.test(c);
      const enough = /就够|即可|就行|足够/.test(c);
      const hits = [...c.matchAll(BURST_RE)];
      if (!hits.length) {
        // 「小公主1火（不刚需）」「帕莱特3火（可不开）」：否定写在后面的括号里，作用于前一句的人
        if (neg && last) relax(state, last, 0, line);
        // 一句里点了几个人（「魅魔只用到了泳装和花嫁」）时，后面省略主语的句子不知道指谁，不沿用
        const w = whoIn(axis, ctx, c);
        if (w.length) last = w.length === 1 ? w[0] : null;
        continue;
      }
      let from = 0;
      for (const h of hits) {
        const n = Number(h[1] ? (CN_NUM[h[1]] ?? h[1]) : h[2]);
        const seg = c.slice(from, h.index);
        from = h.index + h[0].length;
        let who = whoIn(axis, ctx, seg);
        // 省略主语（「（刚需3火）」「至少2级爆发」「1火就够」「泳装需要开3火」）：沿用前一句的人，服装按本句的简称再挑
        const bare = seg.replace(/^\s*(?:第?\s*\d+\s*(?:t|回合)|[\d一二三]+\s*队)\s*/i, '').replace(/^(?:然后|还有|另外|以及|其中|再)/, '').replace(BURST_VERBS, '').replace(/[\s:：+＋]/g, '');
        const hintOnly = !!bare && Object.prototype.hasOwnProperty.call(skinHints(), bare);
        if (!who.length && last && (!bare || hintOnly)) who = [{ member: last.member, skin: pickSkin(ctx, last.member, bare) ?? last.skin }];
        // 只写了服装类别、前面也没点名（「泳装开3火」）：阵容里只有一名角色有这类服装时就是他；「原皮」人人都有，仍列为待核对
        if (!who.length && hintOnly) {
          const hits = [...new Map(axisMembers(axis).map(m => [String(m.cid), m])).values()].map(m => ({ member: m, skin: pickSkin(ctx, m, bare) })).filter(x => x.skin);
          if (hits.length === 1) who = hits;
        }
        if (!who.length) {
          if (neg || soft || !(n > 0)) continue;
          // 攻略昵称认不出是谁（冰盾、黑妹、bo…，bd2-guide.js 的昵称表没收录）：照样列出来，不打勾也不打叉
          if (bare && bare.length <= 8 && !/^(?:主c|副c|c位|辅助|输出|全员|全队|大家|其他|其余)$/i.test(bare)) {
            const u = state.unnamed.get(bare);
            if (!u || u.n < n) state.unnamed.set(bare, { n, line });
            any = true;
          } else missed++;
          last = null;
          continue;
        }
        last = who.length === 1 ? who[0] : null;
        any = true;
        for (const w of who) {
          if (neg) { relax(state, w, 0, line); continue; }
          if (enough) { relax(state, w, n, line); continue; }
          if (soft) continue;
          const key = `${w.member.cid}:${w.skin?.code ?? ''}`;
          const prev = state.need.get(key);
          if (!prev || prev.n < n) state.need.set(key, { ...w, n, line });
        }
      }
    }
    return { any, missed };
  }
  // 作者放宽的（「不必要」= 0，「N 火就够」= N）：按「角色:服装」记，同一处取最高的就够级数
  function relax(state, w, n, line) {
    const key = `${w.member.cid}:${w.skin?.code ?? ''}`;
    const r = state.relaxed.get(key);
    if (!r || r.n < n) state.relaxed.set(key, { ...w, n, line });
  }
  // 累计的爆发要求 → 打勾项。作者说「不必要 / N 火就够」的按就够的级数算（0 = 不要求）；只说了人没说服装的放宽，对这人所有服装都算
  function burstReqs(ctx, state) {
    const relaxedOf = x => state.relaxed.has(`${x.member.cid}:${x.skin?.code ?? ''}`) || state.relaxed.has(`${x.member.cid}:`)
      || (!x.skin && [...state.relaxed.values()].some(r => r.member.cid === x.member.cid));
    const list = [...state.need.values()].filter(x => !relaxedOf(x));
    for (const r of state.relaxed.values()) if (r.n > 0) list.push({ ...r, enough: true });
    const unnamed = [...state.unnamed].map(([name, { n, line }]) => ({
      ok: null, kind: 'burst', n, codes: [], line, text: `${name} ${n} 火（${n} 级爆发）`,
      note: Object.prototype.hasOwnProperty.call(skinHints(), name) ? `只写了「${name}」、没写是哪名角色，请对照阵容自己核对爆发等级` : '攻略用的昵称认不出是哪名角色，请对照阵容自己核对爆发等级',
    }));
    return list.map(({ member, skin, n, line, enough }) => {
      // 没点名服装时：排轴里这名角色开过爆发的服装优先，否则他用到的全部服装，取我开得最高的那套
      const all = memberCodes(member);
      const burstCodes = all.filter(code => (member.team?.rounds ?? []).flat().some(a => a.code === code && a.burst > 0));
      const codes = skin ? [skin.code] : burstCodes.length ? burstCodes : all;
      const owned = codes.map(code => ctx.costumes.get(code)).filter(Boolean);
      const mine = owned.length ? Math.max(...owned.map(i => i.burst ?? 0)) : -1;
      const label = `${member.name}${skin?.name ? `「${skin.name}」` : ''}`;
      return {
        ok: mine >= n, kind: 'burst', n, codes, line,
        text: `${label} ${n} 火（${n} 级爆发）${enough ? '，作者说这样就够' : ''}`,
        note: mine < 0 ? '没有这套服装' : mine >= n ? `我的已开到 ${mine} 级` : `我的只开到 ${mine} 级，还差 ${n - mine} 级要用火种开（不挡抄轴：少开的爆发只少这部分效果，SP 会比攻略多剩）`,
      };
    }).concat(unnamed);
  }

  // ---------- 连携（连锁）层数要求 ----------
  // 写法：「连携 ≤ 20」「连锁不能超过6」「将连锁控制在7hit以下」「连锁＜7」「造成15连锁触发」「低连携」。
  // 判断要知道每套服装技能打几段（连击数），wiki 表没有这一列，所以只列出来、标「缺连击数据」，不打勾也不打叉。
  const CHAIN_W = '(?:连携|连锁|连击)';
  const CHAIN_MAX = new RegExp(`${CHAIN_W}[^，,。；;\\d]{0,6}?(?:≤|<=|＜=|⩽|不超过|不能超过|不要超过|别超过|小于等于|不高于|控制在)\\s*(\\d+)`);
  const CHAIN_LT = new RegExp(`${CHAIN_W}\\s*(?:数|层数|数量)?\\s*[<＜]\\s*(\\d+)`);
  const CHAIN_BELOW = /(\d+)\s*(?:层|段|次|hit)?\s*(?:连携|连锁|连击)?\s*(?:及以下|以下|以内)/i;
  const CHAIN_MIN = [
    new RegExp(`(\\d+)\\s*(?:层|段|hit)?\\s*(?:以上)?\\s*${CHAIN_W}\\s*(?:及以上|以上|触发|启动)`),
    new RegExp(`(?:造成|叠到|叠满|打出|叠加|达到)\\s*(\\d+)\\s*(?:层|段|hit)?\\s*(?:及以上|以上)?\\s*的?\\s*${CHAIN_W}`),
    new RegExp(`${CHAIN_W}\\s*(?:数|层数)?\\s*(?:≥|>=|达到|叠到)\\s*(\\d+)`),
  ];
  const CHAIN_NOTE = '缺连击数据，没法自动核对：wiki 表没有各服装技能的攻击段数，算不出每回合我方叠了几层连携；按攻略原样站位、出手顺序照抄，并对照原图确认';
  function chainReq(line, scope = '') {
    if (!/连携|连锁|连击/.test(line)) return null;
    let m, text = '';
    if ((m = line.match(CHAIN_MAX))) text = `连携 ≤ ${m[1]}`;
    else if ((m = line.match(CHAIN_LT))) text = `连携 < ${m[1]}`;
    else if ((m = line.match(CHAIN_BELOW))) text = `连携 ≤ ${m[1]}`;
    else if ((m = CHAIN_MIN.map(re => line.match(re)).find(Boolean))) text = `连携 ≥ ${m[1]}`;
    else if (/低连携|低连锁|低连击/.test(line)) text = '低连携（没写具体层数）';
    else return null;
    return { ok: null, kind: 'chain', text: `${text}${scope}`, note: `${CHAIN_NOTE}。原文：${line.length > 60 ? `${line.slice(0, 60)}…` : line}`, line };
  }

  function parseHard(axis, ctx, globalText = '') {
    const reqs = [], unknown = [];
    const skip = new Set(axis.rules?.skipTeams ?? []);
    const bursts = { need: new Map(), relaxed: new Map(), unnamed: new Map() };
    // 攻略开头的总说明（如「还要求低连携」）对整篇的轴都适用：只取连携要求
    for (const line of String(globalText ?? '').split(/\n|。|；|;/).map(s => s.trim()).filter(s => s && s.length < 120)) {
      const q = chainReq(line, '（攻略开头写的，整篇适用）');
      if (q) reqs.push(q);
    }
    for (const line of textLines(axis)) {
      let hit = false;
      // 「N 火」：认出的人进打勾项；有认不出是谁的，整句照样列进「没能自动判断」
      const burst = burstLine(axis, ctx, line, bursts);
      if (burst.missed) unknown.push(line);
      else if (burst.any) hit = true;
      const chain = chainReq(line);
      if (chain) { reqs.push(chain); hit = true; }
      // 刚需 克蕾西亚+4
      const needs = [...line.matchAll(/(?:刚需|必须|需要|至少)\s*([一-龥A-Za-z·]{1,10}?)\s*[+＋]\s*(\d)/g)].map(m => [m[1], m[2]])
        .concat([...line.matchAll(/(?:刚需|必须|需要|至少)\s*[+＋]\s*(\d)\s*([一-龥]{1,6})/g)].map(m => [m[2], m[1]]));
      for (const [who, n] of needs) {
        const member = findMember(axis, who);
        const need = Number(n);
        if (!member) continue;
        hit = true;
        const lv = Math.max(-1, ...memberCodes(member).map(c => ctx.costumes.get(c)?.level ?? -1));
        reqs.push({ ok: lv >= need, kind: 'level', text: `${member.name} +${need}`, note: lv < 0 ? '没有这套服装' : lv >= need ? `我的 +${lv}` : `我的 +${lv}（不挡抄轴：SP / CD 已按我的破度核算，只少伤害）`, line });
      }
      // 全员 90 魔抗 / 90% 双抗
      const res = line.match(/(全员|全队|辅助|所有人)?[^0-9]{0,4}(\d{2})\s*%?\s*(魔抗|物抗|双抗|魔法抵抗|物理防御)/) || line.match(/(魔抗|物抗|双抗)\s*(?:要|需|≥|>=|达到)?\s*(\d{2})\s*%?/);
      if (res) {
        hit = true;
        const [kind, target] = /^\d/.test(res[2]) ? [res[3], Number(res[2])] : [res[1], Number(res[2])];
        const keys = /双/.test(kind) ? ['CST_PHYSICALDEFENSE', 'CST_MAGICDEFENSE'] : /魔/.test(kind) ? ['CST_MAGICDEFENSE'] : ['CST_PHYSICALDEFENSE'];
        const low = [];
        for (const mem of membersOf(axis, skip)) {
          const ch = ctx.chars.get(mem.cid);
          if (!ch) continue;
          const v = Math.min(...keys.map(k => liveStat(ch, k)));
          if (v < target) low.push(`${mem.name} ${v.toFixed(0)}`);
        }
        reqs.push({ ok: !low.length, kind: 'resist', text: `${/全员|全队|所有人/.test(res[1] ?? '') ? '全员 ' : ''}${target}% ${kind}`, note: low.length ? `当前装备不够：${low.join('、')}` : '当前装备已满足', line });
      }
      // 血量 ≥ 6万
      const hp = line.match(/([一-龥]{1,6}?)?(?:血量|生命值?|血)\s*(?:要|需|需要|≥|>=|大于|达到|至少|堆到)?\s*(\d+(?:\.\d+)?)\s*(w|万)?/)
        ?? (m => m && [m[0], m[1], m[2], m[3]])(line.match(/([一-龥]{2,6}?)(?:需要|要|需)?(?:堆到|堆|到|达到)\s*(\d+(?:\.\d+)?)\s*(w|万)?\s*(?:以上)?的?(?:血量|生命)/));
      if (hp && (Number(hp[2]) >= 1000 || hp[3])) {
        hit = true;
        const target = Number(hp[2]) * (hp[3] ? 1e4 : 1);
        const member = hp[1] ? findMember(axis, hp[1]) : null;
        const list = member ? [member] : membersOf(axis, skip);
        const low = list.map(m => [m, ctx.chars.get(m.cid)]).filter(([, ch]) => ch && liveStat(ch, 'CST_HEALTH') < target).map(([m, ch]) => `${m.name} ${liveStat(ch, 'CST_HEALTH')}`);
        reqs.push({ ok: !low.length, kind: 'hp', text: `${member ? member.name + ' ' : ''}血量 ≥ ${target}`, note: low.length ? `当前装备不够：${low.join('、')}` : '当前装备已满足', line });
      }
      // 潜能全点 / 满潜
      if (/潜能全点|满潜|潜能点满/.test(line)) {
        hit = true;
        const name = line.match(/([一-龥]{2,6})[^一-龥]*(?:潜能全点|满潜|潜能点满)/)?.[1];
        const member = name ? findMember(axis, name) : null;
        const list = member ? [member] : membersOf(axis, skip);
        const low = [];
        for (const m of list) for (const code of memberCodes(m)) {
          const info = ctx.costumes.get(code);
          if (info && info.pot < info.potMax) low.push(`${skinLabel(ctx, code)} ${info.pot}/${info.potMax}`);
        }
        reqs.push({ ok: !low.length, kind: 'pot', text: `${member ? member.name + ' ' : ''}技能潜能全点`, note: low.length ? low.join('、') : '已全点', line });
      }
      // 参考面板 3681/385.36（攻击 / 爆伤）
      const ref = line.match(/([一-龥]{2,6})[：:]\s*(\d{3,5})\s*\/\s*(\d{2,3}(?:\.\d+)?)/);
      if (ref) {
        hit = true;
        const member = findMember(axis, ref[1]);
        const ch = member && ctx.chars.get(member.cid);
        if (ch) {
          const atk = Math.max(liveStat(ch, 'CST_PHYSICALDAMAGE'), liveStat(ch, 'CST_MAGICDAMAGE'));
          const cdmg = liveStat(ch, 'CST_CRITICALDAMAGERATE');
          reqs.push({ ok: null, kind: 'panel', text: `${member.name} 参考面板 ${ref[2]} / ${ref[3]}%`, note: `我当前 ${atk} / ${cdmg}%（快照口径不含珍藏集等，仅供参考）`, line });
        }
      }
      if (/\d+\s*C\b|\d+c(?![a-z])/i.test(line) && !ref) hit = true; // C 值只展示，在作者说明里
      if (!hit && HARD.test(line)) unknown.push(line);
    }
    reqs.push(...burstReqs(ctx, bursts));
    const seen = new Set();
    return { reqs: reqs.filter(r => !seen.has(r.text) && seen.add(r.text)), unknown: [...new Set(unknown)] };
  }

  // ---------- 养成差距（照样推荐，只标出来） ----------
  function growthGaps(axis, ctx) {
    const gaps = [];
    const skip = new Set(axis.rules?.skipTeams ?? []);
    for (const team of axis.battle?.teams ?? []) {
      for (const m of team.members) {
        const ch = ctx.chars.get(m.cid);
        if (!ch) continue;
        for (const code of memberCodes({ ...m, team })) {
          const info = ctx.costumes.get(code);
          if (!info) continue;
          const acts = (team.rounds ?? []).flat().filter(a => a.code === code && a.act === 'skill');
          const pot = acts.length ? Math.max(...acts.map(a => a.pot ?? 0)) : 0;
          if (info.pot < pot) gaps.push({ kind: 'pot', team: team.index, text: `${skinLabel(ctx, code)} 技能潜能 ${info.pot}/${info.potMax}，攻略 ${pot}/3` });
        }
      }
      // 爆发：排轴里作者开到的级数（GameKee choose_burst）高于我这套服装已解锁的（垫队也算，垫队一样要放技能）
      const burstNeed = new Map();
      (team.rounds ?? []).forEach((acts, r) => {
        for (const a of acts) {
          if (a.pet || a.act !== 'skill' || !a.code || !(a.burst > 0)) continue;
          const info = ctx.costumes.get(a.code);
          if (!info || info.burst >= a.burst) continue;
          const x = burstNeed.get(a.code) ?? { n: 0, rounds: [] };
          x.n = Math.max(x.n, a.burst);
          x.rounds.push(r + 1);
          burstNeed.set(a.code, x);
        }
      });
      for (const [code, x] of burstNeed) {
        const info = ctx.costumes.get(code);
        const rounds = x.rounds.length > 4 ? `${x.rounds.slice(0, 4).join('、')} 等 ${x.rounds.length} 个回合` : `${x.rounds.join('、')} 回合`;
        gaps.push({ kind: 'burst', team: team.index, code, n: x.n, text: `${skinLabel(ctx, code)} 爆发只开到 ${info.burst} 级，攻略第 ${team.index + 1} 队第 ${rounds}开 ${x.n} 级（助手按我的上限开；少开的爆发只少这部分效果，SP 会比攻略多剩）` });
      }
      if (skip.has(team.index)) continue;
      // 面板：这队主 C（作者面板攻击最高的那名）当前装备下的攻击 / 魔法力低于作者 9 成
      const panel = axis.battle?.panel ?? {};
      const withStats = team.members.map(m => ({ m, p: panel[m.cid]?.stats })).filter(x => x.p);
      if (!withStats.length) continue;
      const main = withStats.reduce((a, b) => Math.max(b.p.atk || 0, b.p.matk || 0) > Math.max(a.p.atk || 0, a.p.matk || 0) ? b : a);
      const ch = ctx.chars.get(main.m.cid);
      if (!ch) continue;
      const magic = (main.p.matk || 0) > (main.p.atk || 0);
      const want = magic ? main.p.matk : main.p.atk, have = liveStat(ch, magic ? 'CST_MAGICDAMAGE' : 'CST_PHYSICALDAMAGE');
      if (want && have < want * .9) gaps.push({ kind: 'panel', team: team.index, text: `${main.m.name} ${magic ? '魔法力' : '攻击力'} ${have}，作者面板 ${want}（配装会按毕业面板重算，仍不够就要养装备）` });
      // 抗性：攻略文字或规则里写了目标时才查
      const rule = axis.rules?.globalRule ?? {};
      for (const [key, label, target] of [['CST_PHYSICALDEFENSE', '物抗', rule.physDefense], ['CST_MAGICDEFENSE', '魔抗', rule.magicDefense]]) {
        if (!target) continue;
        const low = team.members.map(m => [m, ctx.chars.get(m.cid)]).filter(([, c]) => c && liveStat(c, key) < target);
        if (low.length) gaps.push({ kind: 'resist', team: team.index, text: `第 ${team.index + 1} 队${label}不到 ${target}%：${low.map(([m, c]) => `${m.name} ${liveStat(c, key).toFixed(0)}`).join('、')}` });
      }
    }
    return gaps;
  }

  // ---------- 一条轴 ----------
  // globalText：攻略开头的总说明（analyze 传入），只从里面取连携要求
  function check(axis, ctx, { mode = 'other', globalText = '' } = {}) {
    const battle = axis.battle;
    const score = scoreOf(axis.title, battle?.title);
    const base = { axis, index: axis.index, title: axis.title, section: axis.section, tier: tierOf(axis.section, axis.title), difficulty: difficultyOf(`${axis.title} ${battle?.title ?? ''}`), score };
    if (!battle?.teams?.length) return { ...base, status: 'text', blockers: [], gaps: [], reqs: [], unknown: [], notes: [], teams: [], suggestions: [] };
    adopt(ctx, axis);
    const blockers = [], levelGaps = [];
    const skipNames = new Set();
    for (const team of battle.teams) for (const m of team.members) {
      const ch = ctx.chars.get(m.cid);
      if (!ch) { if (!skipNames.has(m.cid)) blockers.push({ kind: 'char', team: team.index, cid: String(m.cid), code: m.code, name: m.name, text: `缺角色 ${m.name}` }); skipNames.add(m.cid); continue; }
      for (const code of memberCodes({ ...m, team })) {
        const info = ctx.costumes.get(code);
        const acts = (team.rounds ?? []).flat().filter(a => a.code === code);
        const need = acts.length ? Math.max(...acts.map(a => a.lv ?? 0)) : (m.skins.find(s => s.code === code)?.requiredLevel ?? 0);
        if (!info) {
          // wiki 还没录入名字的新服装只有代码：带上角色名和第几套，好认一点
          const label = skinLabel(ctx, code);
          blockers.push({ kind: 'costume', team: team.index, code, text: `缺服装 ${label === code ? `${m.name} 第 ${Number(String(code).split('-')[1]) || '?'} 套（wiki 还没录入名字，代码 ${code}）` : label}` });
        } else if (info.level < need) levelGaps.push({ kind: 'level', team: team.index, code, lack: need - info.level, text: `${skinLabel(ctx, code)} +${info.level}，攻略 +${need}（${info.noWiki ? 'wiki 还没收录这套，SP / CD 查不到：这两档之间要是有减费 / 减 CD，照抄会差一点' : 'SP / CD 已按我的破度核算，只少伤害'}）` });
      }
    }
    const auto = MODE_BY_KEY.get(mode)?.auto;
    const teams = battle.teams.map(team => {
      const t = auto ? { spRows: [], firstShort: null, contrib: new Map(), cdIssues: [], guess: false, missingSp: true } : checkTeam(team, ctx, mode);
      const problems = [];
      if (t.firstShort) {
        const top = [...t.contrib.entries()].filter(([, d]) => d > 0).sort((a, b) => b[1] - a[1]);
        problems.push({ kind: 'sp', round: t.firstShort.round, lack: t.firstShort.lack, text: `第 ${team.index + 1} 队第 ${t.firstShort.round + 1} 回合差 ${t.firstShort.lack} SP${t.missingSp ? '（攻略没记全剩余 SP，按累计多花估算）' : ''}`, advice: top.map(([code]) => spAdvice(ctx, team, code)).filter(Boolean) });
      }
      for (const c of t.cdIssues) problems.push({ kind: 'cd', round: c.round, lack: c.need, text: `第 ${team.index + 1} 队第 ${c.round + 1} 回合 ${skinLabel(ctx, c.code)} 技能还没转好（我 CD ${c.mine}，攻略 ${c.author}）`, advice: [cdAdvice(ctx, c.code)] });
      return { index: team.index, members: team.members, rounds: team.rounds, ...(team.union ? { union: team.union } : {}), spRows: t.spRows, problems, guess: t.guess, cap: t.cap };
    });
    const { reqs, unknown } = parseHard(axis, ctx, globalText);
    // wiki 没收录的技能服装（adopt 直接对快照认的）：SP / CD 没法核对，页面上要说明；
    // 角色收录了、这套新服装连名字都没录入的，是按序号 / 排除法认的，顺带说一句
    const notes = [];
    if (!auto) {
      const loose = new Map();
      for (const team of battle.teams) for (const a of (team.rounds ?? []).flat()) {
        const info = a.act === 'skill' && a.code ? ctx.costumes.get(a.code) : null;
        if (info?.noWiki) loose.set(a.code, info);
      }
      const label = ([code, i]) => `${i.who}「${i.skin}」${i.guess && ctx.wikiCids?.has(String(code).split('-')[0]) ? `（攻略里是 ${code}，wiki 还没录入名字，按账号里没对上 wiki 的那套认的，不是同一套的话以攻略原文为准）` : ''}`;
      if (loose.size) notes.push({ kind: 'nowiki', codes: [...loose.keys()], text: `没核对 SP / CD 的技能服装（wiki 数据表还没收录）：${[...loose].map(label).join('、')}。上面的检查里这几套按和作者一样的费用、冷却算，抄的时候留意。` });
    }
    // 文字里已写了「N 火」并打了勾 / 叉的服装，排轴里的爆发差距不再重复列
    const burstCovered = (code, n) => reqs.some(q => q.kind === 'burst' && q.codes?.includes(code) && q.n >= n);
    const gaps = [...levelGaps, ...growthGaps(axis, ctx).filter(g => g.kind !== 'burst' || !burstCovered(g.code, g.n))];
    const spProblems = teams.flatMap(t => t.problems);
    // 排序用的缺口：缺角色 / 服装时数缺几样；SP / CD 不够时数缺几点 SP 加几回合 CD
    const lack = blockers.length || spProblems.reduce((n, p) => n + (p.lack ?? 1), 0);
    const status = blockers.length ? 'blocked' : spProblems.length ? 'sp' : gaps.length || reqs.some(r => r.ok === false) ? 'growth' : 'ok';
    const suggestions = [
      ...teams.flatMap(t => t.problems.flatMap(p => p.advice.map(a => `${p.text}：${a}`))),
      ...reqs.filter(r => r.ok === false).map(r => `${r.text}：${r.note}`),
      ...gaps.map(g => g.text),
    ];
    return { ...base, status, blockers, gaps, reqs, unknown, notes, teams, suggestions, lack, missing: blockers.length, guess: teams.some(t => t.guess) };
  }

  const ORDER = { ok: 0, growth: 0, sp: 1, blocked: 2, text: 3 };
  const STATUS_TEXT = { ok: '能抄', growth: '能抄 · 有养成差距', sp: 'SP / CD 不够', blocked: '缺角色 / 服装', text: '没有排轴' };
  function rank(results) {
    return results.slice().sort((a, b) => ORDER[a.status] - ORDER[b.status]
      || (a.status === 'sp' || a.status === 'blocked' ? a.lack - b.lack : 0)
      || (b.score ?? -1) - (a.score ?? -1) || a.index - b.index);
  }
  // 一篇攻略 → 每条轴的检查结果，已排序；pick = 默认选中的轴（能抄的最高分）
  function analyze(guide, ctx, mode) {
    const results = rank((guide?.axes ?? []).filter(a => a.battle).map(a => check(a, ctx, { mode, globalText: guide.globalText ?? '' })));
    const pick = results.find(r => r.status === 'ok' || r.status === 'growth') ?? null;
    return { results, pick, fallback: pick ? null : results[0] ?? null };
  }

  // 给 F10 助手的逐回合提示：hints[队][回合]，助手在第 r 回合显示第 r + 1 回合这一行（配队页「按此轴配装」带上）。
  // 召唤物（魔法增幅器等）不是队员，助手按攻略的出手顺序把「场上不属于攻略角色的那个单位」排进去（GearAssistant ApplyOrder），
  // 这里在第 1 回合和顺序变了的回合写出来，方便对照。
  // 公会战兰斯洛特行动（BD2Guide.unionOf 的结果）→「兰斯洛特：辉煌武技 Lv5」/「兰斯洛特待命」，没写返回 ''
  const unionText = u => u?.skill ? `兰斯洛特：${u.skill}${u.level ? ` Lv${u.level}` : ''}` : u?.idle ? '兰斯洛特待命' : '';
  function roundHints(result, ctx) {
    return (result.teams ?? []).map(t => {
      let petOrder = null;
      return (t.rounds ?? []).map((acts, r) => {
        const row = t.spRows?.[r];
        const skills = acts.filter(a => !a.pet && a.act === 'skill').length;
        const parts = [`第 ${r + 1} 回合 ${skills} 个技能`];
        if (row?.author != null) parts.push(`攻略剩 ${row.author} SP${row.mine != null && row.mine !== row.author ? `，我约剩 ${row.mine}` : ''}`);
        const pets = acts.filter(a => a.pet && a.order >= 0).sort((a, b) => a.order - b.order);
        const key = pets.map(p => p.order).join(',');
        if (pets.length && key !== petOrder) parts.push(`召唤物${pets.map(p => `${p.name && p.name !== '召唤物' ? `「${p.name}」` : ''}第 ${p.order + 1} 个出手`).join('、')}`);
        petOrder = key;
        const low = acts.filter(a => !a.pet && a.act === 'skill' && a.burst > 0 && (ctx?.costumes?.get(a.code)?.burst ?? a.burst) < a.burst);
        const lancelot = unionText(t.union?.[r]);
        if (lancelot) parts.push(lancelot);
        if (low.length) parts.push(`爆发不够：${low.map(a => `${skinLabel(ctx, a.code)} 攻略爆 ${a.burst}、我只到 ${ctx.costumes.get(a.code).burst}`).join('、')}`);
        for (const p of (t.problems ?? []).filter(p => p.round === r)) parts.push(`⚠ ${p.kind === 'sp' ? `SP 差 ${p.lack}` : p.text.replace(/^第 \d+ 队第 \d+ 回合 /, '')}`);
        return parts.join(' · ');
      });
    });
  }

  // ---------- 其他玩法的专门规则（来源：captures/guides/digest/H3-玩法与恶魔城.md，括号里是 GameKee 文章 id） ----------
  const tierW = t => ({ T0: 6, 'T0.5': 5, T1: 4, 'T1.5': 3, T2: 2, T3: 1 })[t] || 0;
  // 末日之书 20 人：9 辅（第一排）/ 7 连击（第二排）/ 4 C（第三排）；按 wiki 末日梯度挑我已有的服装，每名角色一套
  // 连击位：攻略（609881）要「8 连击以上必上，7、6 连击看输出」，但 wiki 表没有服装的攻击段数（连击数）。
  // 现在先用 wiki「定位简述」里写了连击的服装（超高连击 > 高连击 > 连击 / 连锁）排前面，其余按末日梯度补位；每格都标「缺连击数」。
  const comboRank = desc => /超高连击/.test(desc) ? 3 : /高连击/.test(desc) ? 2 : /连击|连锁/.test(desc) ? 1 : 0;
  const DOOM_COMBO_MISSING = '缺连击数据：wiki 表没有各服装技能的攻击段数，选不出「8 连击以上」；先按 wiki 定位简述里写了「连击」的服装排前面，其余按末日梯度补位，请对照攻略图（609881）换成 8 连击以上的服装';
  // C 服装判定在 bd2-outfit.js（「服装预设」页逐套改过的以它为准，没改过跟 wiki 定位）
  const outfitLib = () => root.BD2Outfit ?? (typeof module !== 'undefined' && module.exports ? (() => { try { return require('./bd2-outfit.js'); } catch { return null; } })() : null);
  const isCarryRow = row => { const lib = outfitLib(); return lib?.isC ? lib.isC(row) && lib.cKind(row) === '输出' : row?.[3] === '输出'; };
  function doomPlan(ctx) {
    const owned = [...ctx.costumes.values()].filter(c => c.row && ctx.chars.has(String(c.row[15])));
    const weight = c => tierW(c.row[8]) * 10 + tierW(c.row[5]) + c.level * .1;
    // 每名角色在符合条件的服装里取末日梯度最高的一套（同一角色可能既有 C 服装又有辅助服装）
    const bestBy = f => {
      const best = new Map();
      for (const c of owned) {
        if (!f(c)) continue;
        const w = weight(c), cid = String(c.row[15]);
        if (!best.has(cid) || best.get(cid).w < w) best.set(cid, { ...c, w });
      }
      return [...best.values()].sort((a, b) => b.w - a.w);
    };
    const usedChar = new Set();
    const take = (list, n) => { const out = []; for (const c of list) { if (out.length >= n) break; const cid = String(c.row[15]); if (!usedChar.has(cid)) { out.push(c); usedChar.add(cid); } } return out; };
    // 第三排 4C 只从输出类 C 服装里挑；第一排 9 辅从其余服装（辅助 / 生命 c）里挑
    const carry = take(bestBy(c => isCarryRow(c.row)), 4);
    const support = take(bestBy(c => !isCarryRow(c.row)), 9);
    // 连击位：还没上场的角色里，挑 wiki 定位简述写了连击的那套服装（同一角色多套时取连击档最高、再比梯度），不够再按梯度补
    const comboPick = new Map();
    for (const c of owned) {
      const cid = String(c.row[15]);
      if (usedChar.has(cid)) continue;
      const rank = comboRank(String(c.row[12] ?? ''));
      const score = rank * 100 + weight(c);
      if (!comboPick.has(cid) || comboPick.get(cid).score < score) comboPick.set(cid, { ...c, w: weight(c), score, comboTag: rank ? String(c.row[12]) : '', hits: null });
    }
    const combo = [...comboPick.values()].sort((a, b) => b.score - a.score).slice(0, 7);
    for (const c of combo) usedChar.add(String(c.row[15]));
    const support2 = support.length < 9 ? take(bestBy(() => true), 9 - support.length) : [];
    return {
      carry, support: [...support, ...support2], combo, total: carry.length + support.length + support2.length + combo.length,
      comboTagged: combo.filter(c => c.comboTag).length, comboMissing: DOOM_COMBO_MISSING,
    };
  }
  const REQ_SKINS = { tower: [['593630-2', '海伦娜 B级偶像'], ['593586-2', '鲁 小红帽'], ['593571-5', '悠丝缇亚 泳池派对（需点出回复 6 SP 的潜能）']] };
  function towerStart(ctx) {
    return REQ_SKINS.tower.map(([code, label]) => {
      const info = ctx.costumes.get(code);
      return { code, label, own: !!info, level: info?.level ?? -1, pot: info ? `${info.pot}/${info.potMax}` : '' };
    });
  }
  // 欲望之塔 70 层后：辅助要 90% 物抗或魔抗（有一套已拥有的服装不是输出类 C 服装，就算辅助角色）
  function supportResist(ctx, target = 90) {
    const out = [];
    // adopt() 会补进 wiki 没收录角色的服装（row 为空），这些没有 wiki 定位，不算
    const owned = [...ctx.costumes.values()].filter(c => c.row);
    for (const [cid, ch] of ctx.chars) {
      if (!owned.some(c => String(c.row[15]) === cid && !isCarryRow(c.row))) continue;
      const p = liveStat(ch, 'CST_PHYSICALDEFENSE'), m = liveStat(ch, 'CST_MAGICDEFENSE');
      out.push({ name: ch.name, pdef: p, mdef: m, ok: p >= target || m >= target });
    }
    return out.sort((a, b) => Number(a.ok) - Number(b.ok) || b.pdef + b.mdef - a.pdef - a.mdef);
  }
  const RULES = {
    doom: {
      name: '末日之书', src: 609881,
      lines: [
        '得分 = 实际伤害 ×（1 + 支援 bonus）；支援 bonus 按整体养成算，所有角色（含未上场）都计入，所以每名角色都要穿装备，只看装备评分。',
        '配队「9 辅 7 连 4C」：第一排 9 个辅助，第二排 7 个高连击服装叠连锁（1 连锁 +10% 增伤），第三排 4 个高倍率输出。',
        '能力值强化（攻击、魔法力、爆伤、属伤、血量、双抗、暴击）减半，增伤不减半；boss 无抗性、不吃属伤 / 易伤 / 领域，免疫减益、持续伤害与集中攻击。',
        '不能用召唤（墨菲亚不用带）；服装默认满爆发，不用设置。',
        '有就必上：花嫁芮彼、OL 黑皮、提尔；辅助推荐海伦娜、黎维塔。',
      ],
    },
    tower: {
      name: '救赎之塔', src: 631126,
      lines: [
        '推荐魔法队：塔里暴击率很重要，海伦娜同时加暴击和魔法力；遗物加暴击必选，利息遗物必买。',
        '战斗中可以换人：每次 2 SP，换出再换入能刷新核心技能 CD，但换出的角色 buff 全部消失。',
        '开局 T0 至少要有一个，否则建议重开。',
        '加点顺序 SP > 折扣率 > 刷新次数 > 魔法力 > 物抗 > 魔抗 > 生命力 > 攻击力。',
        '肉鸽版不能重开；服装继承破度与潜能，没有的服装是白板 +0（628671）。',
      ],
    },
    castle: {
      name: '恶魔城 / 欲望之塔', src: 619860,
      lines: [
        '愤怒之塔（魔法塔）：魅魔师徒与女二为核心；21–30 层怪物多一个 50% 生命上限的护盾；40 层以后必须带防装（619860）。',
        '嫉妒之塔（物理塔）：怪物法免，纯物理队；20–30 层怪物 50% 减伤要暴击辅助；31 层起每回合回血，尽量一刀秒（619798）。',
        '傲慢之塔满分：一回合结束战斗，单角色一回合总伤 100 万，全员满血且不掉血；进关前在旅馆回满血、调好阵型（637938）。',
        '欲望之塔：拐至少 2 个、3 个最佳；70 层以后辅助要 90% 物抗或魔抗，60 层以下有啥带啥（603330）。',
      ],
    },
    tactic: {
      name: '战术教材', src: 697611,
      lines: [
        '本模式用官方固定角色：不需要收藏品、服装、好感度等局外养成，也不用火种开爆发，所以这里不检查账号、不配装。',
        '每赛季 16 关，奖励有狂暴火种（9.10 起 40 个）。暴击率只有 0% 或 100%，不用凹暴击。',
        '作者用旧版阵容编辑器，排轴图不显示爆发：爆发和先发制人写在每关注释里，这里已解析进逐回合动作，认不出的会标「要手动」。',
        '回合：敌我交替计数，我方在游戏第 1、3、5… 回合行动；注释里的「k 号位」多指这一回合出手顺序第 k 个。',
        '进关后按 F10：助手按场上角色认出是第几关，每到我方回合点「按攻略调整本回合」，换位、选技能 / 普攻和爆发、排出手顺序，核对后自己点「开始」。',
        '先发制人：第 1 回合在 F10 点「按攻略调整本回合」，助手先换位并替你开（照游戏的开关做法），动画放完再点一次选技能；游戏没接受时手动开：点左侧角色头像 → 技能右边「先发制人」下的小开关。爆发也可以手动调：点技能两边的小三角。',
      ],
    },
    pvp: {
      name: 'PVP / 黄金竞技场', src: 618249,
      lines: [
        'PVP 是自动战斗，不做 SP / CD 检查；能不能抄只看缺不缺角色、服装，破度和文字要求只算养成差距。',
        '镜中之战要各选一套进攻、一套防守：游戏保存阵形时会给两边各拍一份装备快照，所以两套可以穿同一批装备（装备指南 进阶篇 634481）。',
        '先在大厅一键穿戴防守队 → 进防御阵形用 F10 摆阵、点保存（改过装备就点「更新装备信息」）；进攻队同样做一遍。',
        '「镜中之战可点」的潜能只在 PVP 有用，PVE 不急着点。',
      ],
    },
  };

  // ---------- 战术教材（697611）：官方固定角色，不看练度、不配装，只在战斗界面换位和选技能 ----------
  // 作者用旧版阵容编辑器（v2），排轴里不带爆发，爆发和先发制人写在每关注释里，这里解析出来补进逐回合动作。
  // 回合：游戏敌我交替计数，我方在第 1、3、5… 回合（BattlePlayManager.IsBlueTurn = 回合数为奇数），
  // 注释里的「第 11 回合」就是排轴第 6 回合；「k 号位」多数是这一回合的出手顺序第 k 个。
  const TACTIC_ALIAS = [[/^神(?:圣)?(?:ut|悠)$/i, '神圣悠丝缇亚'], [/^ut$/i, '悠丝缇亚'], [/^莎拉$/, '莎赫拉查德']];
  const foldName = s => String(s ?? '').replace(/[\s·・（）()「」]/g, '').replace(/[娅雅亚]/g, '亚').replace(/[丽莉利]/g, '利').replace(/[薇维]/g, '维').toLowerCase();
  function tacticMember(raw, members) {
    let name = String(raw ?? '').trim();
    for (const [re, to] of TACTIC_ALIAS) if (re.test(name)) name = to;
    const k = foldName(name);
    if (!k) return null;
    const exact = members.filter(m => foldName(m.name) === k || (m.skins ?? []).some(s => s.name && foldName(s.name) === k));
    if (exact.length === 1) return exact[0];
    const part = members.filter(m => foldName(m.name).includes(k) || k.includes(foldName(m.name)));
    return part.length === 1 ? part[0] : null;
  }
  // desc：作者说明原文；rounds：排轴逐回合动作（带 cid / order / act）
  function tacticNotes(desc, members, rounds) {
    const n = rounds?.length ?? 0;
    const out = { rounds: Array.from({ length: n }, () => ({ bursts: [], notes: [] })), preempt: [], general: [], unresolved: [] };
    const lines = String(desc ?? '').split(/\n+/).map(s => s.trim()).filter(s => s && !/^请输入文本$/.test(s));
    for (const line of lines) {
      const head = line.match(/^第?\s*(\d+)\s*(?:回合|t)\s*[，,：:、]?\s*(.*)$/i);
      const turn = head ? Number(head[1]) : null;
      const body = head ? head[2] : line;
      // 作者写的是游戏回合（我方奇数回合）；偶数回合号说明作者是按我方回合数写的，直接用
      const r = turn == null ? 0 : turn % 2 ? (turn - 1) / 2 : turn - 1;
      let used = false;
      for (const clause of body.split(/[，,；;。]/)) {
        const pre = clause.match(/^\s*开?(.+?)的?先发制人/);
        if (pre) {
          const m = tacticMember(pre[1], members);
          out.preempt.push({ cid: m ? String(m.cid) : '', name: m?.name ?? pre[1].trim(), raw: clause.trim() });
          if (!m) out.unresolved.push(clause.trim());
          used = true;
          continue;
        }
        const b = clause.match(/^(.*?)(\d)\s*级(?:爆发)?/);
        if (!b) continue;
        used = true;
        let who = b[1];
        const slotHit = who.match(/[（(]\s*(\d)\s*号位\s*[)）]/);
        const slot = slotHit ? Number(slotHit[1]) : null;
        who = who.replace(/[（(]\s*\d\s*号位\s*[)）]/, '').trim().replace(/^开/, '').replace(/开$/, '').replace(/的$/, '').replace(/\d+$/, '').trim();
        const level = Number(b[2]);
        const acts = r < n ? rounds[r] : null;
        let m = tacticMember(who, members);
        if (!m && slot && acts) { const a = acts.find(x => !x.pet && x.order === slot - 1); m = a ? members.find(mm => String(mm.cid) === String(a.cid)) : null; }
        const raw = clause.trim();
        if (r >= n) { out.unresolved.push(`${line}（超出排轴 ${n} 回合）`); continue; }
        if (!m) { out.unresolved.push(raw); out.rounds[r].notes.push(`${raw}（没认出是谁，请手动开）`); continue; }
        const act = acts.find(x => String(x.cid) === String(m.cid));
        if (act?.act !== 'skill') out.rounds[r].notes.push(`${m.name} ${level} 级爆发：排轴这回合他没放技能，请对照原图`);
        out.rounds[r].bursts.push({ cid: String(m.cid), name: m.name, level, raw });
      }
      if (!used) (head && r < n ? out.rounds[r].notes : out.general).push((head ? body || line : line).replace(/[，,；;。]+$/, ''));
      else if (head && r < n) {
        // 和爆发写在同一行的「空过」「剩 N sp」「注意墨菲亚击退」（第十一赛季 Ⅺ5）照样进这回合的注
        const extra = body.split(/[，,；;。]/).map(s => s.trim()).filter(c => /空过|剩\s*\d+\s*sp|^注意/i.test(c) && !/\d\s*级/.test(c));
        if (extra.length) out.rounds[r].notes.push(extra.join('，'));
      }
    }
    return out;
  }
  const stageNo = (axis, i) => Number(String(axis.battle?.title ?? axis.title ?? '').match(/(\d+)\s*$/)?.[1]) || i + 1;
  // 一篇战术教材攻略 → 每关的成员、逐回合动作（已补爆发）、提示；ctx 可选，只用来查角色的 UniqueCharId 给 F10 助手对场上单位
  function tacticStages(guide, ctx) {
    return (guide?.axes ?? []).filter(a => a.battle?.teams?.[0]?.rounds?.length).map((axis, i) => {
      const team = axis.battle.teams[0];
      const members = team.members ?? [];
      const notes = tacticNotes(axis.battle.desc, members, team.rounds);
      const uidOf = m => { const ch = ctx?.chars?.get(String(m.cid)) ?? ctx?.charByName?.get(nameKey(m.name)); return ch?.UniqueCharId ?? 0; };
      const info = members.map(m => ({ cid: String(m.cid), name: m.name, uid: uidOf(m), skin: m.skins?.find(s => s.code === m.code)?.name ?? m.skins?.[0]?.name ?? '' }));
      const rounds = team.rounds.map((acts, r) => acts.map(a => {
        if (a.pet) return { pet: true, name: '召唤物', pos: a.pos, order: a.order ?? -1, act: 'pet', burst: 0 };
        const m = info.find(x => x.cid === String(a.cid));
        const burst = notes.rounds[r].bursts.find(b => b.cid === String(a.cid));
        return { cid: String(a.cid), name: m?.name ?? `#${a.cid}`, uid: m?.uid ?? 0, skin: m?.skin ?? '', pos: a.pos, order: a.order, act: a.act, burst: a.act === 'skill' ? (burst?.level ?? a.burst ?? 0) : 0 };
      }));
      const hints = rounds.map((acts, r) => {
        const skills = acts.filter(a => a.act === 'skill');
        const repels = acts.filter(a => a.act === 'repel');
        const what = [skills.length ? skills.map(a => `${a.name}${a.burst ? ` 爆${a.burst}` : ''}`).join('、') + ' 放技能' : '', repels.length ? repels.map(a => a.name).join('、') + ' 击退' : ''].filter(Boolean).join('，');
        const parts = [`我方第 ${r + 1} 次行动（游戏第 ${r * 2 + 1} 回合）：${what || '全员普攻 / 空过'}`];
        for (const t of notes.rounds[r].notes) parts.push(`注：${t}`);
        if (r === 0 && notes.preempt.length) parts.push(`先发制人（助手先替你开）：${notes.preempt.map(p => p.name).join('、')}`);
        return parts.join(' · ');
      });
      return { no: stageNo(axis, i), index: axis.index, title: axis.battle.title || axis.title, desc: axis.battle.desc ?? '', version: axis.battle.version, members: info, rounds, notes, hints };
    });
  }

  const api = { STATUS_TEXT, MODES, MODE_BY_KEY, TIERS, modeOf, scoreOf, tierOf, difficultyOf, prepare, costOf, check, rank, analyze, parseHard, chainReq, roundHints, unionText, doomPlan, towerStart, supportResist, RULES, liveStat, tacticNotes, tacticStages, foldName };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Axis = api;
})(globalThis);
