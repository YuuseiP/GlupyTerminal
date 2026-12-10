# 更新记录 / Changelog

## 0.0.3 · 2026-12-10

修复：抽卡记录的间隔算上每日免费抽，选轴不再误报缺服装。Fixes: gacha history now counts daily free pulls in order; the team builder no longer reports false missing costumes.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.0.3 · 游戏内助手插件 `AccountSnapshot.dll` 0.0.3 · 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。升级：关掉终端和游戏，用新包覆盖文件夹，再运行一次 `install-plugin.cmd` 更新插件 / To upgrade: close the terminal and the game, overwrite the folder with the new package, then run `install-plugin.cmd` again.

- 抽卡记录：每个彩「隔了几抽」和「已抽」改成和游戏保底计数同一个口径——共用一个保底计数的卡池（含每日免费抽）每一抽按先后连起来数。以前每日免费抽在同一秒抽完所有卡池、记录里先后是乱的，往期卡池又只数本池的抽，间隔会差几抽到几十抽。现在按游戏的抽取顺序排（先服装后装备、各按卡池列表顺序）：助手 0.0.3 起同步时记下每批免费抽的先后；更早的记录可以运行一次 `node tools/gacha-reorder.mjs`，按一键日常日志补上。记录数出来的「已抽」和游戏计数对不上时，页面会提示可能漏了几抽没同步到。Gacha history: "pulls since the last rainbow" and the current count now match the game's pity counter — every pull in pools sharing a counter, daily free pulls included, is counted in order. Daily free pulls happen in one second across all pools and were recorded out of order, and past pools only counted their own pulls, so gaps could be off by a few to dozens of pulls. The game's draw order (costumes first, then equipment, each in pool-list order) is now used: plugin 0.0.3 records it when syncing, and `node tools/gacha-reorder.mjs` fixes older records from the daily-run log. The page warns when the count from the records differs from the game's counter (missed records).
- 配队 · 选轴：攻略用到 wiki 还没收录的新服装（排轴里只有服装代码）、或者账号里有和正式角色同名的剧情试用角色时，不再误判「缺服装」；按账号里实际的那套服装检查和配装，详情页注明这几套的 SP / CD 没法核对。Team builder: guides that use costumes not yet in the wiki data (code only), or accounts with story trial characters sharing a name with a real one, no longer show a false "missing costume"; the owned costume is used for checks and gear-up, with a note that its SP / CD could not be verified.

## 0.0.2 · 2026-12-09

界面整理、默认选项调整，日常更省心。UI tidy-up, new defaults and easier daily runs.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.0.2 · 游戏内助手插件 `AccountSnapshot.dll` 0.0.2 · 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。从 0.0.1 升级：关掉终端和游戏，用新包覆盖文件夹，再运行一次 `install-plugin.cmd` 更新插件 / To upgrade: close the terminal and the game, overwrite the folder with the new package, then run `install-plugin.cmd` again.

- 一键日常 · 镜中之战 / 黄金竞技场自动打：选「免费票全部打完」时，领完每日 / 每周任务、通行证、邮件后又有新到的免费票，会在邮件后面再补打一轮；镜中之战每场多倍消耗时，剩的票不够一场就降倍率再打一场，不再剩零头。Daily run · Mirror War / Golden Arena auto battle: with "use all free tickets", free tickets received later in the run (missions, pass, mail) are now spent in a follow-up round after mail; with Mirror War boost above 1×, leftover tickets that don't cover a full boosted match are spent on one match at a lower boost.
- 一键日常：执行顺序里没存过的新项，现在排在默认顺序里它前一项的后面，不再一律排到最后。Daily run: tasks added after you saved a custom order now slot in after their default predecessor instead of going to the end.
- 一键日常页：「待测试」「已实现」不再分栏，合成一张「日常项目」卡片；每张卡片点标题可以收起 / 展开（会记住）；「狩猎派遣收队」隐藏并默认关。Daily page: the "testing" / "done" tabs are merged into one task list; every card can be collapsed by clicking its title (remembered); "Hunt dispatch collection" is hidden and off by default.
- 所有页面的卡片和分段标题都能点标题收起 / 展开（会记住）。Every card and section heading on every page can be collapsed by clicking its title (remembered).
- 一键日常的默认开关和默认顺序换成作者自己在用的一套：快速咨询、活动关卡扫荡、救赎之塔扫荡改为默认开；默认关的只剩进入小屋、每日剧情、今日任务、黄金竞技场自动打（和隐藏的狩猎派遣收队）。「选项」的默认值也一样：镜中之战 / 黄金竞技场打到免费票用完、镜中之战每场 20 倍门票（超过游戏上限按上限）、渔笼自动卖鱼、活动代币全部换完、也玩活动小游戏（每个最多 300 次）。已经改过开关或选项的人不受影响。Daily run defaults now follow the author's own setup: quick counseling, event stage sweep and Tower of Redemption sweep are on by default; only My Room visit, daily story, today's quests and Golden Arena auto battle (plus the hidden hunt dispatch) are off. Options follow suit: Mirror War / Golden Arena use all free tickets, Mirror War 20× boost (capped at the game limit), auto-sell fish from traps, spend all event tokens, also play event minigames (up to 300 each). Switches and options you already changed are kept.
- 游戏内 F10「日常」页：项目也合成一组，和终端日常页同样分组、同样顺序（终端里手动排的顺序在 F10 也一样）。In-game F10 daily tab: tasks use the same grouping and order as the terminal's daily page, including your custom order.
- 设置页新增「启动」：打开终端时是否顺带通过官方启动器启动游戏，默认关（存在 `captures/app-prefs.json`）。Settings: new "Start" option to launch the game via the official launcher when the terminal opens; off by default.

## 0.0.1 · 2026-12-09

首个公开版。First public release.

**适配的游戏客户端 / Supported game client**：2026-12-03 的 PC 版客户端（`BrownDust II_Data\Managed\Assembly-CSharp.dll` SHA-256 `1F4C8DDE23CDB1F2492A47C16BF81D58E65DC8D485AA8123E579545D659BE361`）。其它客户端版本上插件会自动停用自身功能。The plugin disables itself on any other client build.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.0.1 · 游戏内助手插件 `AccountSnapshot.dll` 0.0.1（快照格式 schema 3，generator 1.3.5）· 需要 BepInEx 5.4.22 x64。

### 包含 / Includes

- 桌面终端：总览、日常、配队、养成、末日之书、装备分析、服装预设、珍藏集、抽卡记录、MOD 设置、设置；三套界面主题。
- 游戏内助手：F10 面板、F7 一键日常、F11 自动钓鱼、账号快照、执行终端同步来的配装 / 养成 / 末日之书计划、分解拦截、版本守卫。

### 公开前的整理 / Changes for the public release

- 新增 `install-plugin.cmd` / `tools/install-plugin.ps1`：自动找游戏目录（运行中的游戏、官方启动器注册表、默认安装位置）、检查或安装 BepInEx 5.4.22、打开必需的 `HideManagerGameObject`、复制插件（旧版先备份）、把快照目录指向终端；`-Check` 只检查不改动。Windows PowerShell 5.1 和 PowerShell 7 都能运行。
- 终端加载 WebView2 DLL 前先解除「来自互联网」标记，修复从网上下载的发布包解压后终端打不开（`0x80131515`）的问题。
- 终端在插件还没运行过时，也能从官方启动器注册表找到游戏目录（MOD 设置页可直接用）。
- 插件「游戏连接走本机代理」和「强制关闭垂直同步」两项默认改为关闭（已有配置文件里的值不变）。
- 换了新的程序图标（原创插画，不在 MIT 许可范围内，见 THIRD_PARTY_NOTICES）；文案中的游戏名统一写作 BD2；开发脚本去掉写死的本机路径。
- 新增中英文 README、给 AI agent 的安装手册 `AGENT_INSTALL.md`、`LICENSE`（MIT）、`THIRD_PARTY_NOTICES.md`、`DISCLAIMER.md`。

内部开发阶段（未公开）的版本号到终端 0.6.2、助手 0.6.12 为止，公开版从 0.0.1 重新计数。
Internal pre-release builds went up to terminal 0.6.2 / assistant 0.6.12; public versioning restarts at 0.0.1.
