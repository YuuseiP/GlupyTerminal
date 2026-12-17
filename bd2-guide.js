(function (root) {
  'use strict';

  const COUNTER_BY_BOSS = { '风': '火', '火': '水', '水': '风', '光': '暗', '暗': '光' };
  const ELEMENT_CODE = { '火': 'CetFire', '水': 'CetWater', '风': 'CetWind', '光': 'CetLight', '暗': 'CetDark' };

  // 常见中文攻略昵称 / 错别字 → 官方角色名（与客户端快照 & data/*.js 对齐）
  const CHAR_ALIASES = {
    '戴安娜': '黛安娜', '大奶盾': '黛安娜', '盾皮': '黛安娜', '戴盾': '黛安娜',
    '兔罗': '罗安', '原皮罗安': '罗安', '田径罗安': '罗安',
    '兔弓': '莉亚特里斯', '火兔': '莉亚特里斯', '女仆兔弓': '莉亚特里斯', '霓虹兔弓': '莉亚特里斯',
    '泳泰': '泰瑞丝', '海泰': '泰瑞丝', '保健泰': '泰瑞丝', '保健社': '泰瑞丝', '大泰': '泰瑞丝',
    '顶偶': '海伦娜', 'b偶': '海伦娜', 'B偶': '海伦娜',
    'ut妈': '奥利维耶', 'UT妈': '奥利维耶', 'utm': '奥利维耶', 'UTM': '奥利维耶',
    '神ut': '神圣悠丝缇亚', '神UT': '神圣悠丝缇亚', '神圣ut': '神圣悠丝缇亚',
    '光盾': '格兰希特', '格兰': '格兰希特',
    '风盾': '莱克莉斯', '机器人': '莱克莉斯',
    '猫盾': '鲁', '小红帽': '鲁', '猫猫': '鲁',
    '沙拉': '莎赫拉查德', '莎拉': '莎赫拉查德', '泳沙拉': '莎赫拉查德',
    'dj': '贝那卡', 'DJ': '贝那卡', '风dj': '贝那卡', '风DJ': '贝那卡',
    '大魅魔': '伊柯利普斯', '魅魔': '伊柯利普斯', '兔魅': '伊柯利普斯', '海魅': '伊柯利普斯',
    '屁弓': '杰尼斯', '小屁弓': '杰尼斯',
    '章鱼': '马莫尼勒', '暗弓': '艾尼尔',
    '铁面': '拉德尔', '铁面具': '拉德尔', '霍尔': '拉德尔', '药草': '拉德尔',
    '芮彼': '芮彼泰雅', '婚芮': '芮彼泰雅', '白芮': '芮彼泰雅', '花嫁': '芮彼泰雅',
    '暗圣': '黎维塔', '温泉黎': '黎维塔', '黎维': '黎维塔',
    '葛拉': '葛拉娜德', '巫女': '葛拉娜德',
    '天守': '克蕾西亚', '天守克蕾西亚': '克蕾西亚', '爱丽丝': '克蕾西亚',
    '莱维': '莱维亚', '田径社': '莱维亚',
    '威廉': '威廉明娜', '泳威廉': '威廉明娜',
    '内布': '内布利斯', '泳内布': '内布利斯',
    '小公主': '布莱德', '使徒': '布莱德',
    '泳墨': '墨菲亚', '墨菲': '墨菲亚', '兔墨': '墨菲亚',
    '兔西': '西利亚', '化妆舞会': '西利亚',
    '达菲': '达菲', '泳达': '达菲',
    '奥利': '奥利维耶', '班塔': '班塔纳',
    '泳露': '露比雅', '女仆露': '露比雅',
    '海米': '米卡艾拉', '修女': '米卡艾拉',
    '泳赛': '赛尔', '恶魔城赛尔': '赛尔', '恶魔女': '赛尔',
    '僵尸': '阿奇拉'
  };

  // 常见服装简称关键词 → 用于模糊匹配服装名
  const BINDING_HINTS = {
    '兔罗': ['兔女郎', '名流'],
    '原皮': ['__BASE__'],
    '女仆': ['女仆'],
    '霓虹': ['霓虹'],
    '僵尸': ['僵尸', '被封印'],
    '盾皮': ['未知探究者', '盾'],
    '天守': ['天守'],
    '爱丽丝': ['爱丽丝'],
    '顶偶': ['顶尖偶像', 'B级偶像'],
    '泳装': ['海滩', '泳池', '水上', '夏日'],
    '巫女': ['巫女'],
    '婚皮': ['纯白祝福'],
    '花嫁': ['纯白祝福']
  };

  function parseTarget(input) {
    const raw = String(input ?? '').trim();
    if (!raw) return null;
    const party = raw.match(/battleParty\/detail\/(\d+)/i) || raw.match(/^battle[:#]?(\d+)$/i);
    if (party) return { kind: 'battle', id: Number(party[1]), version: 3, raw };
    const temp = raw.match(/userBattleTemp\/detail\?id=(\d+)/i) || raw.match(/^temp[:#]?(\d+)$/i);
    if (temp) return { kind: 'battle', id: Number(temp[1]), version: 2, raw };
    const article = raw.match(/gamekee\.com\/zsca2\/(\d+)(?:\.html)?/i);
    if (article) return { kind: 'article', id: Number(article[1]), raw };
    if (/^\d{5,8}$/.test(raw)) return { kind: 'article', id: Number(raw), raw };
    if (/^\d{1,4}$/.test(raw)) return { kind: 'battle', id: Number(raw), version: 3, raw };
    return { kind: 'text', raw };
  }

  function cleanText(text) {
    return String(text ?? '').replace(/\uFEFF/g, '').replace(/\r/g, '').trim();
  }

  function inlineText(node) {
    if (!node) return '';
    if (Array.isArray(node)) return node.map(inlineText).join('');
    if (typeof node.text === 'string') return node.text;
    if (node.children) return node.children.map(inlineText).join('');
    return '';
  }

  function blockLines(node, out = [], inFold = false) {
    if (!node) return out;
    if (Array.isArray(node)) { node.forEach(item => blockLines(item, out, inFold)); return out; }
    if (typeof node !== 'object') return out;
    if (node.type === 'flod' || node.type === 'fold') {
      if (node.title) out.push({ text: cleanText(node.title), fold: true, isTitle: true });
      blockLines(node.children, out, true);
      return out;
    }
    if (node.type === 'paragraph' || /^header\d$/.test(node.type || '') || node.type === 'list-item') {
      const text = cleanText(inlineText(node));
      if (text) out.push({ text, fold: inFold, heading: /^header\d$/.test(node.type || '') });
      return out;
    }
    if (node.children) blockLines(node.children, out, inFold);
    return out;
  }

  function findNodes(node, predicate, out = []) {
    if (!node) return out;
    if (Array.isArray(node)) { node.forEach(item => findNodes(item, predicate, out)); return out; }
    if (typeof node !== 'object') return out;
    if (predicate(node)) out.push(node);
    if (node.children) findNodes(node.children, predicate, out);
    if (node.tabs) node.tabs.forEach(tab => findNodes(tab.children || tab.content, predicate, out));
    return out;
  }

  function validBattleRef(node) {
    const tempId = node?.data?.tempId ?? node?.tempId;
    if (tempId == null || tempId === '') return null;
    return { tempId: String(tempId), version: Number(node?.data?.version ?? node?.version ?? 2) };
  }

  function extractTeamCode(text) {
    const match = String(text ?? '').match(/(?:队伍代码|阵容代码|代码)[：:\s]*([A-Z0-9]{6,16})/i);
    return match ? match[1].toUpperCase() : '';
  }

  function isLikelyHeadingLine(line) {
    if (!line || line.length > 24) return false;
    return /(?:轴|打法|推荐阵容|层|难度|低保|超杀|标准|萌新|卷分|进攻|防守)$/.test(line) && !/[：:，,。！!]/.test(line);
  }

  function extractAxesFromSlate(nodes) {
    const introLines = [];
    const axes = [];
    let seenAxis = false;
    let currentSection = '';
    let pendingLines = [];
    let pendingFold = [];
    let pendingImages = [];

    function pushAxis(battleRef, lines, foldLines, images, section) {
      seenAxis = true;
      const cleanMain = lines.map(cleanText).filter(Boolean);
      const cleanFold = foldLines.map(cleanText).filter(Boolean);
      const text = cleanMain.join('\n');
      const foldText = cleanFold.join('\n');
      const title = cleanMain.find(line => !/^(?:配置|此轴|本轴|队伍代码|点击查看|注[：:])/.test(line) && line.length >= 3) || '';
      const teamCode = extractTeamCode(text + '\n' + foldText);
      const uniqImages = [...new Set(images.filter(Boolean))];
      axes.push({ section, title, teamCode, text, foldText, images: uniqImages, battleRef });
    }

    function walkList(list, sectionPrefix = '') {
      let localSection = sectionPrefix;
      for (const node of list || []) {
        if (!node || typeof node !== 'object') continue;
        if (/^header\d$/.test(node.type || '')) {
          const text = cleanText(inlineText(node));
          if (text) {
            localSection = sectionPrefix ? `${sectionPrefix} · ${text}` : text;
            currentSection = localSection;
            pendingLines = [];
            pendingFold = [];
            pendingImages = [];
          }
          continue;
        }
        if (node.type === 'tabs' || node.type === 'tab-item') {
          const items = node.tabs || node.children || [];
          for (const item of items) {
            const tabTitle = cleanText(item.title || item.label || '');
            const nextSec = tabTitle ? (sectionPrefix ? `${sectionPrefix} · ${tabTitle}` : tabTitle) : localSection;
            walkList(item.children || item.content || [], nextSec);
          }
          continue;
        }
        if (node.type === 'divider') {
          pendingLines = [];
          pendingFold = [];
          pendingImages = [];
          continue;
        }
        if (node.type === 'grid') {
          const refs = findNodes(node, n => n.type === 'battle-array').map(validBattleRef).filter(Boolean);
          const allLines = blockLines(node);
          const mainLines = allLines.filter(item => !item.fold).map(item => item.text);
          const foldLines = allLines.filter(item => item.fold && !item.isTitle).map(item => item.text);
          const imgs = findNodes(node, n => n.type === 'image' && n.src).map(n => n.src);
          if (refs.length) {
            for (const ref of refs) pushAxis(ref, mainLines, foldLines, imgs, localSection || currentSection);
            pendingLines = [];
            pendingFold = [];
            pendingImages = [];
          } else {
            if (!seenAxis) introLines.push(...mainLines);
            else pendingLines.push(...mainLines);
          }
          continue;
        }
        // Check nested battle-arrays inside non-grid blocks (e.g. paragraph, fold)
        const nestedRefs = findNodes(node, n => n.type === 'battle-array').map(validBattleRef).filter(Boolean);
        if (node.type === 'battle-array') {
          const ref = validBattleRef(node);
          if (ref) {
            pushAxis(ref, pendingLines, pendingFold, pendingImages, localSection || currentSection);
            pendingLines = [];
            pendingFold = [];
            pendingImages = [];
          }
          continue;
        }
        if (nestedRefs.length) {
          const allLines = blockLines(node);
          const mainLines = [...pendingLines, ...allLines.filter(item => !item.fold).map(item => item.text)];
          const foldLines = [...pendingFold, ...allLines.filter(item => item.fold && !item.isTitle).map(item => item.text)];
          const imgs = [...pendingImages, ...findNodes(node, n => n.type === 'image' && n.src).map(n => n.src)];
          for (const ref of nestedRefs) pushAxis(ref, mainLines, foldLines, imgs, localSection || currentSection);
          pendingLines = [];
          pendingFold = [];
          pendingImages = [];
          continue;
        }
        const lines = blockLines(node);
        const imgs = findNodes(node, n => n.type === 'image' && n.src).map(n => n.src);
        for (const entry of lines) {
          if (!entry.fold && isLikelyHeadingLine(entry.text) && seenAxis) {
            localSection = sectionPrefix ? `${sectionPrefix} · ${entry.text}` : entry.text;
            currentSection = localSection;
            pendingLines = [];
            pendingFold = [];
            pendingImages = [];
          } else if (!seenAxis) {
            introLines.push(entry.text);
          } else if (entry.fold) {
            if (!entry.isTitle) pendingFold.push(entry.text);
          } else {
            pendingLines.push(entry.text);
          }
        }
        if (seenAxis && imgs.length) pendingImages.push(...imgs);
      }
    }

    walkList(nodes, '');
    return { globalText: introLines.join('\n'), axes };
  }

  function stripHtml(html) {
    return cleanText(String(html ?? '')
      .replace(/<script[\s\S]*?<\/script>/gi, '')
      .replace(/<style[\s\S]*?<\/style>/gi, '')
      .replace(/<\/?(?:p|div|br|li|h[1-6]|tr)[^>]*>/gi, '\n')
      .replace(/<[^>]+>/g, '')
      .replace(/&nbsp;/g, ' ')
      .replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&amp;/g, '&').replace(/&quot;/g, '"'));
  }

  function buildCatalog(bdRows, extraNames = {}) {
    const byCode = new Map();
    const byCid = new Map();
    const costumesByChar = new Map();
    const allNames = new Set();
    for (const row of bdRows || []) {
      const code = `${row[15]}-${row[16]}`;
      byCode.set(code, row);
      byCid.set(String(row[15]), row[0]);
      allNames.add(row[0]);
      if (!costumesByChar.has(row[0])) costumesByChar.set(row[0], []);
      costumesByChar.get(row[0]).push({ style: Number(row[16]), code, name: row[4], role: row[3], damage: row[2], element: row[1] });
    }
    for (const [cid, name] of Object.entries(extraNames || {})) {
      if (name) {
        byCid.set(String(cid), name);
        allNames.add(name);
      }
    }
    return { byCode, byCid, costumesByChar, allNames };
  }

  function compactPanel(panel) {
    if (!panel || typeof panel !== 'object') return null;
    const out = {};
    for (const [cid, p] of Object.entries(panel)) {
      if (!p || typeof p !== 'object') continue;
      out[cid] = {
        stats: p.stats || null,
        costumes: (p.costumes || []).map(c => ({ name: c.name, level: c.level, worn: !!c.worn, potential: c.potential, skill: c.skillPotential }))
      };
    }
    return Object.keys(out).length ? out : null;
  }

  function normalizeBattleV3(data, catalog) {
    if (!data) return null;
    const rawTeams = Array.isArray(data.team) ? data.team : [];
    let roundContent = [];
    try { roundContent = typeof data.content === 'string' ? JSON.parse(data.content) : (data.content || []); } catch { }

    const teams = rawTeams.map((teamMembers, ti) => {
      const usedSkinsByCid = new Map();
      const maxLevelByCid = new Map();
      const roundObj = roundContent[ti];
      // wiki 数据表没收录的角色（如克莱、辛西亚）：服装名取攻略自带的 skin[{name, name_code}]
      const skinNameByCode = new Map();
      const noteSkins = list => { for (const s of Array.isArray(list) ? list : []) if (s?.name_code && s.name && !skinNameByCode.has(String(s.name_code))) skinNameByCode.set(String(s.name_code), String(s.name)); };
      for (const entry of teamMembers || []) noteSkins(entry?.skin);
      for (const round of roundObj?.memberRoundInfos || []) for (const m of round.member || []) noteSkins(m?.skin);
      for (const round of roundObj?.memberRoundInfos || []) {
        for (const m of round.member || []) {
          if (!m || m.type === 'pet' || !m.content_id) continue;
          const cid = String(m.content_id);
          if (!usedSkinsByCid.has(cid)) usedSkinsByCid.set(cid, new Set());
          if (m.currentSkin?.name_code) usedSkinsByCid.get(cid).add(String(m.currentSkin.name_code));
          if (Number.isFinite(m.currentLevel)) maxLevelByCid.set(cid, Math.max(maxLevelByCid.get(cid) ?? -1, m.currentLevel));
        }
      }
      const seenCid = new Set();
      const members = [];
      for (const entry of teamMembers || []) {
        const code = String(entry.name_code || '');
        const cid = code.split('-')[0];
        if (!cid || seenCid.has(cid)) continue;
        seenCid.add(cid);
        const row = catalog.byCode.get(code);
        const name = row?.[0] || catalog.byCid.get(cid) || `角色#${cid}`;
        const skinSet = new Set([code, ...(usedSkinsByCid.get(cid) || [])].filter(Boolean));
        const skins = [...skinSet].map(sc => {
          const r = catalog.byCode.get(sc);
          return { code: sc, name: r?.[4] || skinNameByCode.get(sc) || '', requiredLevel: Number.isFinite(entry.level) ? entry.level : 0 };
        });
        members.push({
          cid,
          code,
          name,
          requiredLevel: Math.max(Number(entry.level) || 0, maxLevelByCid.get(cid) ?? 0),
          attr: entry.attr || row?.[1] || '',
          damage: entry.damage || (row?.[2] === '魔' ? '魔法' : row?.[2] === '物' ? '物理' : ''),
          skins
        });
      }
      // 每回合：站位 + 技能/普攻 + 服装 + 破限 + 行动顺序（插件「一键调整站位/服装」用）
      // 召唤物（type: pet，如魔法增幅器）只带站位，插件按「场上不属于攻略角色的那个单位」找它
      const rounds = (roundObj?.memberRoundInfos || []).map(round => (round.member || [])
        .filter(m => m && (m.type === 'pet' || m.content_id))
        .map(m => m.type === 'pet' ? {
          cid: '', pet: true, name: String(m.name || m.id || '召唤物'), act: 'pet', burst: 0, order: Number.isFinite(m.memberIndex) ? m.memberIndex : -1,
          pos: Number.isFinite(m.memberPosition) ? m.memberPosition : -1
        } : ({
          cid: String(m.content_id),
          code: String(m.currentSkin?.name_code || ''),
          act: actOf(m.actionType),
          burst: Number(m.choose_burst) || 0,
          // 作者这件服装的破度（0..5）与技能潜能点数（0..3），选轴页据此做 SP / CD 相对检查
          lv: Number.isFinite(m.currentLevel) ? m.currentLevel : null,
          pot: Number.isFinite(m.currentPotential) ? m.currentPotential : null,
          order: Number.isFinite(m.memberIndex) ? m.memberIndex : -1,
          pos: Number.isFinite(m.memberPosition) ? m.memberPosition : -1
        })));
      // sp[r]：作者第 r 回合行动后的剩余 SP（GameKee 排轴 spRemaining）
      const sp = (roundObj?.memberRoundInfos || []).map(round => Number.isFinite(round.spRemaining) ? round.spRemaining : null);
      // union[r]：公会战第 r 回合兰斯洛特的行动（见 unionOf），整队都没有就不带这个字段
      const union = (roundObj?.memberRoundInfos || []).map(unionOf);
      return { index: ti, members, rounds, sp, ...(union.some(Boolean) ? { union } : {}) };
    }).filter(t => t.members.length > 0);

    const maxSize = teams.reduce((m, t) => Math.max(m, t.members.length), 0);
    const kind = data.type === 3 || maxSize > 5 ? 'guild' : (data.type === 2 || teams.length > 1 ? 'fiend' : 'standard');
    return {
      id: data.id,
      version: 3,
      title: cleanText(data.title || ''),
      desc: cleanText(data.desc || ''),
      kind,
      boss: data.boss ? { name: data.boss.name || '', attr: data.boss.attr || '' } : null,
      teams,
      // 作者面板（tools/guide-crawl.mjs 已裁剪）：只留数值与服装潜能，选轴页拿来和我的面板对比
      panel: compactPanel(data.panel)
    };
  }

  // 公会战「兰斯洛特行动」（GameKee 排轴每回合一项）：新版排轴是 bossAction = 技能名或「待命」，
  // 旧版是 unionSetting = { actionType: 'battle' | 'dead', skill, level }，dead 表示这回合不出手（默认值「dead 救赎之击 1」）。
  // 出手时返回 { skill, level }（新版没有等级，level = null）；新版写「待命」返回 { skill: '', level: null, idle: true }；没写 / dead 返回 null。
  function unionOf(round) {
    const u = round?.unionSetting;
    if (u && typeof u === 'object') {
      if (u.actionType !== 'battle' || !u.skill) return null;
      const level = Number(u.level);
      return { skill: String(u.skill).trim(), level: Number.isFinite(level) && level > 0 ? level : null };
    }
    const skill = typeof round?.bossAction === 'string' ? round.bossAction.trim() : '';
    if (skill === '待命') return { skill: '', level: null, idle: true };
    return skill ? { skill, level: null } : null;
  }

  // GameKee 排轴的 actionType：skills = 技能，repel = 击退（游戏 BCA_KNOCKBACK，只有部分服装有），dead = 阵亡，damage / 其他 = 普攻
  function actOf(type) {
    return type === 'skills' ? 'skill' : type === 'repel' ? 'repel' : type === 'dead' ? 'dead' : 'attack';
  }

  function normalizeBattleV2(data, catalog) {
    if (!data) return null;
    let parsed = null;
    try { parsed = typeof data.content === 'string' ? JSON.parse(data.content) : data.content; } catch { }
    if (!parsed) return null;
    const teams = [];
    const seenSigs = new Set();
    // 旧版（v2）排轴：ourPositionData 是 12 格数组，下标 = 行×4 + 列（与 v3 的 memberPosition 同一套格子）；
    // ourSortData 是出手顺序，每项带本回合服装 currentSkin 与 actionType（见 actOf）。
    // 注意：v2 作者常把左边画成前排（与 v3 相反），这里不翻转，由选轴页的「左右翻转」按钮决定。
    for (const round of parsed.roundInfos || []) {
      const seen = new Set();
      const members = [];
      const posByCid = new Map();
      (round.ourPositionData || []).forEach((pos, index) => {
        if (!pos || !pos.name) return;
        const cid = String(pos.content_id || pos.name);
        if (!posByCid.has(cid)) posByCid.set(cid, index);
      });
      const sorted = (round.ourSortData || []).filter(entry => entry && entry.name);
      const source = sorted.length ? sorted : (round.ourPositionData || []).filter(entry => entry && entry.name);
      const skinOf = entry => {
        const code = String(entry.currentSkin?.name_code || '');
        if (!code) return null;
        // wiki 数据表没收录的角色：服装名取攻略自带的 skin[{name, name_code}]
        const own = Array.isArray(entry.skin) ? entry.skin.find(s => String(s?.name_code) === code)?.name : '';
        return { code, name: catalog.byCode.get(code)?.[4] || entry.currentSkin?.name || own || '', requiredLevel: 0 };
      };
      for (const pos of round.ourPositionData || []) {
        // 召唤物（type: pet，如魔法增幅器）不是队员，只在回合里带站位（与 v3 一致）
        if (!pos || !pos.name || pos.type === 'pet') continue;
        const cid = String(pos.content_id || pos.name);
        if (seen.has(cid)) continue;
        seen.add(cid);
        const name = catalog.byCid.get(cid) || pos.name;
        const skins = [];
        for (const entry of [pos, ...source.filter(e => String(e.content_id || e.name) === cid)]) {
          const skin = skinOf(entry);
          if (skin && !skins.some(s => s.code === skin.code)) skins.push(skin);
        }
        members.push({
          cid,
          code: skins[0]?.code || '',
          name,
          requiredLevel: 0,
          attr: pos.attr || '',
          damage: pos.damage || '',
          skins
        });
      }
      const acts = source.map((entry, order) => {
        const cid = String(entry.content_id || entry.name);
        if (entry.type === 'pet') return { cid: '', pet: true, name: String(entry.name || '召唤物'), act: 'pet', burst: 0, order, pos: posByCid.has(cid) ? posByCid.get(cid) : -1 };
        return {
          cid,
          code: String(entry.currentSkin?.name_code || ''),
          act: actOf(entry.actionType),
          burst: 0,
          lv: null,
          pot: null,
          order,
          pos: posByCid.has(cid) ? posByCid.get(cid) : -1
        };
      }).filter(act => act.pos >= 0);
      const sig = members.map(m => m.name).sort().join('|');
      if (members.length && !seenSigs.has(sig)) {
        seenSigs.add(sig);
        teams.push({ index: teams.length, members, rounds: acts.length ? [acts] : [], sp: [], union: acts.length ? [unionOf(round)] : [] });
      } else if (members.length && acts.length) {
        const team = teams.find(t => t.members.map(m => m.name).sort().join('|') === sig);
        if (team) { team.rounds.push(acts); team.union.push(unionOf(round)); }
      }
    }
    for (const team of teams) if (!team.union.some(Boolean)) delete team.union;
    const maxSize = teams.reduce((m, t) => Math.max(m, t.members.length), 0);
    return {
      id: data.id,
      version: 2,
      title: cleanText(data.title || parsed.title || ''),
      desc: cleanText(parsed.remark || data.desc || ''),
      kind: maxSize > 5 ? 'guild' : (teams.length > 1 ? 'fiend' : 'standard'),
      boss: null,
      teams
    };
  }

  // 构建针对某条轴（优先匹配轴内角色）的角色名识别器
  function buildMatcher(axisMembers, catalog) {
    const memberNames = new Set(axisMembers.map(m => m.name));
    const entries = [];
    const added = new Set();
    const push = (token, target, priority, skinHint = '') => {
      const key = `${token}=>${target}`;
      if (!token || added.has(key)) return;
      added.add(key);
      entries.push({ token, lower: token.toLowerCase(), target, priority, skinHint });
    };

    // 1. 轴内角色全名 & 别名（最高优先级）
    for (const name of memberNames) push(name, name, 3);
    for (const [alias, target] of Object.entries(CHAR_ALIASES)) {
      if (memberNames.has(target)) push(alias, target, 2, BINDING_HINTS[alias] ? alias : '');
    }
    // 2. 轴内角色的服装关键词（如「天守」「顶偶」「巫女」「盾皮」等）
    for (const name of memberNames) {
      for (const c of catalog.costumesByChar.get(name) || []) {
        if (c.name && c.name.length >= 2) push(c.name, name, 2, c.name);
      }
    }
    // 3. 若轴内无成员（纯文本攻略），回退到全图鉴角色名与别名
    if (!memberNames.size) {
      for (const name of catalog.allNames) push(name, name, 1);
      for (const [alias, target] of Object.entries(CHAR_ALIASES)) {
        if (catalog.allNames.has(target)) push(alias, target, 1, BINDING_HINTS[alias] ? alias : '');
      }
    }
    // 长词优先，避免短别名截断长词
    entries.sort((a, b) => b.token.length - a.token.length || b.priority - a.priority);
    return entries;
  }

  function matchCharsInClause(clause, matcher) {
    const lower = clause.toLowerCase();
    const found = [];
    const spans = [];
    for (const entry of matcher) {
      let idx = lower.indexOf(entry.lower);
      while (idx >= 0) {
        const end = idx + entry.lower.length;
        const overlaps = spans.some(([s, e]) => idx < e && end > s);
        // 对纯英文短别名（如 dj / utm）要求前后非英文字母（允许紧跟数字如 dj90 / utm90）
        const ascii = /^[a-z]+$/i.test(entry.token);
        const boundaryOk = !ascii || ((idx === 0 || !/[a-z]/i.test(lower[idx - 1])) && (end === lower.length || !/[a-z]/i.test(lower[end])));
        if (!overlaps && boundaryOk) {
          spans.push([idx, end]);
          if (!found.some(f => f.target === entry.target)) found.push(entry);
        }
        idx = lower.indexOf(entry.lower, end);
      }
    }
    return found;
  }

  function stripMatchedNames(clause, matches) {
    let rest = clause;
    for (const m of matches) {
      rest = rest.replace(new RegExp(m.token.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'gi'), '');
    }
    return rest.replace(/[\s、和与及+＋/]/g, '').trim();
  }

  function extractMemberDirectives(clause, targetName) {
    const patch = {};
    const reasons = [];

    // 1. 双抗（支持「90双抗」「双90」「双抗」）
    const dual = clause.match(/(\d{1,3})\s*%?\s*双抗/) || clause.match(/双\s*(\d{2,3})\s*%?/) || (/(?:双抗)/.test(clause) ? [null, '90'] : null);
    if (dual) {
      const v = Number(dual[1]);
      patch.physDefense = v;
      patch.magicDefense = v;
      reasons.push(`${v}%双抗`);
    } else {
      // 2. 物抗 / 防御
      const physNum = clause.match(/(\d{1,3})\s*%?\s*(?:物抗|物理抗性|物防|防御)/);
      if (physNum) {
        patch.physDefense = Number(physNum[1]);
        reasons.push(`${patch.physDefense}%物抗`);
      } else if (/(?:物抗|物防)(?:血量|装|装备)?/.test(clause) && !/无物抗|不用物抗/.test(clause)) {
        patch.physDefense = 90;
        reasons.push('90%物抗');
      }
      // 3. 魔抗
      const magNum = clause.match(/(\d{1,3})\s*%?\s*(?:魔抗|魔法抗性|魔防)/);
      if (magNum) {
        patch.magicDefense = Number(magNum[1]);
        reasons.push(`${patch.magicDefense}%魔抗`);
      } else if (/(?:魔抗|魔防)(?:血量|装|装备)?/.test(clause) && !/无魔抗|不用魔抗/.test(clause)) {
        patch.magicDefense = 90;
        reasons.push('90%魔抗');
      }
      // 4. 简写如「泳泰90」（角色名后紧跟 90/100/140 且无其它单位）
      if (patch.physDefense == null && patch.magicDefense == null) {
        const bare = clause.match(/(?:^|[^\d+＋])(90|100|110|120|130|140)\s*%?\s*$/);
        if (bare && !/[+＋]\s*\d/.test(clause)) {
          patch.physDefense = Number(bare[1]);
          reasons.push(`${patch.physDefense}%物抗`);
        }
      }
    }

    // 5. 生命下限（如 11000 血量 / 21000以上血量）
    const hpFloor = clause.match(/(?:堆到|达到|至少|不低于|大于|高于)?\s*(\d{4,5})\s*(?:以上)?的?(?:血量|生命|hp)/i);
    if (hpFloor) {
      patch.minHp = Number(hpFloor[1]);
      patch.preferHp = true;
      reasons.push(`生命≥${patch.minHp}`);
    } else if (/(?:叠血|堆血|堆血量|血量装|血量装备|纯血|穿血量|血量只能比|(?:物抗|魔抗|双抗)血量)/.test(clause)) {
      patch.preferHp = true;
      reasons.push('叠血量');
    }

    // 6. 魔法力目标 / 黛安娜盾皮
    const magGoal = clause.match(/(\d{3,4})\s*(?:以上)?(?:魔法力|魔攻)/);
    if (magGoal) {
      patch.goal = Number(magGoal[1]);
      reasons.push(`魔法力≥${patch.goal}`);
      if (targetName === '黛安娜') patch.role = 'shield';
    }
    if (targetName === '黛安娜' && /(?:盾皮|堆魔法力|全魔法力|叠魔法力|尽可能叠魔法力)/.test(clause)) {
      patch.role = 'shield';
      patch.preferSub = 6;
      if (!reasons.some(r => r.includes('魔法力'))) reasons.push('盾皮叠魔法力');
    }
    const atkGoal = clause.match(/(\d{3,4})\s*(?:以上)?(?:攻击力?|物攻)/);
    if (atkGoal) {
      patch.goal = Number(atkGoal[1]);
      reasons.push(`攻击≥${patch.goal}`);
    }

    // 6.5 攻略参考面板（如「阿奇拉：3681/385.36（66C）」「火兔：3484/453.16%」）
    const pairRef = clause.match(/(\d{3,5})\s*[\/／]\s*(\d{2,4}(?:\.\d+)?)\s*%?/);
    if (pairRef) {
      const p = Number(pairRef[1]);
      const c = Number(pairRef[2]);
      if (p >= 500 && c >= 100 && c <= 2000) {
        patch.fitPower = p;
        patch.fitCdmg = c;
        reasons.push(`参考面板 ${p}/${c}%`);
      }
    }
    const cScore = clause.match(/(\d{2,3})\s*[cC](?:$|[^\da-zA-Z])/);
    if (cScore && Number(cScore[1]) >= 20 && Number(cScore[1]) <= 99) {
      patch.refC = Number(cScore[1]);
      if (!reasons.some(r => r.includes('C'))) reasons.push(`参考${cScore[1]}C`);
    }

    // 7. 副词条偏好
    if (/(?:副词条.*?(?:魔法力(?:%|百分比)|魔攻%)|15\s*魔法力(?:%|百分比)|全魔法力副词条|全刷魔法力)/.test(clause)) {
      patch.preferSub = 6;
      reasons.push('副词条偏好魔法力%');
    } else if (/(?:副词条.*?(?:攻击力?[（(]?(?:%|百分比)[）)]?|物攻%)|15\s*攻击力?(?:%|百分比)|全攻击力[（(]?%[）)]?副词条|全刷攻击力)/.test(clause)) {
      patch.preferSub = 4;
      reasons.push('副词条偏好攻击%');
    } else if (/(?:副词条.*?(?:爆伤|暴伤|致命伤害)|全爆伤副词条|15\s*爆伤)/.test(clause)) {
      patch.preferSub = 10;
      reasons.push('副词条偏好爆伤');
    } else if (/(?:副词条.*?生命(?:%|百分比)|全生命副词条)/.test(clause)) {
      patch.preferSub = 2;
      reasons.push('副词条偏好生命%');
    }

    // 8. 潜能绑定提示（如「罗安绑兔罗」「没有的话绑原皮」「阿奇拉绑僵尸皮」）
    const bindMatch = clause.match(/绑(?:定)?([^\s，,。；;+（()）!！、]{1,10})/);
    if (bindMatch) {
      let hint = bindMatch[1];
      if (!/^(?:原皮|盾皮|婚皮)$/.test(hint)) hint = hint.replace(/皮$/, '');
      if (hint) {
        patch.bindingHint = hint;
        reasons.push(`绑${hint}`);
      }
    }

    return { patch, reasons };
  }

  function parseRequirements(axis, globalText, catalog, articleTitle = '') {
    const teams = axis.battle?.teams || [];
    const allMembers = teams.flatMap(t => t.members);
    const matcher = buildMatcher(allMembers, catalog);
    const combinedGlobal = `${articleTitle}\n${globalText || ''}`;
    const axisText = `${axis.text || ''}\n${axis.battle?.desc || ''}\n${axis.foldText || ''}`;

    const globalRule = { physDefense: null, magicDefense: null, preferHp: false, reasons: [] };
    const supportRule = { physDefense: null, magicDefense: null, preferHp: false, reasons: [] };
    const skipTeams = new Set();
    const memberOverrides = {}; // charName -> { physDefense, magicDefense, minHp, preferHp, role, goal, preferSub, bindingHints[], reasons[] }

    const ensureOverride = name => {
      if (!memberOverrides[name]) memberOverrides[name] = { bindingHints: [], reasons: [] };
      return memberOverrides[name];
    };

    const mergePatch = (target, patch, reasons) => {
      for (const [k, v] of Object.entries(patch)) {
        if (v == null) continue;
        if (k === 'bindingHint') {
          if (!target.bindingHints.includes(v)) target.bindingHints.push(v);
        } else {
          target[k] = v;
        }
      }
      for (const r of reasons) {
        if (!target.reasons.includes(r)) target.reasons.push(r);
      }
    };

    // --- 1. 解析全局规则（文章开头 + 轴内全员声明） ---
    function scanGlobal(text, isAxisLocal) {
      for (const rawLine of String(text || '').split('\n')) {
        const line = rawLine.trim();
        if (!line) continue;
        // 跳过装备的队伍：支持「1队不需要装备」「1，2队不需要装备」「前两队都是垫队，不需要装备」
        for (const m of line.matchAll(/([123一二三](?:[\s、，,和与/]*[123一二三])*)\s*队.{0,8}?(?:不需要|不用|不穿|无需)(?:穿)?装备/g)) {
          for (const ch of m[1].matchAll(/[123一二三]/g)) {
            const idx = { '1': 0, '一': 0, '2': 1, '二': 1, '3': 2, '三': 2 }[ch[0]];
            if (idx != null) skipTeams.add(idx);
          }
        }
        if (/前[两2二]队.{0,12}?(?:不需要|不用|不穿|无需)(?:穿)?装备/.test(line)) {
          skipTeams.add(0);
          skipTeams.add(1);
        }
        // 全员血量 / 固定伤害 Boss（避免把「抗住固定伤害技能」误判为全员无视抗性）
        if (/(?:boss|魔兽|会战).{0,8}(?:为|是)(?:物理|魔法)?固定伤害|全员(?:穿|堆|都穿)?血量装|全员(?:穿|堆)?血量/i.test(line)) {
          if (isAxisLocal || globalRule.physDefense == null) {
            globalRule.physDefense = 0;
            globalRule.magicDefense = 0;
            globalRule.preferHp = true;
            if (!globalRule.reasons.includes('全员血量装（固伤/无视抗性）')) globalRule.reasons.push('全员血量装（固伤/无视抗性）');
          }
        }
        // 全员双抗 / 物抗 / 魔抗
        const gDual = line.match(/全员(?:堆|穿|需要|要)?(?:到)?\s*(\d{1,3})\s*%?\s*双抗/);
        const gPhys = line.match(/全员(?:堆|穿|需要|要)?(?:到)?\s*(\d{1,3})\s*%?\s*(?:物抗|物理抗性|物防|防御)/);
        const gMag = line.match(/全员(?:堆|穿|需要|要)?(?:到)?\s*(\d{1,3})\s*%?\s*(?:魔抗|魔法抗性|魔防)/);
        if (gDual) {
          globalRule.physDefense = Number(gDual[1]);
          globalRule.magicDefense = Number(gDual[1]);
          globalRule.reasons.push(`全员${gDual[1]}%双抗`);
        } else if (gPhys) {
          // 排除「辅助全员」单独处理
          if (/辅助全员/.test(line)) {
            supportRule.physDefense = Number(gPhys[1]);
            supportRule.reasons.push(`辅助${gPhys[1]}%物抗`);
          } else {
            globalRule.physDefense = Number(gPhys[1]);
            globalRule.reasons.push(`全员${gPhys[1]}%物抗`);
          }
        } else if (gMag) {
          if (/辅助全员/.test(line)) {
            supportRule.magicDefense = Number(gMag[1]);
            supportRule.reasons.push(`辅助${gMag[1]}%魔抗`);
          } else {
            globalRule.magicDefense = Number(gMag[1]);
            globalRule.reasons.push(`全员${gMag[1]}%魔抗`);
          }
        }
        // 其余人 / 其他辅助 堆血量
        if (/(?:其余人|其他人|其余辅助|其他辅助).*?(?:堆血量|叠血|穿血量|血量装)/.test(line)) {
          supportRule.preferHp = true;
          if (supportRule.physDefense == null) supportRule.physDefense = 0;
          if (supportRule.magicDefense == null) supportRule.magicDefense = 0;
          if (!supportRule.reasons.includes('其余辅助堆血量')) supportRule.reasons.push('其余辅助堆血量');
        }
      }
    }

    scanGlobal(combinedGlobal, false);
    scanGlobal(axisText, true);

    // --- 2. 解析逐行单人覆盖 ---
    const textDetectedMembers = [];
    for (const rawLine of axisText.split('\n')) {
      const line = rawLine.trim();
      if (!line) continue;
      // 去掉括号里的非配置干扰，如「（超杀少2e）」但保留「（%）」
      const clauses = line.split(/[，,。；;！!]/).map(s => s.trim()).filter(Boolean);
      let pendingSubjects = [];
      let lastSubjects = [];
      for (const clause of clauses) {
        // 忽略明显的全局子句，避免把「全员」误挂到上一句角色上
        if (/^(?:全员|其余人|其他人|其余辅助|其他辅助|辅助全员|[123一二三]队)/.test(clause)) {
          pendingSubjects = [];
          lastSubjects = [];
          continue;
        }
        const matches = matchCharsInClause(clause, matcher);
        for (const m of matches) {
          if (!textDetectedMembers.includes(m.target)) textDetectedMembers.push(m.target);
        }
        const remainder = stripMatchedNames(clause, matches);
        // 若子句里只有角色名（如「屁弓，风盾90双抗」里的「屁弓」），暂存给下一个子句共用
        if (matches.length && !remainder) {
          pendingSubjects.push(...matches.map(m => m.target));
          continue;
        }
        const canContinue = /^(?:副词条|15|全|堆|叠|穿|绑|没有|无|有|需要|必须|尽量|血量|生命|物抗|魔抗|双抗|盾皮|攻击|魔法力|\d{2,5})/.test(clause);
        const subjects = matches.length ? [...new Set([...pendingSubjects, ...matches.map(m => m.target)])] : (canContinue ? lastSubjects : []);
        if (matches.length) pendingSubjects = [];
        if (!subjects.length) { lastSubjects = []; continue; }

        let appliedAny = false;
        for (const name of subjects) {
          const { patch, reasons } = extractMemberDirectives(clause, name);
          if (Object.keys(patch).length) {
            mergePatch(ensureOverride(name), patch, reasons);
            appliedAny = true;
          }
        }
        // 更新当前行的续接主语（例如「罗安魔抗血量装备，副词条15魔法力百分比，罗安绑兔罗」）
        if (matches.length) lastSubjects = subjects;
        else if (!appliedAny) lastSubjects = [];
      }
    }

    // --- 3. 判定 Boss 属性与是否建议开启属性克制 ---
    const bossAttr = axis.battle?.boss?.attr || (combinedGlobal.match(/[（(]([火水风光暗])[）)]/)?.[1] || '');
    const counterAttr = COUNTER_BY_BOSS[bossAttr] || '';
    // 「服装预设」页逐套改过定位时：这名角色只要有一套算 C 就当输出（bd2-outfit.js isC）
    const outfitLib = root.BD2Outfit ?? (typeof module !== 'undefined' && module.exports ? (() => { try { return require('./bd2-outfit.js'); } catch { return null; } })() : null);
    const hasCounterDps = Boolean(counterAttr && allMembers.some(m => {
      const list = catalog.costumesByChar.get(m.name) ?? [];
      const row = list[0];
      const dps = !row || (outfitLib?.isC ? list.some(c => outfitLib.isC(catalog.byCode.get(c.code))) : row.role !== '辅助');
      return (m.attr === counterAttr || row?.element === counterAttr) && dps;
    }));

    // 默认抗性（若攻略既未提固伤也未提抗性，保持 90% 物抗）
    const defaultDefenseType = globalRule.magicDefense > 0 && !(globalRule.physDefense > 0) ? 'magic' : 'physical';
    const defaultDefenseTarget = globalRule.physDefense != null || globalRule.magicDefense != null
      ? (defaultDefenseType === 'magic' ? (globalRule.magicDefense ?? 0) : (globalRule.physDefense ?? 0))
      : 90;

    return {
      globalRule,
      supportRule,
      skipTeams: [...skipTeams].sort((a, b) => a - b),
      memberOverrides,
      bossAttr,
      advantage: hasCounterDps,
      defaultDefenseType,
      defaultDefenseTarget,
      textDetectedMembers
    };
  }

  // 解析角色绑定的服装 ID（按优先级尝试攻略里的 ['兔罗', '原皮'] 等提示）
  function resolveBindingId(hints, character, ownedOutfits) {
    const list = Array.isArray(hints) ? hints : (hints ? [hints] : []);
    if (!list.length || !ownedOutfits?.length) return -1;
    for (const hint of list) {
      const keys = BINDING_HINTS[hint] || [hint];
      if (keys.includes('__BASE__')) {
        const sorted = [...ownedOutfits].sort((a, b) => a.Id - b.Id);
        if (sorted[0]?.Id != null) return sorted[0].Id;
        continue;
      }
      for (const k of keys) {
        const hit = ownedOutfits.find(o => o.name && o.name.includes(k));
        if (hit) return hit.Id;
      }
    }
    return -1;
  }

  // 将任意 GameKee 攻略（文章 JSON + 已抓取的 battle 详情）整理成可直接导入的指南对象
  function assembleGuide({ id, url, title, summary, updatedAt, contentNodes, contentHtml, battlesByRef, bdRows, extraNames }) {
    const catalog = buildCatalog(bdRows, extraNames);
    let globalText = '';
    let rawAxes = [];

    if (Array.isArray(contentNodes) && contentNodes.length) {
      const parsed = extractAxesFromSlate(contentNodes);
      globalText = parsed.globalText;
      rawAxes = parsed.axes;
    } else if (contentHtml) {
      globalText = stripHtml(contentHtml);
    }

    // 兜底：若文章没有 battle-array 但有纯文本角色配置，生成一个文本轴
    if (!rawAxes.length && globalText) {
      rawAxes = [{ section: '攻略正文', title: title || '文本攻略', teamCode: extractTeamCode(globalText), text: globalText, foldText: '', images: [], battleRef: null }];
    }

    const axes = rawAxes.map((raw, index) => {
      const refKey = raw.battleRef ? `${raw.battleRef.version}:${raw.battleRef.tempId}` : null;
      const battleRaw = refKey ? battlesByRef?.[refKey] : null;
      const battle = battleRaw
        ? (raw.battleRef.version >= 3 ? normalizeBattleV3(battleRaw, catalog) : normalizeBattleV2(battleRaw, catalog))
        : null;
      const axis = {
        index,
        section: raw.section || '',
        title: raw.title || battle?.title || `轴 #${index + 1}`,
        teamCode: raw.teamCode || '',
        text: raw.text || '',
        foldText: raw.foldText || '',
        images: raw.images || [],
        battleRef: raw.battleRef || null,
        battle
      };
      axis.rules = parseRequirements(axis, globalText, catalog, title);
      // 若无 battle-array，则用正文检测到的角色构造单队（最多 7 人）
      if (!axis.battle && axis.rules.textDetectedMembers.length) {
        const members = axis.rules.textDetectedMembers.slice(0, 7).map(name => {
          const row = catalog.costumesByChar.get(name)?.[0];
          return { cid: '', code: row?.code || '', name, requiredLevel: 0, attr: row?.element || '', damage: row?.damage === '魔' ? '魔法' : '物理', skins: [] };
        });
        axis.battle = { id: 0, version: 0, title: axis.title, desc: '', kind: members.length > 5 ? 'guild' : 'standard', boss: axis.rules.bossAttr ? { name: '', attr: axis.rules.bossAttr } : null, teams: [{ index: 0, members }] };
      }
      return axis;
    }).filter(axis => axis.battle?.teams?.length);

    return {
      schema: 1,
      id: id || 0,
      url: url || (id ? `https://www.gamekee.com/zsca2/${id}.html` : ''),
      title: cleanText(title || '自定义攻略'),
      summary: cleanText(summary || ''),
      updatedAt: updatedAt || null,
      fetchedAt: new Date().toISOString(),
      globalText,
      axes
    };
  }

  const api = {
    CHAR_ALIASES,
    BINDING_HINTS,
    COUNTER_BY_BOSS,
    ELEMENT_CODE,
    parseTarget,
    extractAxesFromSlate,
    buildCatalog,
    normalizeBattleV3,
    unionOf,
    normalizeBattleV2,
    parseRequirements,
    resolveBindingId,
    assembleGuide
  };

  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.BD2Guide = api;
})(globalThis);
