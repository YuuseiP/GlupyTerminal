# 更新记录 / Changelog

## 0.4.0 · 2026-12-31

适配《棕色尘埃 2》PC 客户端 **2.42.10**，内含游戏内助手 **0.1.39**。更新时请先退出游戏，更新终端和插件后再进游戏，按 F10 检查连接。

- **装备分析 → 装备制作** 独立成页。可按清单制作，也可自选配方，设置目标数量、保留品质和批次。开启自动分解后，仅处理本次新制作且低于保留品质的装备。
- 基础材料和催化剂足够时，可通过游戏内炼金补齐中间材料（#10）。
- 修复部分奖励对象为空时日常领取中断的问题（#11），修正跑商循环砍价的商店可达性判断（#12）。
- 魂之盘大厅进度继续读取 PVE，PVP 进度单独存放，不计入 PVE。

本版已通过构建和自动检查，尚未在 2.42.10 游戏内实测。

Supports PC client **2.42.10** with assistant **0.1.39**. Close the game before updating and check F10 after restarting. Gear crafting now has a dedicated page under Gear Analysis with custom recipes, quality thresholds and quantity targets. This release also fixes alchemy, daily reward collection and trade shop selection (#10–#12). Soul Wager reads PVE progress separately from PVP. In-game verification on 2.42.10 is pending.

## 0.3.0 · 2026-12-23

跑商和跑图开放测试；游戏断线时所有自动流程当场停下，把窗口留给你按；珍藏集新增「补装备图鉴」（#6）。Trade and map runs open for testing; every automated routine stops at once when the game disconnects and leaves the window to you; new "fill gear collection" page (#6).

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.3.0 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.38（关掉游戏后终端会自动换上 / the terminal installs it once the game is closed）· 魂之盘决策程序、BepInEx 与 0.2.2 相同 / Soul Wager decision program and BepInEx unchanged from 0.2.2 · 适配的游戏客户端与 0.2.2 相同（2.41.13）/ same supported game client as 0.2.2 (2.41.13)。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 新功能（测试中）：跑商。终端「跑商」页有出售日历、今天卖什么、料理利润、食谱、今天收益；自动跑商能砍价买素材、吸收、料理、出售、偷窃。默认只开「出售」（只卖做好的料理）和「天赋熟练度满了自动升级」（花金币和天赋技能书），其余要自己打开；招募契约书永远不卖，不碰钻石和抽卡。New (in testing): trade runs. The 跑商 page shows the sell-day calendar, what to sell today, dish profits, recipes and today's income; automated runs can haggle and buy ingredients, absorb, cook, sell and steal. Only selling cooked dishes and upgrading talents with full proficiency (costs gold and talent books) are on by default. Recruitment contracts are never sold; diamonds and pulls are never touched.
- 新功能（测试中）：跑图。按本周没拿的宝箱和料理素材挑图，自己走过去开宝箱、捡采集点和场景物品、激活传送点，每天跑几张按你有的角色和剩余次数算。默认关。New (in testing): map runs. Picks maps by the chests and ingredients left this week, walks there, opens chests, gathers and activates waypoints; the number of maps per day follows your characters and remaining uses. Off by default.
- 改进：游戏断线、弹出「重新开始游戏」这类窗口时，一键日常、后台战斗、魂之盘、制作、升级、穿戴、钓鱼、跑商跑图全部当场停下，不替你按窗口、不重新登录、不自己接着跑。以前有的流程会干等到超时。Improved: when the game disconnects, all automated routines stop at once; the assistant does not press the window, log in again or resume by itself. Some routines used to wait until they timed out.
- 新功能：珍藏集 →「补装备图鉴」（#6）。列出图鉴里还缺、又能锻造的装备，算好材料和天赋神药，同步给 F10 助手做，集齐就停。New: Collection → 补装备图鉴 (#6) lists missing gear that can be crafted with the materials needed, and syncs it to the F10 assistant, which stops once collected.
- 改进：按清单制作前要在 F10 里再确认一次；一键日常途中弹出的「获得奖励」窗口亮 2 秒后自动关掉；黄金竞技场关着时排到日常清单最下面。Improved: crafting from a list asks for confirmation in F10; reward windows during the daily routine close after 2 seconds; the Golden Colosseum item sinks to the bottom of the daily list while it is off.
- 改进：终端窗口最小化时，也能及时把分解清单同步给游戏里的「每日分解」。分解前强化到几级只看金币和天赋神药两条线，不再看米饭；两条线能在设置页改。Improved: the dismantle list reaches the in-game daily dismantle in time even while the terminal is minimized. The pre-dismantle upgrade level now depends only on gold and talent potions (both limits are in Settings), no longer on rice.
- 修复：场上看不到随从时领派遣会弹「已完成派遣。, error:104308」；魂之盘和制作认不出游戏的提示窗；F10 日常页偶尔出现一行红色报错；部分获取途径显示成不相干的名字。Fixed: "已完成派遣。, error:104308" when followers were not on the field; Soul Wager and crafting did not notice the game's message windows; an occasional red error line on the F10 daily tab; some acquisition sources showed unrelated names.
- 改进：终端左上角的图标换成和程序图标同一张。Improved: the logo at the top left of the terminal now matches the program icon.
- 数据：服装表按 gamekee wiki 更新到 2026-12-22，加入三套圣诞服装，以后每 3 天自动更新；毕业面板同日更新。Data: costume table updated from the gamekee wiki (2026-12-22) with the three Christmas costumes and now refreshed every 3 days; graduation panels updated the same day.
- 已知情况：跑商、跑图、断线停下（日常、钓鱼、跑图）已在游戏里试过，但只在作者自己的账号上。补装备图鉴、随从派遣的修复、其余流程的断线停下还没在游戏里确认。Good to know: trade runs, map runs and stopping on disconnect (dailies, fishing, map runs) were verified in game, but only on the author's own account. Filling the gear collection, the follower dispatch fix and stopping on disconnect in the other routines are not yet confirmed in game.

## 0.2.2 · 2026-12-21

修复镜中之战用 F10 按攻略摆阵后点「保存」会断线（#8）。Fixed the disconnect when saving a Mirror War formation arranged by F10 (#8).

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.2.2 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.36（关掉游戏后终端会自动换上 / the terminal installs it once the game is closed）· 魂之盘决策程序、便携 Node.js、BepInEx 与 0.2.1 相同 / Soul Wager decision program, portable Node.js and BepInEx unchanged from 0.2.1 · 适配的游戏客户端与 0.2.0 相同（2.41.13）/ same supported game client as 0.2.0 (2.41.13)。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 修复：镜中之战「攻击阵形 / 防御阵形」里用 F10 按攻略摆好阵形后，点游戏的「保存」会被服务器拒绝（`RPE_REQUEST_MISSING_PARAM`）并断线。原因是助手改阵容时没有像游戏自己加人那样，为新上阵的角色补上保存时要带的装备信息；现在会补齐（先沿用存档里的那份，没有就按角色当前穿戴），并在摆阵前检查角色和服装是否存在，读不到就不摆并在 F10 里说明。保存时各角色的装备按当前穿戴记录，想用攻略配装请先在大厅「穿戴」一键穿好再摆阵保存。Fixed: after F10 arranged a Mirror War attack / defense formation from a guide, pressing the game's Save was rejected by the server (`RPE_REQUEST_MISSING_PARAM`) and disconnected. The assistant replaced the formation without adding the per-character equipment info the game adds when you place a character yourself; it now fills that in (reusing the saved entry, otherwise the character's current gear) and checks that each character and costume exists before arranging, explaining in F10 if not. Equipment is recorded as currently worn, so equip the guide's gear from the Wear tab first.
- 验证：已在游戏里实测进攻、防守两边摆阵后保存不再断线。Verified in game: saving after arranging attack and defense formations no longer disconnects.

## 0.2.1 · 2026-12-20

终端界面全面改版；魂之盘决策程序按第 4 季新规则修正并换上第 16～20 组新模型；修复魂之盘误报未开放与写文件偶发占用失败。Full UI redesign for the terminal; Soul Wager decision program updated for season 4 rules with new models for gates 16–20; fixed false Soul Wager unlock warnings and transient file-replace errors.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.2.1 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.35（关掉游戏后终端会自动换上 / the terminal installs it once the game is closed）· 魂之盘决策程序（`runtime\soul\soul-decide.exe`，按第 4 季规则修正并更新模型 / updated for season 4 rules and models）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.2.0 相同（2.41.13）/ same supported game client as 0.2.0 (2.41.13)。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 界面改版：桌面终端采用全新布局与默认深色界面，结构与主题变量分离；左侧导航重新分为「今天」「配队与养成」「分析」「系统」四组（魂之盘归入「配队与养成」）；顶部状态栏改为页名、四个固定状态格（本地服务 / 游戏 / F10 助手 / 快照）、临时提示、游戏按钮与工具五个固定区；各页按页头、子标签、核心结论数字条、双栏 / 单栏布局与底部折叠说明统一重排，选中与改动项改用中性底色；后端与前端加入文件变动监听（`/api/files`），支持无打断局部刷新。UI redesign: new layout and default dark theme with structure separated from theme variables; left navigation regrouped into Today, Teams & Growth, Analysis and System (Soul Wager moved under Teams & Growth); top bar reorganized into 5 fixed areas (page breadcrumb, 4 fixed status slots for Server / Game / F10 Assistant / Snapshot, notices, game button, tools); all pages unified with page header, subtabs, summary figure strip, two-column / single-column layout and collapsible footer notes, with neutral selection highlights; added `/api/files` polling for non-disruptive partial page refreshes.
- 魂之盘第 4 季：决策程序按新客户端规则修正——星形、菱形、三角插槽技能只算发动者自己的插槽，效果嵌套不再崩溃；第 16～20 组换上按第 4 季规则新练的模型，模拟器里每组 60 局，第 18 组通关 37 局、第 19 组 53 局、第 20 组 55 局，第 16、17 组未测；「魂之盘」页「赛季」一行的关卡组号改按当前赛季显示（第 4 季显示 16～20，不再写死 11～15）。Soul Wager season 4: decision program updated for the new client rules — star, diamond and triangle slot skills now count only the caster's own slots, and nested effects no longer crash; groups 16–20 switched to models trained under season 4 rules (in 60 simulated runs per group: 37 clears on group 18, 53 on group 19, 55 on group 20; groups 16 and 17 not tested); the Season row on the Soul Wager page now shows the current season's group numbers (16–20 for season 4 instead of hardcoded 11–15).
- 修复：魂之盘自动打不再在未登录（停在标题画面）或人已经在魂之盘所在卡带里时误报「这个账号还没开放魂之盘」。Fixed: Soul Wager auto play no longer falsely reports "这个账号还没开放魂之盘" while not logged in on the title screen or already inside the Soul Wager pack.
- 修复：终端与游戏内插件写快照、状态或配置文件时遇到另一方短暂占用报「无法删除要被替换的文件」的问题，现在会自动重试（最多 10 次、间隔 40 ms，重试仍失败才记录日志并报错）。Fixed: transient "unable to remove the file to be replaced" errors when the terminal and in-game plugin write snapshots, state or config files concurrently now retry automatically (up to 10 attempts, 40 ms apart, logging on final failure).
- 改进与数据：界面与提示中的「天赋药」统一改为「天赋神药」以对齐游戏内名称；毕业面板数据按 gamekee wiki 更新至 2026-12-19。Improved & data: renamed "天赋药" to "天赋神药" in UI and plugin text to match the in-game name; graduation panels updated from the gamekee wiki (2026-12-19).
- 已知情况：魂之盘第 4 季自动打、魂之盘误报修复、写文件重试只过了离线测试；遇到问题请附上 `BepInEx\LogOutput.log` 和终端文件夹 `captures\account` 下的日志。Good to know: Soul Wager season 4 auto play, the unlock-check fix and file-replace retries have only passed offline tests; if something goes wrong, please attach `BepInEx\LogOutput.log` and the logs under `captures\account` in your terminal folder.

## 0.2.0 · 2026-12-18

适配更新后的游戏客户端 2.41.13；一键日常跑完有通知、有今日报表，能周常制作装备、按锻造清单制作；日常开关终端和 F10 两边同步。Support for the updated game client 2.41.13; one-click dailies now notify when done and keep a daily report, can craft the weekly gear and craft from the forge list; daily switches stay in sync between the terminal and F10.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.2.0 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.19（关掉游戏后终端会自动换上 / the terminal installs it once the game is closed）· 魂之盘决策程序（`runtime\soul\soul-decide.exe`，没有变化 / unchanged）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

**适配的游戏客户端 / Supported game client**：PC 版 2.41.13（`BrownDust II_Data\Managed\Assembly-CSharp.dll` SHA-256 `A7041E00131CBB213EAD8193D9FDDFF15A5B79E7B2BCCB4C16588FC9E481C9BA`）。不再支持 0.1.10 及以前适配的旧客户端 2.41.12：游戏还没更新的，请先用官方启动器更新 / The old client 2.41.12 supported up to 0.1.10 is no longer supported: if your game has not been updated yet, update it with the official launcher first.

- 适配：游戏更新后被自动停用的功能（F7 快照、F10 助手、F11 自动钓鱼、一键日常、魂之盘自动打）在 2.41.13 上恢复。Supported: the features that switched themselves off after the game update (F7 snapshots, the F10 assistant, F11 auto fishing, one-click dailies, Soul Wager auto play) work again on 2.41.13.
- 新功能：一键日常整轮跑完，终端托盘弹气泡，写明完成几项、失败几项和失败的是哪几项；单独执行某一项只在失败时弹。New: when a one-click daily run ends, the terminal shows a tray balloon with how many items finished, how many failed and which; running a single item only pops up on failure.
- 新功能：「日常」页加「今日报表」，每项的结果、失败原因、耗时和当时的日志，保留最近 7 天。New: a "today's report" card on the daily page with each item's result, failure reason, time taken and log lines, kept for 7 days.
- 新功能：一键日常进行中游戏被关掉或崩溃，下次启动会在 F10 和终端提示「上次停在第 N 项」；某一项超过上限时间会在日志、F10 和托盘报警（不会停下）。New: if the game closes or crashes mid-run, next start shows "last run stopped at item N" in F10 and the terminal; an item that runs too long raises an alert in the log, F10 and the tray (it is not stopped).
- 新功能：「周常制作装备」：本周任务要求制作装备时，调游戏制作界面自己的「制作」按钮做一件材料最少的装备，本周做过就跳过。只花材料和制作要的天赋药，不花钻石和付费货币。**默认关**，在日常页打开。New: "weekly gear craft": when this week's missions ask for crafting, it crafts the cheapest piece with the game's own craft button and skips once done this week. It only spends materials and the talent potions crafting needs, never diamonds or paid currency. **Off by default**; switch it on on the daily page.
- 新功能：「末日之书 → 锻造清单」可以「同步给 F10 助手制作」，在 F10「养成」页点开始就照清单逐个制作，材料不够会停下并写明缺什么。New: the forge list under the Doom Book page can be synced to the F10 assistant, and "按锻造清单制作" on the F10 growth page crafts it item by item, stopping and saying what is missing when materials run out.
- 改进：日常开关终端和 F10 两边同步。以前在 F10 里拨的开关只管这一次游戏，终端上看不到；现在两边改的都写进同一份计划，另一边几秒内跟着变。Improved: daily switches are shared between the terminal and F10. A switch flipped in F10 used to apply to that game session only and was not shown in the terminal; both now write the same plan and the other side follows within seconds.
- 已知情况：通知、今日报表、中断提示、周常制作和锻造清单制作只过了离线测试，还没在真游戏里跑过；客户端 2.41.13 上已实机确认插件加载、F10 和快照正常。Good to know: notifications, the daily report, the interruption notice, weekly crafting and forge-list crafting have only passed offline tests; on client 2.41.13 the plugin loading, F10 and snapshots have been checked in the live game.

## 0.1.10 · 2026-12-18

公会战里的兰斯洛特也按攻略出手。Lancelot in guild raids now follows the guide too.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.10 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.16（关掉游戏后终端会自动换上 / the terminal installs it once the game is closed）· 魂之盘决策程序（`runtime\soul\soul-decide.exe`，没有变化 / unchanged）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.1.8 相同（2.41.12）/ same supported game client as 0.1.8 (2.41.12)。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 新功能：读出公会战攻略里每回合的「兰斯洛特行动」（新旧两种排轴写法都认）。配队页的排轴表多一列「兰斯洛特」，F10 逐回合提示写上「本回合兰斯洛特用「技能」」。New: the "Lancelot action" of each round in guild raid guides is read (both guide formats). The timeline on the team page gets a Lancelot column and the F10 round hints name the skill.
- 新功能：公会战首领战里，F10「战斗」页的「按攻略调整本回合」会照游戏自己的做法启用兰斯洛特、选上攻略要的技能，已启用的就换技能；不发包，点游戏「开始」才算数。能量槽没满、本场已经用过、技能在冷却或游戏里没有这个技能时不操作，并写明原因。New: in guild raid boss battles, "按攻略调整本回合" on the F10 battle page switches Lancelot on and picks the guide's skill the way the game itself does (or changes the skill if already on); nothing is sent until you press the game's start button. If the gauge is not full, it was already used, the skill is on cooldown or missing, it does nothing and says why.
- 公会战首领战里，F10「战斗」页最上面一直显示兰斯洛特的状态（能量、能否启用、剩余回合、预约的技能、本场是否已用），下面写明攻略这一回合的安排：用某技能、待命、没安排，或者这条攻略没写兰斯洛特。In guild raid boss battles, the top of the F10 battle page always shows Lancelot's state (gauge, whether it can be switched on, turns left, reserved skill, already used) and what the guide wants this round.
- 0.1.10 以前同步的配装计划里没有兰斯洛特的数据，F10 会用红字提醒到配队页重新点「按此轴配装」。Plans synced before 0.1.10 have no Lancelot data; F10 shows a red reminder to sync the axis again on the team page.
- 战术教材第十一赛季攻略里和爆发写在同一行的「注意××击退」这类提醒，现在也会出现在 F10 那一回合的提示里。Notes like "watch out for the knockback" written next to a burst in the season 11 tactical guide now show up in the F10 round hint.
- 已知情况：兰斯洛特的自动出手只过了离线测试，还没在真游戏里点过；游戏当前版本里兰斯洛特的等级都是 1，攻略写的 Lv5 是旧赛季的。公会战编队的一键放入已在真游戏里放入 7 人成功。Good to know: Lancelot auto play has only passed offline tests so far; in the current game Lancelot is level 1, the Lv5 in guides is from older seasons. The guild raid lineup fill has worked in the live game (7 characters placed).
## 0.1.9 · 2026-12-17

公会战编队可以按计划一键放入角色；后台脚本出错时弹出完整报错。Guild raid lineups can be filled from the plan in one click; background script errors now show the full output.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.9 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.14（关掉游戏后终端会自动换上 / the terminal installs it once the game is closed）· 魂之盘决策程序（`runtime\soul\soul-decide.exe`，没有变化 / unchanged）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.1.8 相同（2.41.12）/ same supported game client as 0.1.8 (2.41.12)。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 新功能：公会战「角色编队」也能用 F10「编队」页的「按计划放入角色」。照游戏自己的规则放：一支队最多 7 人、支援最多 2 个、同一角色只上一个、本期首领禁用且没有可换服装的跳过；放不进的写明原因。只放人不保存，检查后点游戏右下角「确认」；站位是游戏挑的第一个空格，需要自己拖。计划里有多支队时可以切换用哪一队。New: the "按计划放入角色" button on the F10 "编队" page now works in the guild raid lineup screen too. It follows the game's own rules (one team of up to 7, at most 2 supporters, no duplicate characters, characters banned for this boss without another outfit are skipped) and explains anything it could not place. Nothing is saved until you press the game's "确认"; positions are the first free slots the game picks, so drag them where you want. If the plan has several teams, you can choose which one to use.
- 修复：立绘刷新连 BD2DB 超时时，终端只显示「立绘刷新出错：Node.js v26.15.0」。原因是脚本没处理超时就崩溃了，终端又只取了输出的最后一行（Node 的版本号）。现在超时会重试一次，直连不通就和攻略库同步一样改走终端中转（跟随系统代理），报错写明连不上哪个网站、为什么。Fixed: when the artwork refresh timed out reaching BD2DB, the terminal only showed "立绘刷新出错：Node.js v26.15.0": the script crashed on the timeout and the terminal kept only the last line of output (Node's version). Timeouts are now retried once, a failed direct connection falls back to the terminal relay (which follows the system proxy) like the guide sync, and the error names the site and the reason.
- 改进：攻略库同步、立绘刷新失败时自动弹出报错窗口，写出原因、退出码、输出末尾和完整日志的位置；状态栏的失败提示点开也能看。错误提示永远不会只剩一个 Node 版本号。Improved: when the guide sync or artwork refresh fails, a popup shows the reason, exit code, the end of the output and where the full log is; the failure badge in the status bar opens it too. An error message is never just a Node version any more.
- 已知情况：公会战编队只过了离线测试，还没在真游戏里放过。Good to know: the guild raid lineup has only passed offline tests and has not been tried in the live game yet.
## 0.1.8 · 2026-12-17

适配更新后的游戏客户端 2.41.12。Support for the updated game client 2.41.12.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.8 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.13（关掉游戏后终端会自动换上 / the terminal installs it once the game is closed）· 魂之盘决策程序（`runtime\soul\soul-decide.exe`，没有变化 / unchanged）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

**适配的游戏客户端 / Supported game client**：PC 版 2.41.12（`BrownDust II_Data\Managed\Assembly-CSharp.dll` SHA-256 `B709BFE595BAA1423DDF15E06B93100744E10CCF901E77BF01E34CE6307B7837`）。不再支持 0.1.7 及以前适配的旧客户端 2.40.16：游戏还没更新的，请先用官方启动器更新 / The old client 2.40.16 supported up to 0.1.7 is no longer supported: if your game has not been updated yet, update it with the official launcher first.

- 适配：游戏更新后被自动停用的功能（F7 快照、F10 助手、F11 自动钓鱼、一键日常、魂之盘自动打）在 2.41.12 上恢复。Supported: the features that switched themselves off after the game update (F7 snapshots, the F10 assistant, F11 auto fishing, one-click dailies and Soul Wager auto play) work again on 2.41.12.
- 适配：游戏改了活动商店的查询方式，一键日常里「活动商店」的领取和预留数量按新方式重写。Changed: the game looks up event shops differently now, so the event shop part of the one-click dailies (free claims and the amounts kept in reserve) was rewritten to match.
- 修复：按天开放的活动任务（比如活动开始后每天解锁一页的那种），一键日常会去领还没解锁的页，服务器拒绝，游戏弹「尚未开放的任务。error:112006」。现在照游戏界面的规则，只领已经解锁、而且有可领奖励的页，跳过的页在日志里写明原因。Fixed: for event missions that unlock one page per day, the one-click dailies tried to claim pages that were still locked; the server refused and the game showed "尚未开放的任务。error:112006". Now only unlocked pages with something to claim are claimed, as in the game's own screen, and the skipped pages are noted in the log.
- 「领取活动兑换奖励」跳过某个活动时，写出活动名和结束时间（如「活动 25（幸运抽抽乐永远的吉祥物尤里至臻皮肤，到 月-日 时:分）是幸运抽奖，不自动兑」），不再只有编号。When the event exchange step skips an event, it now names the event and its end time instead of showing only the number.
- 已知情况：2.41.12 把魂之盘第 4 季换成了全新的第 16～20 大关，还改了一条战斗规则（星形、菱形、三角插槽类的效果只作用于发动者自己的插槽）。自动打在真游戏里的战斗按新规则，但出手前的预演仍按旧规则算，个别局面会判断偏差。模拟评测：第 16、17 大关各 200 局全部通关，第 18～20 大关还在测；按新规则修正的决策程序会在之后的版本发布。Good to know: 2.41.12 replaces Soul Wager season 4 with the new gates 16–20 and changes one battle rule (star, diamond and triangle slot effects now only reach the caster's own slots). Real battles follow the new rule, but auto play still previews moves with the old one, so a few decisions may be off. In simulation, gates 16 and 17 were cleared in all 200 runs each; gates 18–20 are still being tested. A decision program updated for the new rule will come in a later release.

## 0.1.7 · 2026-12-16

魂之盘自动打可以指定打哪个大关，也可以从头重打一遍。Soul Wager auto play can now play one chosen gate, or replay the whole season from gate 1.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.7 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.11（关掉游戏后终端会自动换上 / the terminal installs it once the game is closed）· 魂之盘决策程序（`runtime\soul\soul-decide.exe`，没有变化 / unchanged）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 新功能：指定大关。在终端「魂之盘」页或游戏里 F10「日常」页选一个大关，只打它，通关一次就停；已经通关的也能选，还没解锁的不能选。New: play one gate. Pick a gate on the terminal's Soul Wager page or in game under F10 → "日常"; only that gate is played and it stops after one clear. Gates you have already cleared can be picked, locked ones cannot.
- 新功能：从头重打。从第 1 大关起，每个大关再通关一次，不管以前通没通关，全部打完就停。进度会存下来：停止、关游戏、掉线后能接着打，也能重新从第 1 大关开始；换季后旧进度作废。New: replay from the start. Every gate is cleared once more from gate 1 on, whether or not you had cleared it before, then it stops. Progress is saved, so after stopping, closing the game or losing the connection you can carry on or start again from gate 1; a new season discards the old progress.
- 手里有一局停在别的大关时，不会擅自放弃：先停下来，问你先打完它还是放弃它，也可以先不打。If a run is still open in a different gate, it is not given up silently: auto play stops and asks whether to finish it, give it up, or do nothing for now.
- 改进：每个大关的结果分清「这次通关」「这次重新通关」和「以前通关过」；换季后还没进大厅时，不再显示上一季的通关情况。Improved: results now tell "cleared this time", "cleared again this time" and "cleared before" apart, and last season's clears are no longer shown after the season changes.
- 说明：通关奖励每个大关只在首次通关时发一次，重打没有。重打算不算进每周任务、没打完会不会影响原来的通关标记，还没在真游戏里确认。「指定大关」已在真游戏里重新通关过一次第 5 大关，「从头重打」还只过了离线测试。Note: the clear reward is given only once per gate, so replays earn none. Whether replays count towards the weekly missions, and whether an unfinished replay affects the existing clear mark, has not been confirmed in the live game. Playing one gate has been tested live (stage 5 cleared again once); the full replay has only passed offline tests.

## 0.1.6 · 2026-12-16

魂之盘第 5 大关通关更稳；毕业面板总是更新到最新的一份。Soul Wager stage 5 clears more reliably; graduation panels always update to the latest data.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.6 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.10（没有变化 / unchanged）· 魂之盘决策程序（`runtime\soul\soul-decide.exe`）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 改进：魂之盘第 5 大关打得更稳：每一步多估一倍的战斗再决定。按「五星服装全 +0、三四星全满」在本地模拟器里用同一批种子各打 400 局，一局通关的比例从 50.2% 提高到 60%，算上重开，通关一次的预计总时间约少 17%。每一步多想约半秒。这是模拟成绩，还没在真游戏的新赛季里打过，你的服装破度不同，实际会更高或更低。其他大关不变。Improved: Soul Wager stage 5 is more reliable: each decision now simulates twice as many battles. Over the same 400 simulated runs (5-star costumes at +0, 3- and 4-star maxed), the clear rate per run rose from 50.2% to 60%, and the estimated total time per clear, retries included, dropped by about 17%. Each decision takes about half a second longer. These are simulator results, not yet confirmed in the live new season, and yours will vary with your costumes. Other stages are unchanged.
- 修复：自动更新毕业面板时，可能拿到网站几周前的旧缓存，缺少最近的改动。现在总是取最新的一份。Fixed: the automatic graduation panel update could receive a cached copy several weeks old that lacked recent changes; it now always fetches the latest data.
- 数据：毕业面板按 gamekee wiki 重新抓取（2026-12-16），「神圣悠丝缇亚」的毕业和顶配面板换成了圣诞服装的配法。Data: graduation panels re-fetched from the gamekee wiki (2026-12-16); 神圣悠丝缇亚 now uses the build for her Christmas costume.

## 0.1.5 · 2026-12-16

魂之盘自动打换上为新赛季练的打法；修复部分网络下攻略库一直同步不了。Soul Wager auto play gets a strategy trained for the new season; fixed guide sync never succeeding on some networks.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.5 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.10（没有变化 / unchanged）· 魂之盘决策程序（`runtime\soul\soul-decide.exe`，新打法 / new strategy）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 改进：魂之盘自动打针对新赛季的 5 个大关重新练过。每一步多试打几场再决定，也会主动卖掉旧角色换更合适的。按「五星服装全 +0、三四星全满」在本地模拟器里各打 200 局，一局通关的比例从 100%、98%、62%、85%、6% 提高到 100%、100%、96.5%、100%、48%。这是模拟成绩，你的服装破度不同，实际会更高或更低；第 5 大关平均仍要重开一两次。Improved: Soul Wager auto play was retrained for the 5 gates of the new season. It simulates more battles before each decision and sells older characters for better ones when that pays off. With all 5★ costumes at +0 and all 3★ / 4★ maxed, 200 simulated runs per gate now clear gates 1–5 100%, 100%, 96.5%, 100% and 48% of the time, up from 100%, 98%, 62%, 85% and 6%. These are simulated numbers; your own costume levels will make the real rate higher or lower, and gate 5 still needs a restart or two on average.
- 修复：有些网络下攻略库一直同步不了，显示 `ConnectTimeoutError … www.gamekee.com:443`，浏览器却能打开 gamekee（[#5](https://github.com/YuuseiP/GlupyTerminal/issues/5)）。同步脚本直接连不上时，现在改由终端通过 Windows 自己的网络连接（包括系统代理）去取；两条路都不通时会写明各自的原因。Fixed: on some networks guide sync never succeeded and showed `ConnectTimeoutError … www.gamekee.com:443` although the browser could open gamekee ([#5](https://github.com/YuuseiP/GlupyTerminal/issues/5)). When the sync script cannot connect directly, the terminal now fetches the data through Windows' own networking, including the system proxy; if both ways fail, the reason for each is shown.
- 改进：「问题反馈」打包的环境信息里加上有没有开系统代理，方便查联网问题；代理地址不是本机时不写出来。Improved: the environment info in feedback packages now says whether a system proxy is on, which helps with network problems; a proxy address that is not on your own PC is not included.

## 0.1.4 · 2026-12-16

新功能：魂之盘自动打，点一下就按顺序打当前赛季还没通关的大关；终端新增「魂之盘」页。New: Soul Wager (魂之盘) auto play clears the current season's remaining gates in order with one click, plus a new Soul Wager page in the terminal.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.4 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.10 · 魂之盘决策程序（`runtime\soul\soul-decide.exe`，新增 / new）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 魂之盘自动打：在终端「魂之盘」页或游戏里 F10「日常」页点「开始自动打」，助手自己去魂之盘大厅，按顺序打当前赛季还没通关的大关，买卖、强化、摆放、开战都自动；命用完或追不上就放弃这一局重开，直到全部通关或到了你设的局数上限。默认关着，随时能停；出现意外（服务器拒绝、金币对不上、没见过的弹窗、有人手动点过）就停下并写明原因。战斗由游戏真实打完，只花这一局里发的魂之盘金币，不动账号里的货币、体力和装备。你手动打到一半的局不会擅自放弃，会先问你。终端要开着（可以缩在托盘里）。用法见 README「魂之盘自动打」。Soul Wager auto play: press "开始自动打" on the terminal's Soul Wager page or in game under F10 → "日常". The assistant goes to the Soul Wager lobby and plays the current season's uncleared gates in order, including shopping, upgrades, placement and starting battles; a run that is out of lives or can no longer catch up is given up and restarted, until every gate is cleared or your run limit is reached. It is off by default and can be stopped at any time; anything unexpected (a refused request, gold that doesn't add up, an unknown popup, someone clicking by hand) makes it stop and tell you why. Battles are really played by the game, and only the gold handed out within the run is spent; your account's currencies, stamina and gear are not touched. A run you started by hand is never given up without asking you first. The terminal has to be open (in the tray is fine). See "Soul Wager auto play" in the README.
- 终端新增「魂之盘」页：自动打的开始 / 停止、现在打到哪、每个大关的结果；每一场的胜负、时长、双方剩余血量，每一局打到第几关，商店出货和打折统计，你自己打的也会记。页面上的通关率是在模拟器里打出来的，你的服装破度不同，实际会更高或更低。New Soul Wager page in the terminal: start / stop auto play, where it is now and the result of every gate; result, duration and remaining HP of every battle, how far each run got, and shop and discount statistics, including the battles you play yourself. The clear rates on the page come from a simulator; with your own costume upgrade levels the real rate will be higher or lower.
- 修复：打开「抽卡记录」页时，终端有时整页卡死。Fixed: opening the pull history page could freeze the whole terminal window.
- 修复：开着助手停在标题画面不登录，过一会儿游戏会弹「Data not found exception」错误窗。招募记录同步和好感扫描现在等登录完成后才开始。Fixed: staying on the title screen without logging in made the game show a "Data not found exception" error popup after a while. Pull history sync and the affinity scan now wait until you are logged in.

## 0.1.3 · 2026-12-15

修复：终端放在带中文或空格的文件夹里时，攻略库同步失败。Fixed: guide sync failed when the terminal was in a folder with Chinese characters or spaces in its path.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.3 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.2（没有变化 / unchanged）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 修复：终端放在带中文或空格的文件夹里（包括中文用户名的桌面）时，攻略库同步会失败，只显示「攻略库同步出错：Node.js v26.15.0」。同步脚本现在能认对这类路径，不用再把终端挪到纯英文文件夹。Fixed: Guide sync failed when the terminal was in a folder whose path contains Chinese characters or spaces (including the desktop of a Chinese user name), showing only "攻略库同步出错：Node.js v26.15.0". The sync scripts now resolve such paths correctly, so there is no need to move the terminal to an English-only folder.
- 改进：攻略库同步、立绘刷新出错时，状态栏显示真正的原因（例如连不上网站），不再只显示 Node.js 的版本号。Improved: When guide sync or the art refresh fails, the status bar shows the actual reason (e.g. the site cannot be reached) instead of just the Node.js version.

## 0.1.2 · 2026-12-15

修复：点「在游戏中打开」，游戏里现在会正常弹出这件装备的详情。Fixed: "在游戏中打开" (open in game) now actually opens the item's details in the game.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.2 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.2 · 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 修复：终端里点装备的「在游戏中打开」，游戏里没有显示这件装备（[#4](https://github.com/YuuseiP/GlupyTerminal/issues/4)）。原因是助手插件查找游戏弹窗方法的写法有误，这个按钮此前的版本都不能用；现在弹出与游戏角色界面里点开已穿戴装备相同的详情。Fixed: "在游戏中打开" on an item in the terminal did not show the item in the game ([#4](https://github.com/YuuseiP/GlupyTerminal/issues/4)). The plugin looked up the game's popup method incorrectly, so the button did not work in any earlier version; it now opens the same details popup as clicking an equipped item on the game's character screen.

## 0.1.1 · 2026-12-14

解压、双击就能用：终端启动时检查游戏里有没有 BepInEx 和助手插件，缺什么装什么，旧插件自动换新；「服装」页找回练度 / 减费 / 潜能和抽取规划。Extract and double-click: at startup the terminal checks the game for BepInEx and the assistant plugin, installs whatever is missing, and replaces an outdated plugin; the Costumes page brings back upgrade levels, cost cuts, potential and the pull plan.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.1 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.1（功能同 0.1.0，dll 的文件版本里写上了助手版本 / same features as 0.1.0, the assistant version is now stored in the dll's file version）· 便携 Node.js（`runtime\node\node.exe`）· BepInEx 5.4.22 x64 官方原版（`runtime\bepinex\`，新增 / new）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 自动安装游戏内助手：终端每次启动都检查游戏目录（官方启动器的注册表、正在运行的游戏、默认安装位置）。没装 BepInEx 就用发布包自带的 BepInEx 5.4.22 装上（官方原版 zip，先核对 SHA-256，不用联网），没装助手插件就复制进去，并打开 `BepInEx.cfg` 的 `HideManagerGameObject`、把快照目录指向本终端（快照目录归正在运行的终端：原来指向的终端没在运行就改过来，之后每分钟再核对一次；游戏开着时改的要重启游戏才生效，状态栏会提示）。游戏开着就等关掉再装。普通玩家解压、双击终端就行，不用再运行 `install-plugin.cmd`。「设置 → 自动更新」里可以关掉「自动安装游戏内助手」：关掉后缺了也不装，只在状态栏提示。装好、等待或失败的原因显示在状态栏和设置页。Automatic install of the in-game assistant: every time it starts, the terminal checks the game folder (official launcher registry, running game, default install locations). If BepInEx is missing it installs the BepInEx 5.4.22 shipped in the package (the official zip, SHA-256 verified, no download needed); if the plugin is missing it copies it in; it also turns on `HideManagerGameObject` in `BepInEx.cfg` and points the snapshot folder at this terminal (the snapshot folder belongs to the terminal that is running: if it points at a terminal that isn't running, it is switched over, and this is re-checked every minute; a switch made while the game is running takes effect after restarting the game, which the status bar tells you). If the game is running it waits until the game closes. Players just extract and double-click the terminal; `install-plugin.cmd` is no longer needed. Settings → 自动更新 has a switch "自动安装游戏内助手": when off, nothing is installed and the status bar only shows a hint. The result (installed, waiting, or why it failed) is shown in the status bar and on the settings page.
- 插件自动换新：终端每次启动都会比较游戏里的插件和终端带的插件：游戏里的旧就换掉（游戏开着就等关掉再换，旧插件备份到 `captures\backup\`），游戏里的更新则不动。只在「设置 → 自动更新」为「自动」时生效。Automatic plugin refresh: the terminal compares the in-game plugin with the one it ships every time it starts: an older one is replaced (after the game closes if it is running; the old one is backed up to `captures\backup\`), a newer one is left alone. Only active when Settings → 自动更新 is set to automatic.
- `install-plugin.cmd` 变成可选：留给关了自动安装、或想手动装的人；没装 BepInEx 时也直接用包里自带的那份。`install-plugin.cmd` is now optional, for people who turned automatic install off or prefer doing it by hand; it also uses the bundled BepInEx when BepInEx is missing.
- 终端「服装」页（原「服装预设」）分成三个子标签。**练度与减费**：每套服装 +0…+5 和满破满潜的 SP / CD，标出减费 / 减 CD 的等级、游戏里现在的等级、wiki 投入建议的保底 / 毕业等级，列出下一个减费档还要几件、潜能点了几个节点、潜能里的减费 / 减 CD 节点点没点，可按「没毕业 / 还有减费档 / 潜能减费没点」筛选，也可以按「离毕业最近 / 离减费最近 / 离推荐最近」排序，并可按 wiki 的综合 / 推图 / BOSS / 末日 / PVP T 表分组、组内照样排序；「潜」列和 +0…+5 分开显示。**抽取规划**：按 wiki 抽取标签和梯度列出必抽 / 建议抽 / 可抽 / 免费送的还差几件，可切保底线 / 毕业线。**C 设定**：原来的服装预设。SP / CD、梯度和投入建议都来自 wiki，等级和潜能来自游戏快照。总览「资源与抽取」卡片加了去抽取规划的入口。The terminal's Costumes page (formerly Costume presets) now has three tabs. **Upgrade levels**: each costume's SP / CD at +0…+5 and at full limit break with full potential, marking the cost-cut and cooldown-cut levels, your current level in game and the wiki's recommended minimum / graduation level, plus how many copies the next cost cut needs, how many potential nodes are unlocked and whether the potential's SP / cooldown nodes are taken; filter by not graduated / cost cuts left / potential cuts not taken, or sort by closest to graduation / to the next cost cut / to the recommended level, optionally grouped by the wiki's overall / story / boss / Doom / PvP tier list; the potential column is set apart from +0…+5. **Pull plan**: how many copies of must-pull / recommended / optional / free costumes are still missing, ordered by the wiki's pull tags and tiers, against the minimum or the graduation line. **C settings**: the former costume presets. SP / CD, tiers and investment advice come from the wiki; levels and potential come from the game snapshot. The overview's resources card links to the pull plan.
- 修复：新装好的终端在第一份账号快照出来后，页面仍停在「还没有账号快照」，要按 F5 才显示；现在几秒内自动载入。Fixed: on a fresh install the page kept saying there was no account snapshot after the first one arrived, until you pressed F5; it now loads within seconds.
- 修复：服装页、装备分析页的搜索框用中文输入法打字时，拼音还没选字就开始搜，页面一重画就把候选框打断；现在等选完字再搜。Fixed: the search boxes on the Costumes and Gear pages searched while a Chinese IME was still composing, and the redraw closed the candidate window; they now wait until the text is committed.
- 数据：面板数据按 gamekee wiki 重新抓取（2026-12-14）。Data: panel data re-fetched from the gamekee wiki (2026-12-14).

## 0.1.0 · 2026-12-14

第一个 0.1 版本：0.0.6 起不再需要自己装 Node.js，并在全新的 Windows 沙盒里从零装机实测通过（含游戏内插件）。功能与 0.0.6 相同。First 0.1 release: no Node.js install needed since 0.0.6, and the whole install was verified from scratch in a fresh Windows Sandbox, in-game plugin included. Features are the same as 0.0.6.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.1.0 · 游戏内助手插件 `AccountSnapshot.dll` 0.1.0（功能同 0.0.6，只改了版本号 / same features as 0.0.6, version bump only）· 便携 Node.js（`runtime\node\node.exe`）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 及以上会自动更新 / 0.0.5 and newer update themselves.

- 装机实测：在 Windows 沙盒（每次全新的 Windows，没有 Node.js、没有 PowerShell 7）里，按玩家的方式下载、校验、解压，装 BepInEx 和插件，双击启动终端：攻略同步只用包里的 node 就跑通；带上游戏后能正常登录，F10 助手、快照和招募记录同步都正常。Install verified in Windows Sandbox (a fresh Windows each time, with no Node.js and no PowerShell 7): download, verify, extract, install BepInEx and the plugin, start the terminal — guide sync works with the bundled node alone; with the game added it logs in normally and the F10 assistant, snapshots and gacha sync all work.
- 开发者：新增 `tools/sandbox/sandbox-test.ps1`，一条命令在 Windows 沙盒里做上面的装机测试，`-WithSave` 把本机的游戏、登录状态和资源缓存一起带进去直接实机测（本机的游戏和存档不会被改动）。For developers: `tools/sandbox/sandbox-test.ps1` runs that install test in Windows Sandbox with one command; `-WithSave` brings your game, login state and asset cache along for real in-game testing (your own game and saves are not modified).

## 0.0.6 · 2026-12-14

不用再装 Node.js：发布包自带攻略同步要用的运行环境；一键日常里镜中之战 / 黄金竞技场转到后台打，不再卡住别的日常。No more Node.js install: the package now ships the runtime that guide sync needs; Mirror War / Golden Arena battles run in the background during the daily run instead of blocking it.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.0.6 · 游戏内助手插件 `AccountSnapshot.dll` 0.0.6 · 便携 Node.js（`runtime\node\node.exe`，官方 LTS 原版）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。0.0.5 会自动更新到这一版并把新插件换进游戏；0.0.4 及更早要手动覆盖一次（见 README「升级到新版」）/ 0.0.5 updates itself and swaps the new plugin in; 0.0.4 and older need one manual overwrite (see README "Upgrading").

- 发布包自带便携 Node.js（`runtime\node\node.exe`，从 nodejs.org 取官方 LTS 版并核对 SHA-256）：攻略库同步、毕业面板和立绘缓存直接用它，**不用再自己装 Node.js**，也不会再因为 PATH 没刷新报「没找到 node」。包里这份不见了（比如被杀毒软件删掉）才会退回去找电脑上装的 Node.js。发布包因此从约 2 MB 变成约 40 MB。The package ships a portable Node.js (`runtime\node\node.exe`, the official LTS build from nodejs.org, SHA-256 verified). Guide sync, graduation panels and the art cache use it directly, so **installing Node.js is no longer needed** and "没找到 node" caused by a stale PATH is gone. A system Node.js is used only if this copy is missing (e.g. removed by antivirus). The package grows from about 2 MB to about 40 MB.
- 终端找电脑上的 Node.js 时不再只看它启动那一刻的 PATH：每次同步前重新读注册表里最新的 PATH 和常见安装位置，问题反馈报告写出用的是哪个 node。The terminal no longer relies on the PATH from when it started when looking for a system Node.js: it re-reads the latest PATH and the usual install folders before every sync, and the feedback report shows which node was used.
- 一键日常 · 镜中之战 / 黄金竞技场自动打：服务器接受第一批后转到后台打，一键日常接着做别的项（那一行显示「后台进行中」和进度）；两种可以同时打；任务、成就、通行证、收尾这几项会等战斗打完再做；一轮做完而战斗还没打完时，打完会自动记结果。行内「中断」只停这一项，顶部「停止」照旧停下全部。F10 和终端日常页一起显示。Daily run · Mirror War / Golden Arena auto battle: once the server accepts the first batch the battles continue in the background while the daily run moves on (the row shows "后台进行中" with progress); both can run at the same time; missions, achievements, pass and wrap-up wait for the battles to finish; if the run ends first, results are recorded when the battles finish. The row's "中断" stops only that task; the top "停止" still stops everything. Shown in both F10 and the terminal's daily page.
- 给 AI agent 的安装文档 `AGENT_INSTALL.md` 重写成从零一条龙（预检 → 一次确认 → 环境 → 校验下载 → 插件 → 快捷方式 → 启动并核对同步），这一版起不再安装 Node.js。The AI agent install guide `AGENT_INSTALL.md` is rewritten as a single from-scratch flow (preflight → one consent → environment → verified download → plugin → shortcuts → start and check sync); from this version it no longer installs Node.js.

## 0.0.5 · 2026-12-11

新功能：终端自动检查更新、自动更新（默认开启），更新后自动把新的游戏内助手插件换进游戏。New: the terminal checks for and installs updates automatically (on by default) and swaps the new in-game plugin in after updating.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.0.5 · 游戏内助手插件 `AccountSnapshot.dll` 0.0.4（没变，和 0.0.4 发布包里的是同一个文件 / unchanged, same file as in the 0.0.4 package）· 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。从 0.0.4 及更早版本升级要手动做最后一次：关掉终端和游戏，用新包覆盖文件夹（插件没变，不用重新运行 `install-plugin.cmd`）；之后的版本终端会自己更新 / Upgrading from 0.0.4 or older is manual one last time: close the terminal and the game and overwrite the folder with the new package (the plugin is unchanged, no need to re-run `install-plugin.cmd`); later versions are installed by the terminal itself.

- 自动更新（默认开启）：终端定期到 GitHub Releases 检查新版本（启动约 20 秒后查一次，之后每 6 小时；游戏更新导致助手停用时每 30 分钟），下载后核对 SHA-256，在终端缩到托盘且游戏没开时自动重启安装，托盘「退出」或下次打开终端时也会先装好；状态栏有「重启更新」按钮。新版本带来的游戏内助手插件 `AccountSnapshot.dll` 自动换进游戏（游戏开着就等关掉再换，旧插件备份到 `captures\backup\`；没装过插件的不自动装）。被替换的旧文件备份在 `captures\update\backup\`，出错整批还原；`captures\` 里的快照、设置和计划不会动。「设置 → 自动更新」可改成只提示或关闭，也能立即检查、看更新内容。从源码（git 仓库）运行时只检查、不覆盖文件。Auto update (on by default): the terminal checks GitHub Releases periodically (about 20 s after start, then every 6 hours; every 30 minutes while a game update has disabled the plugin), verifies the SHA-256 of the download, and installs it automatically when the terminal sits in the tray and the game is closed, when you quit from the tray, or the next time you open the terminal; the status bar offers a "restart to update" button. The in-game plugin `AccountSnapshot.dll` shipped with the new version is swapped into the game automatically (after the game closes if it is running; the old plugin is backed up to `captures\backup\`; nothing is installed if the plugin was never installed). Replaced files are backed up to `captures\update\backup\` and everything is rolled back on errors; snapshots, settings and plans in `captures\` are never touched. Settings → 自动更新 switches to notify-only or off, checks now and shows the release notes. Running from a git checkout only checks and never overwrites files.

## 0.0.4 · 2026-12-10

新功能：「问题反馈」页（录一遍问题、打包日志、一键发给作者），攻略库同步有了进度条；修复：网络慢时自动钓鱼频繁弹「已耗尽体力」。New: a Feedback page (record a problem, pack the logs, send them to the author in one click) and a progress bar for guide sync. Fix: auto fishing no longer keeps triggering "stamina exhausted" on slow connections.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.0.4 · 游戏内助手插件 `AccountSnapshot.dll` 0.0.4 · 适配的游戏客户端与 0.0.1 相同 / same supported game client as 0.0.1。升级：关掉终端和游戏，用新包覆盖文件夹，再运行一次 `install-plugin.cmd` 更新插件 / To upgrade: close the terminal and the game, overwrite the folder with the new package, then run `install-plugin.cmd` again.

- F11 自动钓鱼：网络慢时不再频繁弹「已耗尽体力」（error:150302）。以前游戏要等服务器回应才扣鱼血，回应慢时打死鱼的那一下还没回来，助手又多打了几下，到服务器时鱼已经没体力了，就弹这个窗；最后几秒的出手到服务器时已过时限也会弹。现在助手会记下还在路上的伤害：已经够打死鱼就等回应，快到时限时按实测网络延迟判断来不来得及，抛竿前等上一条鱼的请求都回来。还会弹时，`BepInEx\LogOutput.log` 里写明原因（多打了一下 / 出手晚了 / 原因不明）。网络断线被游戏送回码头时，助手停下并写明原因。问题反馈的自动发现也按这几种原因分别计数。Auto fishing (F11): far fewer "stamina exhausted" popups (error:150302) on slow connections. The game only lowers the fish's HP after the server replies; on a slow connection the assistant kept hitting a fish that was already dead on the server, and hits sent in the last seconds could arrive after the time limit. The assistant now tracks hits still in flight: it waits for replies once they are enough to finish the fish, judges the time limit using the measured latency, and waits for the previous fish's requests before casting again. When the popup still appears, `BepInEx\LogOutput.log` says why (extra hit / too late / unknown). If a disconnect sends you back to the dock, the assistant stops and says so. The feedback page's auto-detection counts each cause separately.
- 新页面「问题反馈」（左侧导航「系统」下，状态栏右边的「反馈问题」也能进）：选问题类型、写两句，点「开始记录」后把出问题的操作再做一遍，回来点「结束并打包」，终端把这段时间新写的日志、助手状态、配置和环境信息打成一个 zip（`captures\feedback\`，最多留 10 个），自动隐去用户名、电脑名、用户目录、令牌和邮箱，默认不含账号快照。打包后点「在 GitHub 提交反馈」打开预填好标题和说明的 issue 页面，把 zip 拖进去就行；没有 GitHub 账号可以「用邮件发送」到 y2457136@163.com（附上 zip），或「复制文字版」贴到评论区。打包时会自动查几类常见原因（没装 Node.js、文件被标成「来自互联网」、助手没心跳、钓鱼时服务器报体力耗尽等）并写在报告开头。记录中状态栏会显示「● 正在记录问题」；托盘菜单也能直接打包。终端运行日志现在写进 `captures\logs\terminal.log`。New "Feedback" page (under System in the sidebar, or "反馈问题" in the status bar): pick a category, describe the problem, press "Start recording", reproduce it, then "Stop and pack". The terminal zips the logs written meanwhile, assistant status, configs and environment info into `captures\feedback\` (last 10 kept), with user name, PC name, profile paths, tokens and emails removed and no account snapshot by default. "Submit on GitHub" opens a prefilled issue; drag the zip into it. Without a GitHub account, "Send by email" goes to y2457136@163.com (attach the zip), or "Copy as text" gives a summary to paste anywhere. Common causes (Node.js missing, files marked as downloaded from the internet, no assistant heartbeat, fishing stamina errors from the server, …) are detected and listed at the top of the report. The status bar shows "● 正在记录问题" while recording; the tray menu can pack directly too. The terminal's own log now goes to `captures\logs\terminal.log`.
- 配队页「立即同步」：点了按钮会展开成进度条，按步骤走（增量同步攻略库 → 生成选轴数据…，按上次的实际耗时估算），完成后画个对勾显示「已是最新」或「更新了 N 篇」，失败画叉号并写明原因（比如没装 Node.js），再变回按钮。终端启动时自动同步、问题反馈页触发的同步也会显示进度。攻略库同步的完整输出改成累积写进 `captures\logs\guide-sync.log`，问题反馈录制时也会带上。Teams page "Sync now": the button turns into a progress bar that follows the sync steps (estimated from the last run), then shows a check mark with "up to date" / "N updated", or a cross with the reason (e.g. Node.js missing), and turns back into a button. Syncs started at launch or by the feedback page show progress too. Full sync output now accumulates in `captures\logs\guide-sync.log` and is included in feedback recordings.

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
