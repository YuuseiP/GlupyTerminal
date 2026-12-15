# 格鲁菲终端 GlupyTerminal

**BD2 PC 版的非官方全自动助手**：一个桌面终端（配队、养成、末日之书、装备分析、抽卡记录…）加一个游戏内 F10 助手插件（BepInEx 5），终端算好计划，游戏里的助手照着执行。

[English](README.en.md) · [更新记录](CHANGELOG.md) · [免责声明](DISCLAIMER.md) · [第三方声明](THIRD_PARTY_NOTICES.md)

> [!WARNING]
> **使用前请先读完 [免责声明](DISCLAIMER.md)。** 本项目是玩家个人做的非官方工具，与 BD2 的开发、发行方无任何关系。它通过 BepInEx 在游戏进程里运行并自动操作游戏，**这类第三方程序可能违反游戏的服务条款，存在账号被处罚的风险，后果由使用者自行承担。**
>
> - 界面和游戏内面板目前**只有中文**，数据来自中文社区 wiki。
> - 游戏内插件**只适配特定的游戏客户端版本**（见 [CHANGELOG](CHANGELOG.md)）。游戏更新后插件会自动停用自己的功能并弹窗提示（游戏本身照常运行），要等适配新版本的插件发布后再替换。

名字取自游戏里的格鲁菲餐厅（国际服叫 Glupy Diner）。

## 目录

- [功能](#功能)
- [运行环境](#运行环境)
- [安装方式一：交给 AI agent，一句话装好](#安装方式一交给-ai-agent一句话装好)
- [安装方式二：手动安装（完整教程）](#安装方式二手动安装完整教程)
- [日常使用](#日常使用)
- [升级到新版](#升级到新版)
- [游戏更新后](#游戏更新后)
- [卸载](#卸载)
- [常见问题](#常见问题)
- [反馈问题](#反馈问题)
- [数据与隐私](#数据与隐私)
- [从源码构建](#从源码构建)
- [协议与声明](#协议与声明)

## 功能

**桌面终端 `格鲁菲终端.exe`**（单窗口 + 托盘，本地服务只监听 `127.0.0.1`）

| 页面 | 做什么 |
|---|---|
| 总览 | 助手连接状态、一键任务中心（把计划同步给游戏内助手）、账号概况 |
| 日常 | 一键清日常的项目开关、执行顺序、镜中之战 / 竞技场场数等选项（只用免费票） |
| 配队 | 按社区攻略选轴（按 SP / CD 判断能不能抄）、一键按轴配装、战术教材逐回合指引、PVP 进攻 / 防守 / 配装 |
| 养成 | 一键升级 / 精炼 / 分解清单（分解在游戏里再次确认才执行）、建议锁定、本期洗词条 |
| 末日之书 | 配装与一键穿戴、锻造清单、阵容建议 |
| 装备分析 | 以社区 wiki「毕业面板」为准给装备打分 |
| 服装 | 练度与减费：每套服装各等级的 SP / CD、减费档和潜能，按游戏快照显示现在 +N，对照 wiki 推荐的保底 / 毕业等级；抽取规划：按 wiki 抽取标签和梯度列出还差几件；C 设定：逐套设定哪些服装算输出位，配队和装备判断都按它 |
| 珍藏集 / 抽卡记录 | 收藏进度；出彩时间线、当期卡池分析 |
| 魂之盘 | 自动打：按顺序打当前赛季还没通关的大关，买卖、强化、摆放、开战都自动，默认关，点了开始才动，见 [魂之盘自动打](#魂之盘自动打)；对局记录：每一场的胜负、剩余血量、商店出货统计（你自己打的也记） |
| MOD 设置 | 中文化编辑 BepInEx 插件的配置文件（下次启动游戏生效） |
| 设置 | 三套界面主题、图片 / 视频背景、打开终端时是否自动启动游戏（默认关）、立绘缓存 |
| 问题反馈 | 遇到问题时录一遍、打包日志（自动隐去用户名等），一键打开预填好的 GitHub 反馈页，见 [反馈问题](#反馈问题) |

**游戏内助手插件 `AccountSnapshot.dll`**（BepInEx 5 插件）

- **F10** 助手面板：总览 / 日常 / 养成 / 穿戴 / 编队 / 战斗 / 钓鱼
- **F7** 一键日常：收益、任务、邮件、活动兑换、商店免费物品等按顺序做完
- **F11** 自动钓鱼
- 账号快照：读取角色、服装、装备、资源，交给终端分析（只读，不改存档）
- 执行终端同步来的计划：一键穿戴、升级 / 精炼 / 分解、按攻略调站位等
- 分解拦截：游戏里手动分解上锁或有用的装备时先弹确认
- 版本守卫：客户端版本没适配时自动停用自身功能

## 运行环境

| 需要 | 说明 |
|---|---|
| Windows 10 / 11（64 位） | |
| BD2 PC 版（官方启动器安装） | 插件只适配特定客户端版本，见 [CHANGELOG](CHANGELOG.md) |
| [BepInEx 5.4.22（x64）](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.22)（**0.1.1 起不用自己装**） | 游戏 MOD 加载器，插件运行在它之上。0.1.1 起发布包自带官方原版，终端启动时发现游戏里没有就自动装上；只在 5.4.22 上验证过，不支持 BepInEx 6 |
| [Microsoft Edge WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/) | 终端窗口用它显示界面；Windows 11 一般自带 |
| [Node.js](https://nodejs.org/)（**0.0.6 起不用装**） | 同步攻略库、毕业面板和立绘缓存要用。0.0.6 起发布包自带便携版（`runtime\node\node.exe`），解压即用；0.0.5 及更早要自己装 LTS 版（18 以上） |

## 安装方式一：交给 AI agent，一句话装好

如果你在用能操作电脑的 AI agent（Claude Code、Codex、Cursor、Antigravity 等），把下面这句话原样发给它：

```text
请按 https://raw.githubusercontent.com/YuuseiP/GlupyTerminal/main/AGENT_INSTALL.md 的步骤帮我安装格鲁菲终端（GlupyTerminal），需要我确认或手动操作的地方先问我。
```

agent 会先检查电脑环境，把整个安装计划一次列给你确认，然后从零装好：缺的 WebView2、终端本体（下载后核对 SHA-256，自带 Node.js）、BepInEx 和插件、快照目录，以及桌面和开始菜单的快捷方式（可选开机自动启动到托盘）；最后打开终端，确认攻略同步能跑通。装 WebView2 时 Windows 可能弹一次管理员授权，需要你自己点「是」（Windows 11 一般已经自带，不会弹）；进游戏按 F10 这一步也要你来做。给 agent 看的完整步骤在 [AGENT_INSTALL.md](AGENT_INSTALL.md)。

## 安装方式二：手动安装（完整教程）

### 第 1 步：下载并解压终端

1. 到 [Releases](https://github.com/YuuseiP/GlupyTerminal/releases/latest) 下载 `GlupyTerminal-win-x64.zip`。
2. 解压到一个**固定的**位置，例如 `D:\Games`，得到 `D:\Games\GlupyTerminal` 文件夹。之后不要随意移动它（插件会把快照写到这个文件夹里）；不要放在 `C:\Program Files` 这类需要管理员权限的目录。

解压后大致是这样：

```text
GlupyTerminal\
├─ 格鲁菲终端.exe          ← 终端本体
├─ plugin\
│  └─ AccountSnapshot.dll  ← 游戏内助手插件
├─ runtime\
│  ├─ node\               ← 便携 Node.js（同步攻略库用）
│  ├─ bepinex\            ← BepInEx 5.4.22 官方原版 zip（终端自动装进游戏）
│  └─ soul\               ← 魂之盘自动打的决策程序
├─ install-plugin.cmd      ← 手动安装插件用（可选，见下面「手动安装 BepInEx 和插件」）
├─ ui\  data\  tools\ …    ← 终端的界面、数据和脚本
└─ README.md  LICENSE …
```

### 第 2 步：打开终端，自动装好 BepInEx 和插件

1. **先完全退出游戏**（游戏开着也行，终端会等你关掉游戏再装）。
2. 双击 `格鲁菲终端.exe`。第一次运行时 Windows SmartScreen 可能提示「已保护你的电脑」（程序没有数字签名），点「更多信息 → 仍要运行」。
3. 终端启动约 5 秒后会自己找到游戏目录（官方启动器记下的位置、正在运行的游戏、各盘的默认安装位置），然后：
   - 游戏里没有 BepInEx：用终端自带的 BepInEx 5.4.22（官方原版，先核对 SHA-256，不用联网）装上；
   - 没有助手插件：把 `plugin\AccountSnapshot.dll` 复制到 `<游戏目录>\BepInEx\plugins\AccountSnapshot\`；
   - 打开 `BepInEx.cfg` 里必须打开的 `HideManagerGameObject`，把插件的快照目录指向本终端。快照目录归正在运行的终端：以前指向别的终端文件夹（比如旧版没删、新版解压到了别处），只要那个终端没在运行就改过来；游戏开着时改的，重启游戏后生效，状态栏会提示。
4. 底部状态栏出现「已自动安装 BepInEx 和助手插件」就是装好了；结果和失败原因也写在「设置 → 自动更新」卡片的「游戏内助手」一行。状态栏显示「没找到游戏目录」时，启动一次游戏再关掉，终端就能从游戏进程找到目录。

不想让终端动游戏目录的话，可以在「设置 → 自动更新」里选「不自动安装，只提示」，再按下面的「手动安装 BepInEx 和插件」自己装。

### 第 3 步：进游戏确认

1. 在终端里点「▶ 启动游戏」，或照常从官方启动器启动游戏，进到大厅（第一次加载 BepInEx 会慢一点）。
2. 游戏里按 **F10**，出现助手面板就说明插件在工作。
3. 回到终端「总览」，「助手连接」几步都变成完成状态，并且显示了快照时间，就全部装好了。

### 手动安装 BepInEx 和插件（可选）

终端会自动做这些，一般用不到。关掉了「自动安装游戏内助手」、或者想自己动手时再看。

#### A. 找到游戏目录

游戏目录是**含有 `BrownDust II.exe` 的文件夹**，官方启动器装的游戏一般在：

```text
D:\Neowiz\Browndust2\BrownDust2_10000002
```

（盘符取决于安装时的选择，也可能是你自选的其它位置。）不确定的话：打开游戏 → 任务管理器里右键 `BrownDust II` → 「打开文件所在的位置」。

下文用 `<游戏目录>` 指代它。

#### B. 安装 BepInEx 5

1. **完全退出游戏和官方启动器。**
2. 用终端文件夹里自带的 `runtime\bepinex\BepInEx_x64_5.4.22.0.zip`，或从 BepInEx 官方 GitHub Release 下载 [`BepInEx_x64_5.4.22.0.zip`](https://github.com/BepInEx/BepInEx/releases/download/v5.4.22/BepInEx_x64_5.4.22.0.zip)（约 600 KB）。一定要选 **x64**、**5.4.x** 的 Windows 版。
3. 把 zip 里的**全部内容**解压到 `<游戏目录>`，和 `BrownDust II.exe` 放在同一层：

   ```text
   <游戏目录>\
   ├─ BrownDust II.exe
   ├─ BrownDust II_Data\
   ├─ BepInEx\              ← 新增
   │  └─ core\
   ├─ winhttp.dll           ← 新增
   ├─ doorstop_config.ini   ← 新增
   └─ changelog.txt         ← 新增
   ```

4. 启动一次游戏，进到标题画面后退出。BepInEx 会自动生成 `BepInEx\config\`、`BepInEx\plugins\` 和日志 `BepInEx\LogOutput.log`。看到这些就说明 BepInEx 装好了（首次加载会慢一点）。
5. 用记事本打开 `<游戏目录>\BepInEx\config\BepInEx.cfg`，找到 `[Chainloader]` 段，把

   ```ini
   HideManagerGameObject = false
   ```

   改成

   ```ini
   HideManagerGameObject = true
   ```

   并保存。**这一项必须改**：当前版本的游戏会在启动第一帧清掉 BepInEx 的管理对象，不改的话插件能加载，但不会有任何反应。

#### C. 放入插件 DLL

> 想省事的话：确认游戏已关闭后，双击终端文件夹里的 `install-plugin.cmd`，它会自动完成 A～C 全部操作（自动找游戏目录、没装 BepInEx 就用终端自带的那份装上、备份旧插件、只改需要的那两项设置）。

手动操作：

1. 在 `<游戏目录>\BepInEx\plugins\` 里新建文件夹 `AccountSnapshot`。
2. 把终端文件夹里的 `plugin\AccountSnapshot.dll` 复制进去：

   ```text
   <游戏目录>\BepInEx\plugins\AccountSnapshot\AccountSnapshot.dll
   ```

   `plugins` 里只能有这一份 `AccountSnapshot.dll`，旧版本请先删掉。
3. 告诉插件把快照写到终端文件夹：在 `<游戏目录>\BepInEx\config\` 里新建（或打开已有的）`local.browndust.snapshot.cfg`，确保有这两行（路径换成你自己的终端文件夹，后面加 `\captures\account`）：

   ```ini
   [Export]
   Directory = D:\Games\GlupyTerminal\captures\account
   ```

   文件里已有其它内容时，只改 `[Export]` 下的 `Directory` 这一行，其余保持不变。不设置的话插件会把快照写到 `<游戏目录>\AccountSnapshots`，终端就读不到。

## 日常使用

- 终端和游戏都开着时，终端会让插件在你切到终端窗口时刷新一次快照；也可以点状态栏的「⟳ 手动快照」。
- 终端里的「一键」按钮只是把计划同步给游戏内助手；真正改动游戏数据的操作（穿戴、升级、分解等）都要在游戏里的 F10 面板或确认框里再点一次（一键日常和魂之盘自动打除外，点开始就直接做）。**分解不可恢复，请看清清单再确认。**
- 一键日常：游戏里按 **F7**，或在 F10「日常」页、终端「日常」页点开始。
- 插件的各项设置可以在终端「MOD 设置」页改，下次启动游戏生效。

### 魂之盘自动打

默认关着，每次开游戏都要自己点开始。

- **怎么开始**：终端开着（可以缩在托盘里），游戏里登录后等几秒（第一次用时，助手会从你自己的游戏里导出魂之盘的数据表），停在能走动的普通地图、主菜单或魂之盘里，然后在终端「魂之盘」页点「开始自动打」，或在游戏里按 **F10** →「日常」页点同一个按钮。和别的「一键」不同，从终端点了就直接开始，不用在游戏里再确认。
- **它会做什么**：自己去魂之盘大厅，按顺序打当前赛季还没通关的大关；命用完或者追不上就放弃这一局重开，直到全部通关，或者到了你设的局数上限。战斗由游戏真实打完，胜负由游戏自己上报。
- **怎么停**：在终端或 F10 里点「停止」，正在打的这一场会先由游戏打完。打的时候别手动点魂之盘，点了它就会停手。服务器拒绝、金币对不上、出现没见过的弹窗时也会停下，写明原因，不重试。
- **会消耗什么**：只花这一局里发的魂之盘金币（买、强化、刷新），不动账号里的货币、体力和装备。
- **你手动打到一半的局**：不会擅自放弃，会先停下来问你「接着打这一局」还是「放弃它，重新开」。
- **通关率**：页面上写的「几成」是在模拟器里打出来的，不是真游戏的战绩。模拟用的是固定的一套服装破度，你的破度不同，实际会更高或更低。

## 升级到新版

**0.0.5 起终端会自动更新**（默认开启，可在「设置 → 自动更新」改成只提示或关闭）：终端定期到本仓库的 Releases 检查新版本，下载后先核对 SHA-256；终端缩在托盘里且游戏没开时自动重启安装，托盘「退出」或下次打开终端时也会先装好，状态栏也有「重启更新」按钮。新版本带来的游戏内助手插件 `AccountSnapshot.dll` 会自动换进游戏（游戏开着就等关掉再换，旧插件先备份到 `captures\backup\`）。0.1.1 起终端每次启动还会检查一次游戏：缺 BepInEx 或插件就装上，插件比终端带的旧就换掉（游戏里的更新则不动），手动解压覆盖终端的也不用再自己装插件。被替换的旧文件备份在 `captures\update\backup\`，`captures\` 里的快照、设置和计划不会动。

0.0.4 及更早的版本还没有自动更新，要手动升级一次：

1. 关掉游戏，并在托盘里退出终端。
2. 从 [Releases](https://github.com/YuuseiP/GlupyTerminal/releases/latest) 下载新的 `GlupyTerminal-win-x64.zip`，解压后把里面的文件覆盖到原来的终端文件夹（`captures\` 里的快照、设置和计划不在发布包里，覆盖不会动到它们）。
3. 打开终端：0.1.1 起它会自己把新插件换进游戏（游戏开着就等关掉再换，旧插件先备份），不用再运行 `install-plugin.cmd`。
4. 打开终端和游戏，终端侧栏底部和 F10 面板页脚显示的版本号应该都是新版本。改过的日常开关、选项和顺序都会保留。

## 游戏更新后

插件带版本守卫：检测到游戏客户端变了，就自动停用 F7 / F10 / F11 和快照采集，并弹窗说明（游戏本身照常玩）。这时请等本仓库发布适配新客户端的插件：开着自动更新（0.0.5 起默认开启）的话，终端在插件停用期间每 30 分钟检查一次，新版一发布就自动下载，关掉游戏后自动把新插件换进去，不用手动操作；没开自动更新时，下载新版后按 [手动放入插件](#c-放入插件-dll) 替换 `AccountSnapshot.dll`（或重新运行 `install-plugin.cmd`）。

## 卸载

1. 只卸载本插件：删除 `<游戏目录>\BepInEx\plugins\AccountSnapshot\` 文件夹，以及 `<游戏目录>\BepInEx\config\` 里的 `local.browndust.snapshot.cfg`、`local.browndust.netproxy.cfg`。
2. 连 BepInEx 一起移除：再删除 `<游戏目录>` 下的 `BepInEx\` 文件夹、`winhttp.dll`、`doorstop_config.ini`、`changelog.txt`（如果你还装了别的 BepInEx 插件，它们也会一起失效）。
3. 删除终端：退出托盘里的终端后删除终端文件夹，以及 `%LOCALAPPDATA%\BD2Gear`（端口记录和窗口缓存）。

## 常见问题

| 现象 | 排查 |
|---|---|
| 按 F10 没反应 | 确认 `BepInEx.cfg` 里 `HideManagerGameObject = true`；看 `<游戏目录>\BepInEx\LogOutput.log` 有没有 `AccountSnapshot`；插件毫无动静时再看 Unity 日志 `%USERPROFILE%\AppData\LocalLow\Gamfs\BrownDust II\Player.log` |
| 状态栏显示「游戏内助手没装上」或「没找到游戏目录」 | 鼠标停在上面看原因，或到「设置 → 自动更新」看「游戏内助手」一行。找不到游戏目录：启动一次游戏再关掉；装了 BepInEx 6：换成 BepInEx 5.4.22；包里文件损坏：重新下载发布包。也可以按 [手动安装 BepInEx 和插件](#手动安装-bepinex-和插件可选) 自己装 |
| 弹窗说「游戏客户端已经更新…还没有适配」 | 见 [游戏更新后](#游戏更新后) |
| 终端「助手连接」一直没变绿 / 没有快照 | 终端启动约 10 秒内会把 `local.browndust.snapshot.cfg` 的 `Directory` 改到本终端的 `captures\account`；状态栏提示「重启游戏后生效」就关掉游戏重开。仍不行可运行 `install-plugin.cmd -Check` 自检 |
| 终端窗口空白 | 安装 [WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/) |
| 攻略、面板不更新，提示没找到 node | 0.0.6 起：检查终端文件夹里的 `runtime\node\node.exe` 还在不在（被杀毒软件删了就重新解压发布包）。0.0.5 及更早：安装 [Node.js](https://nodejs.org/) LTS（官方安装包，装在默认位置即可，不用放进终端文件夹）。如果装 Node.js 之前终端就开着（包括缩在托盘里），要在托盘图标上右键选「退出」，再重新打开：0.0.5 及更早的终端只认它启动那一刻的环境，而再次双击只会唤出原来那个终端。之后的版本每次同步前会自己重新找 node，装好后到「配队 · 选轴」页点「立即同步」就行 |
| 魂之盘「开始自动打」点不了 | 按钮旁边写着原因。「缺魂之盘的决策程序」：`runtime\soul\soul-decide.exe` 多半被杀毒软件删了，重新解压发布包，或把终端文件夹加进信任列表；「还没有魂之盘的数据表」：在游戏里登录后等几秒 |
| 4173 端口被占用 | 终端会自动换端口，实际端口记在 `%LOCALAPPDATA%\BD2Gear\port.txt` |

## 反馈问题

上面没有你的情况，就用终端自带的「问题反馈」页发给作者：

1. 打开终端左侧导航「系统 → 问题反馈」（或状态栏右边的「反馈问题」），选问题类型，写两句发生了什么。
2. 点「开始记录」，切到游戏里把出问题的操作再做一遍，回来点「结束并打包」。来不及录也可以点「直接打包（不录）」。
3. 点「在 GitHub 提交反馈」，浏览器打开预填好标题和说明的 issue 页面；终端同时在资源管理器里选中了 zip，把它拖进 issue 的输入框，提交即可。没有 GitHub 账号就发邮件到 **y2457136@163.com**，把 zip 作为附件（页面上「用邮件发送」会填好标题和正文；用网页邮箱就点「复制邮箱地址」「复制文字版」自己贴）。

zip 保存在 `<终端文件夹>\captures\feedback\`（最多留 10 个），里面是这段时间新写的游戏插件日志和 Unity 日志、终端日志、助手状态文件、BepInEx 配置、页面报错和环境信息（Windows / .NET / Node.js / 游戏和插件版本）。打包时已经隐去用户名、电脑名、用户目录、令牌和邮箱；**默认不含账号快照**，只有勾了「附上账号快照」才放进去（配装 / 养成类问题作者可能要它来复现）。不放心可以先解压看一遍再发。

## 数据与隐私

- 账号快照、计划、设置都只保存在本机的终端文件夹 `captures\` 里，本项目**不会上传任何账号数据**，没有统计或遥测。「问题反馈」打的 zip 也只存在本机，终端不会自动发送，要不要发、发到哪由你自己决定。
- 终端会联网读取公开资料：[GameKee BD2 wiki](https://www.gamekee.com/zsca2/)（攻略、梯度、毕业面板）和 [BD2 DB](https://browndust2-db.souseha.com/)（角色和装备立绘，缓存到本地）。
- 插件运行在游戏进程里，只通过游戏自身的函数和网络连接操作；插件里有一个默认关闭的「游戏连接走本机代理」选项，只在你自己打开时生效。

## 从源码构建

需要 [PowerShell 7](https://github.com/PowerShell/PowerShell)、Windows 自带的 .NET Framework 4（`csc.exe`），以及已安装的游戏（编译插件要引用游戏的程序集）。

```powershell
pwsh -File tools/build-app.ps1 -PublicIcon                  # 编译 格鲁菲终端.exe（WebView2 DLL 已在 tools/app/runtime）
pwsh -File tools/snapshot.ps1 -Action Build                 # 编译插件到 captures/build/AccountSnapshot.dll（只认已适配的客户端版本）
pwsh -File tools/install-plugin.ps1                         # 把编译好的插件装进游戏（游戏要关着）
node tools/selftest.mjs --quiet                             # 自检
pwsh -File tools/package-release.ps1                        # 打发布包到 dist/（还要有 .NET SDK，用来编译 tools/soul 里的魂之盘决策程序）
pwsh -File tools/sandbox/sandbox-test.ps1 -Zip dist/GlupyTerminal-win-x64.zip -WithSave -Keep   # 在 Windows 沙盒（全新系统）里装机实测，带上游戏和登录状态
```

终端和插件都只能用 C# 5 语法（.NET Framework 4 自带的编译器）。插件调用的游戏函数是混淆名，游戏大版本更新后需要重新核对（`tools/check-obf-names.ps1`）。

## 协议与声明

- 本仓库的源代码以 [MIT 许可证](LICENSE) 发布。
- MIT 许可只覆盖本项目作者写的代码，**不覆盖**第三方组件、社区数据、游戏内容和程序图标插画；随附的 WebView2 SDK、Montserrat 字体，以及数据来源（GameKee、BD2 DB）的说明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
- BD2 / Brown Dust 2 及游戏内的名称、图片、文本归 NEOWIZ 与 GAMFS N 等权利人所有。本项目是非官方的玩家作品，与上述公司无关联，也未获得其认可。
- 使用风险、责任限制等见 [DISCLAIMER.md](DISCLAIMER.md)。权利人如认为本仓库内容不妥，请通过 [Issues](https://github.com/YuuseiP/GlupyTerminal/issues) 联系，会尽快处理。
