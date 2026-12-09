// 「MOD 设置」页的中文对照表（ui/view-mods.js 使用）。键：插件 GUID → 分组 → 原始键名，都按 cfg 文件里的原文写。
// 没收录的选项照样能改，只是显示英文原文；插件更新后新增的选项在这里补一行即可。
// 字段：name 中文名；desc 中文说明（不写就用 cfg 里的原说明）；values 取值翻译；
//      action 一次性操作（游戏运行时由插件响应，页面只读并提示去游戏内点）；readonly 只读；adv 默认收起。
(function (root) {
  'use strict';
  const BDX = 'lynesth.bd2.browndustx';
  const supporter = text => `赞助者功能（支持 BDX 作者后解锁，未解锁只能保持默认）：${text}`;

  root.BD2ModCfgZh = {
    // 通用取值翻译（下拉框里显示「中文（原值）」）
    values: {
      Yes: '是', No: '否', Default: '默认', Disabled: '关闭', None: '无', All: '全部',
      Fatal: '致命', Error: '错误', Warning: '警告', Warn: '警告', Message: '消息', Info: '信息', Debug: '调试',
    },
    valueRules: [[/^Landscape /, '横屏 '], [/^Portrait /, '竖屏 ']],

    plugins: {
      BepInEx: { name: 'BepInEx 加载器', desc: '所有 MOD 的底层加载框架：日志、控制台、启动入口。一般不用改，改错可能导致所有 MOD 失效。', adv: true },
      'cc.bd2.prestigeskin': { name: '至臻换肤', desc: '给已拥有的服装换上官方至臻外观并解锁至臻互动，只在本地显示，不发往服务器。游戏内按 F9 打开它的面板。' },
      'com.bepis.bepinex.configurationmanager': { name: '游戏内 MOD 设置窗口', desc: '游戏里按 F8 打开的英文设置窗口。有了本页之后一般不用再开它。' },
      'local.bd2.skinmod': { name: '至臻皮肤（旧版 SkinMod）', desc: '旧版换肤插件，已被「至臻换肤」BD2PrestigeSkin 取代。' },
      'local.browndust.snapshot': { name: '账号采集器 + F10 配装助手 + F11 自动钓鱼', desc: '本项目的游戏插件：导出账号快照给规划器，提供游戏内 F10 配装助手和 F11 自动钓鱼。' },
      'local.browndust.netproxy': { name: '游戏连接走代理', desc: '本项目的游戏插件（和账号采集器同一个 DLL）：不开 TUN 时，把游戏主服务器连接和断网检测这些直连的 TCP 连接转进本机 Clash（SOCKS5），域名交给 Clash 解析。Clash 没开时自动直连。' },
      [BDX]: { name: 'BrownDustX 综合增强', desc: '自定义 MOD 资源（立绘 / 动画替换）以及画面、大厅、装备方面的便捷功能。带 ✿ 的是赞助者功能。' },
      'lynesth.bd2.gearexport': { name: '装备导出', desc: 'BrownDustX 附带的小工具：把全部装备导出为 JSON。本项目的账号快照已含装备，一般用不到。' },
      'lynesth.bd2.selectivetitlecall': { name: '标题语音挑选', desc: '标题画面会由角色喊出游戏名（Title Call）；关掉的角色不会再被抽到。分组按该角色有哪种语言的语音划分。' },
      'lynesth.bd2.specialcontent': { name: 'BrownDustX 特殊内容', desc: 'BrownDustX 的彩蛋内容。' },
    },

    sections: {
      'BepInEx|Caching': '缓存', 'BepInEx|Chainloader': '插件加载', 'BepInEx|Harmony.Logger': 'Harmony 日志',
      'BepInEx|Logging': '日志', 'BepInEx|Logging.Console': '日志 · 控制台窗口', 'BepInEx|Logging.Disk': '日志 · 日志文件',
      'BepInEx|Preloader': '预加载', 'BepInEx|Preloader.Entrypoint': '预加载 · 入口',
      'com.bepis.bepinex.configurationmanager|Filtering': '筛选', 'com.bepis.bepinex.configurationmanager|General': '通用',
      'local.bd2.skinmod|Skin Redirect': '换肤', 'local.bd2.skinmod|UI': '界面',
      'local.browndust.snapshot|Assistant': '配装助手', 'local.browndust.snapshot|Fishing': '自动钓鱼', 'local.browndust.snapshot|Export': '快照导出', 'local.browndust.snapshot|Display': '画面', 'local.browndust.snapshot|Daily': '一键日常',
      'local.browndust.netproxy|Proxy': '代理',
      [`${BDX}|`]: '基础', [`${BDX}|Alternate Costumes`]: '替换服装（和谐版）', [`${BDX}|Battle`]: '战斗', [`${BDX}|General`]: '通用',
      [`${BDX}|Glupy Diner`]: '格鲁皮餐厅（Glupy Diner）', [`${BDX}|Graphics`]: '画面', [`${BDX}|Lobby`]: '大厅', [`${BDX}|Minigames`]: '小游戏',
      [`${BDX}|Quality of Life - Battle`]: '便捷 · 战斗', [`${BDX}|Quality of Life - Fated Guests`]: '便捷 · Fated Guests 互动',
      [`${BDX}|Quality of Life - Gear`]: '便捷 · 装备', [`${BDX}|Quality of Life - General`]: '便捷 · 通用', [`${BDX}|Quality of Life - Lobby`]: '便捷 · 大厅',
      [`${BDX}|xx EXPERIMENTAL xx`]: '实验功能',
      'lynesth.bd2.gearexport|Tools': '工具',
      'lynesth.bd2.selectivetitlecall|1. Korean & Japanese': '1. 韩语、日语都有', 'lynesth.bd2.selectivetitlecall|2. Korean only': '2. 只有韩语',
      'lynesth.bd2.selectivetitlecall|3. Japanese only': '3. 只有日语',
      'lynesth.bd2.specialcontent|Special Content': '特殊内容',
    },

    entries: {
      // ---- BepInEx 加载器 ----
      'BepInEx|Caching|EnableAssemblyCache': { name: '启用程序集缓存', desc: '缓存插件扫描结果，加快启动。' },
      'BepInEx|Chainloader|HideManagerGameObject': { name: '隐藏 BepInEx 管理对象', desc: 'BD2 2.40.15 起必须开：不开的话（没装 BDX 时）游戏启动第一帧就把管理对象清掉，F8 MOD 设置、F9 换肤等插件的快捷键全部失效。格鲁菲终端插件发现被清掉时会自动打开，重开游戏生效。' },
      'BepInEx|Harmony.Logger|LogChannels': { name: 'Harmony 日志频道', desc: '记录哪些 Harmony 补丁日志。IL 会导出整段补丁代码，只在排查问题时用。' },
      'BepInEx|Logging|UnityLogListening': { name: '收集游戏自身日志', desc: '把 Unity（游戏本体）的日志也纳入 BepInEx 日志。' },
      'BepInEx|Logging|LogConsoleToUnityLog': { name: '标准输出写入 Unity 日志', desc: '只在 Unity 日志里看不到控制台输出时才开。' },
      'BepInEx|Logging.Console|Enabled': { name: '显示日志控制台窗口', desc: '启动游戏时额外弹出一个黑色日志窗口。' },
      'BepInEx|Logging.Console|PreventClose': { name: '禁止关闭控制台', desc: '去掉控制台窗口的关闭按钮（关掉控制台会连带关掉游戏）。' },
      'BepInEx|Logging.Console|ShiftJisEncoding': { name: '控制台用 Shift-JIS 编码', desc: '关闭时用 UTF-8。中文环境保持关闭。' },
      'BepInEx|Logging.Console|StandardOutType': { name: '控制台输出方式', desc: 'Auto 由 BepInEx 决定；ConsoleOut 优先输出到控制台；StandardOut 优先输出到标准输出。', values: { Auto: '自动' } },
      'BepInEx|Logging.Console|LogLevels': { name: '控制台显示的日志级别', desc: '控制台窗口里显示哪些级别的日志。' },
      'BepInEx|Logging.Disk|WriteUnityLog': { name: '日志文件包含游戏自身日志', desc: '把 Unity（游戏本体）的日志也写进日志文件。' },
      'BepInEx|Logging.Disk|AppendLog': { name: '日志追加写入', desc: '开启后每次启动接着上次写，不覆盖 LogOutput.log，文件会越来越大。' },
      'BepInEx|Logging.Disk|Enabled': { name: '写日志文件', desc: '写 BepInEx/LogOutput.log。排查问题、规划器判断插件是否加载都靠它，建议保持开启。' },
      'BepInEx|Logging.Disk|LogLevels': { name: '日志文件记录的级别', desc: '日志文件里记录哪些级别的日志。' },
      'BepInEx|Preloader|ApplyRuntimePatches': { name: '应用运行时补丁', desc: '应始终开启，除非因为 Harmony 出错进不了游戏。' },
      'BepInEx|Preloader|HarmonyBackend': { name: 'Harmony 补丁后端', desc: '仅供开发调试，保持 auto。' },
      'BepInEx|Preloader|DumpAssemblies': { name: '导出补丁后的程序集', desc: '开发用：存到 BepInEx/DumpedAssemblies。' },
      'BepInEx|Preloader|LoadDumpedAssemblies': { name: '从导出目录加载程序集', desc: '开发调试用，开启后会覆盖上一项。' },
      'BepInEx|Preloader|BreakBeforeLoadAssemblies': { name: '加载前触发调试断点', desc: '开发调试用。' },
      'BepInEx|Preloader.Entrypoint|Assembly': { name: '入口程序集', desc: '改错会导致所有 MOD 无法加载。' },
      'BepInEx|Preloader.Entrypoint|Type': { name: '入口类型', desc: '改错会导致所有 MOD 无法加载。' },
      'BepInEx|Preloader.Entrypoint|Method': { name: '入口方法', desc: '改错会导致所有 MOD 无法加载。' },

      // ---- 游戏内 MOD 设置窗口（ConfigurationManager） ----
      'com.bepis.bepinex.configurationmanager|Filtering|Show advanced': { name: '显示高级设置', desc: '在 F8 窗口里显示标为「高级」的选项（窗口顶部的 Advanced settings 勾选框）。' },
      'com.bepis.bepinex.configurationmanager|Filtering|Show keybinds': { name: '显示快捷键设置' },
      'com.bepis.bepinex.configurationmanager|Filtering|Show settings': { name: '显示普通设置' },
      'com.bepis.bepinex.configurationmanager|General|Show config manager': { name: '打开 F8 窗口的快捷键', desc: '游戏专用插件可能会覆盖这个键，那时这里的设置不生效。' },
      'com.bepis.bepinex.configurationmanager|General|Hide single sections': { name: '隐藏单一分组标题', desc: '插件只有一个分组时不显示分组名。' },
      'com.bepis.bepinex.configurationmanager|General|Plugin collapsed default': { name: '默认折叠插件', desc: '打开 F8 窗口时每个插件都是收起的（名字下面显示「...」）。关掉后默认全部展开。' },

      // ---- 至臻皮肤（旧版） ----
      'local.bd2.skinmod|Skin Redirect|Enable': { name: '启用本地至臻换肤' },
      'local.bd2.skinmod|Skin Redirect|AutoEquipOfficialPrestigeSkins': { name: '自动换上官方至臻皮肤' },
      'local.bd2.skinmod|Skin Redirect|UnlockPrestigeInteractions': { name: '解锁至臻互动' },
      'local.bd2.skinmod|Skin Redirect|ForcePrestigeSkinFlag': { name: '强制标记为至臻皮肤' },
      'local.bd2.skinmod|UI|ToggleMenuKey': { name: '面板快捷键' },

      // ---- 账号采集器 ----
      'local.browndust.snapshot|Display|ForceVSyncOff': { name: '强制关闭垂直同步（防加速）', desc: '开：一直把垂直同步关掉，帧率上限仍照游戏设置（「垂直同步」档按 60 帧）。窗口化运行、两块屏刷新率不同（如笔记本 300 Hz + 外接 60 Hz）时，游戏的「垂直同步」档可能卡不住帧率，冲到上百帧，画面像 2～3 倍速，遇到时再打开。关（默认）：完全照游戏设置。' },
      'local.browndust.snapshot|Daily|Hotkey': { name: '一键日常快捷键', desc: '在游戏里按这个键开始 / 停止一键日常（F10 面板「日常」页和格鲁菲终端「日常」页也能开始）。F8、F9、F10、F11 已被占用。' },
      'local.browndust.snapshot|Assistant|Hotkey': { name: '配装助手快捷键', desc: '游戏内配装助手窗口的显示 / 隐藏键。F8 是 MOD 设置窗口、F9 是换肤面板，冲突时改成 F11、Insert 等。' },
      'local.browndust.snapshot|Assistant|MeltGuard': { name: '分解前拦下受保护装备', desc: '开（默认）：在游戏里手动分解（分解弹窗，或批量强化勾了「强化后自动分解」）时，选中的装备里有受保护的——游戏锁、本地锁、养成页标为有用 / 保护名单、配装计划要用、末日之书里穿着、角色正穿着——就先拦下，弹窗列出是哪几件、为什么受保护；点「仍然分解」才分解，也可以「只分解其余的」或「取消」。助手自己的一键分解、一键日常每日分解不受影响。关：完全不拦。设置项在装了新版插件、进一次游戏后才出现在这里。' },
      'local.browndust.snapshot|Fishing|Hotkey': { name: '自动钓鱼快捷键', desc: '在钓鱼场景按这个键开 / 关自动钓鱼（抛竿、提竿、搏斗、关结果弹窗）。F8、F9、F10 已被占用。' },
      'local.browndust.snapshot|Fishing|LoopCasting': { name: '连续抛竿', desc: '开：钓完一条自动抛下一竿，直到鱼箱满或手动关闭。关：每次开启只钓一竿。' },
      'local.browndust.snapshot|Fishing|FallbackSeconds': { name: '等弱点的秒数（已停用）', desc: '旧版设置：搏斗中等多少秒弱点没出现就改打普通区。新版改为每一波实时比较「等弱点」和「打普通」的伤害 / 时间，不再读这个值；装上新版插件后它会变成残留键，可在本页清理。' },
      'local.browndust.snapshot|Fishing|AutoSell': { name: '鱼箱满了自动整理', desc: '开（默认）：鱼箱满了就先锁定要保留的鱼、解锁品阶不够却上了锁的鱼，再卖掉其余的鱼，换成钓鱼币后继续钓。关：鱼箱满了就停手。只在满了时整理，不按条数。' },
      'local.browndust.snapshot|Fishing|SellEvery': { name: '每钓几条整理鱼箱（已停用）', desc: '旧版设置：每钓这么多条整理一次鱼箱。新版改为鱼箱满了才整理（见「鱼箱满了自动整理」），不再读这个值；装上新版插件后它会变成残留键，可在本页清理。' },
      'local.browndust.snapshot|Fishing|KeepGrade': { name: '保留的最低品阶', desc: '品阶不低于这个值的鱼才可能保留：4 = 只留传说（彩三点，默认）；2 = 稀有（蓝双点）和传说；1 = 所有品阶。「只留 MAX / MIN 尺寸」开着时还要尺寸带 MAX 或 MIN 标记才锁定，其余都卖。游戏里按 F8 改会立即生效。' },
      'local.browndust.snapshot|Fishing|KeepExtremeOnly': { name: '只留 MAX / MIN 尺寸', desc: '开（默认）：品阶够的鱼里只锁定尺寸带 MAX 或 MIN 标记的（达到该鱼的最大或最小尺寸，和鱼箱里的图标同一判定），同一种鱼 MAX、MIN 各只留一条（尺寸更极端的优先），其余同品阶的鱼和重复的都卖掉。关：品阶够的一律保留。游戏里按 F8 改会立即生效。' },
      'local.browndust.snapshot|Fishing|UnlockBelowKeep': { name: '解锁不保留的鱼再卖', desc: '开（默认）：整理鱼箱时，不符合保留条件却上了锁的鱼（包括手动锁的、以前按旧规则锁的传说鱼）先解锁再卖掉。关：已上锁的鱼一律不卖。' },
      'local.browndust.snapshot|Fishing|ReturnOnTimeUp': { name: '时间到自动回钓点', desc: '开（默认）：钓点有房间时长，到点后游戏会等这一竿钓完、提示「游戏时间结束」并把人送回码头；开着时助手关掉提示，等码头的弹窗（渔笼结果等）落定，再回到原来的钓点接着钓（和钓点「移动」按钮同一函数）。关：到点就停手。游戏里按 F8 改会立即生效。' },
      'local.browndust.snapshot|Fishing|UseBait': { name: '自动用饵团', desc: '开（默认）：抛竿前发现饵团效果没了就用一个，和点钓鱼界面的饵团按钮是同一个函数（不弹确认框）。关：不碰饵团。' },
      'local.browndust.snapshot|Fishing|BuyBait': { name: '饵团用完自动买几个', desc: '饵团用完时去钓鱼商店买这么多个（默认 10，0 = 不买）。只用钓鱼币买，绝不花钻石；受商店限购次数和钓鱼币余额限制，买不了就不用饵团接着钓。游戏里按 F8 改会立即生效。' },
      'local.browndust.netproxy|Proxy|Enabled': { name: '游戏连接走代理', desc: '开：游戏的 TCP 连接（主服务器、断网检测）先连本机代理再转发，Clash 的游戏分流规则对它们也生效。代理端口不通时自动直连。关（默认）：全部直连（HTTP 请求本来就跟随系统代理，不受影响）。' },
      'local.browndust.netproxy|Proxy|Address': { name: '代理地址', desc: '填 host:port，必须是 SOCKS5 或 Clash 的混合端口（mixed-port）。留空 = 跟随系统代理（只认本机地址）；系统代理没开时用 127.0.0.1:7890。' },
      'local.browndust.netproxy|Proxy|HandshakeTimeoutMs': { name: '握手超时（毫秒）', desc: '连上代理后，等代理连通游戏服务器的最长时间。节点慢时可以调大；超时这次连接按失败处理，游戏会自己重连。' },
      'local.browndust.netproxy|Proxy|LogEveryConnection': { name: '每次建连都写日志', desc: '开：每次经代理建连都写进 LogOutput.log（断网检测约 5 秒一次，日志会很多）。关：同一个目标只记第一次。' },
      'local.browndust.snapshot|Export|Directory': { name: '快照保存目录', desc: '规划器从这个目录读账号快照，应指向本项目的 captures\\account；改了规划器就读不到新快照。' },

      // ---- BrownDustX ----
      [`${BDX}||Version`]: { name: '配置格式版本', desc: '插件内部使用，不要改。', readonly: true },
      [`${BDX}||Enable Mods`]: { name: '启用 MOD 资源' },
      [`${BDX}||Convert Mods`]: { name: '转换旧版 MOD', desc: '把为旧版 Spine（4.1）制作的 MOD 就地转换成当前游戏能用的格式（可先备份 mods 目录），转换后要重启游戏。', action: true },
      [`${BDX}||REMOVE CENSORSHIP`]: { name: '移除和谐' },
      [`${BDX}|Alternate Costumes|Rou ~ Red Riding Hood`]: { name: '鲁 · 小红帽：用和谐版', desc: '使用鲁「小红帽」服装的和谐（审查）版本。' },
      [`${BDX}|Alternate Costumes|Seir ~ Demon Daughter`]: { name: '赛尔 · 恶魔之女：用和谐版', desc: '使用赛尔「恶魔之女」服装的和谐（审查）版本。' },
      [`${BDX}|Alternate Costumes|Seir ~ B-Rank Idol`]: { name: '赛尔 · B级偶像：用和谐版', desc: '使用赛尔「B级偶像」服装的和谐（审查）版本。' },
      [`${BDX}|Alternate Costumes|Refithea ~ Pure White Blessing`]: { name: '芮彼泰雅 · 纯白祝福：用和谐版', desc: '使用芮彼泰雅「纯白祝福」服装的和谐（审查）版本。' },
      [`${BDX}|Battle|✿ Skip Last Night Retry Popup`]: { name: '✿ 跳过 Last Night 重试确认弹窗', desc: supporter('重打 Last Night 战斗时自动确认重试弹窗。') },
      [`${BDX}|General|Random Loading Screen`]: { name: '随机加载画面', desc: '加载画面只从 MOD 提供的加载图里随机挑。' },
      [`${BDX}|Glupy Diner|✿ Remove Diner NPC Chat Bubbles`]: { name: '✿ 去掉餐厅 NPC 对话气泡', desc: supporter('去掉格鲁皮餐厅里 NPC 头上的对话气泡。') },
      [`${BDX}|Glupy Diner|✿ Increase Diner Min/Max Zoom`]: { name: '✿ 扩大餐厅缩放范围', desc: supporter('餐厅里可以拉得更近或更远。') },
      [`${BDX}|Glupy Diner|✿ Force Diner Time of Day`]: { name: '✿ 固定餐厅时段', desc: supporter('餐厅的昼夜不再跟随现实时间，固定为所选时段。') },
      [`${BDX}|Graphics|Fullscreen Resolution`]: { name: '全屏画面比例', desc: '全屏时也强制使用指定的画面比例。' },
      [`${BDX}|Graphics|Disable characters L2D post-processing`]: { name: '关闭角色立绘后处理', desc: '去掉角色 L2D 立绘上的全部后处理效果。' },
      [`${BDX}|Graphics|Reduce characters sprites brightness`]: { name: '降低小人亮度', desc: '降低游戏世界里角色小人（Q 版形象）的亮度。' },
      [`${BDX}|Graphics|Character Viewer Dark Mode`]: { name: '立绘查看用深色背景', desc: '查看角色立绘时背景用深色而不是白色。' },
      [`${BDX}|Lobby|✿ Lobby Random Starting Animation`]: { name: '✿ 大厅随机起始动画', desc: supporter('进入大厅时从你设置的动画里随机挑一个。') },
      [`${BDX}|Lobby|✿ Enable Lobby Cutscene Editor`]: { name: '✿ 大厅动画编辑器', desc: supporter('在大厅里移动 / 旋转 / 缩放动画和装饰，入口是大厅左侧的眼睛图标。') },
      [`${BDX}|Minigames|Slap Slap Pop Center Tracks`]: { name: '节奏小游戏轨道居中', desc: '节奏小游戏 Slap Slap Pop 的音符轨道移到屏幕中间。' },
      [`${BDX}|Quality of Life - Battle|Show damage preview even if K.O`]: { name: '会击倒时也显示伤害预览', desc: '伤害足以击倒目标时照样显示具体数值，而不是只显示 [K.O]。' },
      [`${BDX}|Quality of Life - Fated Guests|Always Show Interaction Hints`]: { name: '总是显示互动提示', desc: '已经完成的 Fated Guest 也显示互动提示。' },
      [`${BDX}|Quality of Life - Fated Guests|Show Interaction Hints Immediately`]: { name: '立即显示互动提示', desc: '不等闲置延迟，马上显示互动提示。' },
      [`${BDX}|Quality of Life - Fated Guests|Reset Fated Guest Interactions`]: { name: '重置 Fated Guest 互动', desc: '重置全部 Fated Guest 互动，互动卡住时可以试试；重置后可能要换卡包或重启游戏。', action: true },
      [`${BDX}|Quality of Life - Gear|Show item rank as number on equipment icons`]: { name: '装备图标显示品阶数字', desc: '在背包等处的装备图标上显示品阶（I、II、III、IV）。' },
      [`${BDX}|Quality of Life - Gear|Hide main options on equipment icons`]: { name: '隐藏装备图标的主属性标记', desc: '隐藏装备图标底部表示两条主属性的灰色小图标。' },
      [`${BDX}|Quality of Life - Gear|Hide level on equipment icons`]: { name: '隐藏装备图标的强化等级', desc: '不显示 +1、+2 这类强化等级。' },
      [`${BDX}|Quality of Life - Gear|Show refinement score on equipment icons`]: { name: '装备图标显示精炼分', desc: '+9 装备的图标上显示精炼分。' },
      [`${BDX}|Quality of Life - Gear|Show refinement score on refining screen`]: { name: '精炼界面显示精炼分和升级概率', desc: '在精炼界面显示装备的精炼分和升级概率。' },
      [`${BDX}|Quality of Life - Gear|Add Quick Switch arrows for gear`]: { name: '强化界面加快速切换箭头', desc: '装备强化界面加左右箭头，快速切到上一件 / 下一件装备。' },
      [`${BDX}|Quality of Life - Gear|Equipement Popup - Bigger`]: { name: '放大装备详情弹窗', desc: '把装备详情弹窗放大。' },
      [`${BDX}|Quality of Life - Gear|Equipement Popup - Smaller Custom Mark Button`]: { name: '缩小装备弹窗的自定义标记按钮', desc: '把装备弹窗里选择自定义标记的按钮缩小并上移。' },
      [`${BDX}|Quality of Life - Gear|Show UR4 Filter Button`]: { name: '显示 UR4 快速筛选按钮', desc: '加一个只显示 UR4 装备的筛选按钮。' },
      [`${BDX}|Quality of Life - Gear|Auto Lock New Regular Gear`]: { name: '自动锁定新获得的普通装备', desc: '获得新装备时按所选品质自动上锁。', values: { No: '不锁' } },
      [`${BDX}|Quality of Life - Gear|Auto Lock New Exclusive Gear`]: {
        name: '自动锁定新获得的专武', desc: '获得新专武时按所选档次自动上锁（插件原说明误写成了 Fiend Hunter）。',
        values: { No: '不锁', FiveUR: '5 星 UR', FiveURSR: '5 星 UR / SR', FiveUR_FourUR: '5 星 UR + 4 星 UR', FiveURSR_FourUR: '5 星 UR / SR + 4 星 UR', FiveUR_FourUR_ThreeUR: '5 / 4 / 3 星 UR' },
      },
      [`${BDX}|Quality of Life - Gear|Auto Lock New Fiend Hunter Gear`]: { name: '自动锁定新获得的 Fiend Hunter 装备', desc: '获得 Fiend Hunter 装备时按所选品质自动上锁。', values: { No: '不锁' } },
      [`${BDX}|Quality of Life - Gear|Sort Fiend Hunter Gear After UR4`]: { name: 'Fiend Hunter 装备排在 UR4 之后', desc: '排序时把 Fiend Hunter 装备分别当作 UR3 / SR3（它们本来就是这个档次）。' },
      [`${BDX}|Quality of Life - General|Hide UI when idle`]: { name: '闲置时自动隐藏界面', desc: '一段时间不操作后自动隐藏界面。' },
      [`${BDX}|Quality of Life - General|Hide UI when idle delay`]: { name: '闲置多少秒后隐藏界面', desc: '不操作多少秒后隐藏界面。' },
      [`${BDX}|Quality of Life - General|Luvencia Bike Talent Engine Sound`]: { name: '卢班希亚摩托天赋引擎声', desc: '可以关掉卢班希亚摩托天赋的引擎声。' },
      [`${BDX}|Quality of Life - Lobby|Loop Maps`]: { name: '地图循环切换', desc: '浏览地图翻到头后自动绕回另一端，不用来回翻。' },
      [`${BDX}|Quality of Life - Lobby|Force BGM change when using controls`]: { name: '按切歌键时强制换曲', desc: '即使播放模式是单曲循环，按上一首 / 下一首也会切歌。' },
      [`${BDX}|Quality of Life - Lobby|Remove Animation Black Edges`]: { name: '去掉大厅动画左右黑边', desc: '去掉大厅动画左右两侧的细黑边。' },
      [`${BDX}|Quality of Life - Lobby|Add more voice lines options on click`]: { name: '点击角色时增加语音选项', desc: '点击角色或技能动画的循环段时，能播的语音更多。' },
      [`${BDX}|Quality of Life - Lobby|Voice Lines Subtitles`]: { name: '点击语音字幕', desc: '点击角色 / 动画时出现的语音字幕。', values: { 'Default behaviour': '默认', '(Subjectively) Better Subtitles': '改良字幕（作者主观）', 'No Subtitles': '不显示字幕' } },
      [`${BDX}|Quality of Life - Lobby|Loop Story Cutscene in Lobby`]: { name: '大厅剧情动画循环播放', desc: '和技能动画一样，固定模式下剧情动画播完后循环。' },
      [`${BDX}|Quality of Life - Lobby|Max Lobby Decorations`]: { name: '大厅角色 / 动画数量上限', desc: '大厅最多能摆多少个角色 / 动画（游戏默认 50）；200 需要赞助解锁。' },
      [`${BDX}|Quality of Life - Lobby|Lobby animation duration`]: { name: '大厅角色轮换间隔（秒）', desc: '每个角色停留多少秒后切到下一个（游戏默认 5 秒），不影响剧情和技能动画。' },
      [`${BDX}|xx EXPERIMENTAL xx|Disable Intro Video`]: { name: '禁用开场视频', desc: '游戏在登录画面卡住或崩溃时再开。' },

      // ---- 装备导出 / 特殊内容 ----
      'lynesth.bd2.gearexport|Tools|Export Gear': { name: '导出全部装备', desc: '把全部装备导出为 JSON，存到 BepInEx/plugins/BrownDustX/GearExport。', action: true },
      'lynesth.bd2.specialcontent|Special Content|Enable April Fools 2025': { name: '启用 2025 愚人节彩蛋', desc: '「Jayden 的荣耀永存！」彩蛋，换卡包后生效。' },
    },

    // 标题语音挑选：键名是角色英文名（中文名按 wiki 角色表；玛丽亚不在表里，取自 captures/db-characters 的 enName 对照）
    names: {
      Justia: '悠丝缇亚', Scheherazade: '莎赫拉查德', Rou: '鲁', Loen: '罗安', Luvencia: '卢班希亚', Nebris: '内布利斯', Seir: '赛尔',
      Diana: '黛安娜', Eclipse: '伊柯利普斯', Liatris: '莉亚特里斯', Rubia: '露比雅', Teresse: '泰瑞丝',
      Glacia: '克蕾西亚', Maria: '玛丽亚', Sylvia: '席比雅',
    },
  };
})(globalThis);
