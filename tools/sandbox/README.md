# 干净环境测试（Windows 沙盒）

[中文](#中文) · [English](#english)

## 中文

这组脚本在 **Windows 沙盒**（系统自带的一次性 Windows）里，按「什么都没装过的玩家」的条件安装和运行格鲁菲终端，用来确认发布包**不依赖开发机上的任何环境**。沙盒每次启动都是全新系统，关掉就清空，不影响主机。

### 条件要求

| 项目 | 要求 |
|---|---|
| 主机系统 | Windows 10 / 11 专业版、企业版或教育版（家庭版没有 Windows 沙盒） |
| Windows 沙盒 | 开启可选功能 `Containers-DisposableClientVM`（需要管理员权限，开启后重启一次） |
| 主机工具 | PowerShell 7（`pwsh`）；用 `-HostProxy` 时还需要主机上的 `node`（只跑代理中转 `proxy-relay.mjs`） |
| 网络 | 能访问 GitHub。沙盒默认直连；主机用代理上网时加 `-HostProxy`，沙盒会把它设成系统代理（和开着代理软件「系统代理」的玩家一样） |
| 带游戏测试（可选） | 主机装了游戏和官方启动器；测试时游戏要关着 |

**沙盒里的初始环境**（每次测试都会记录在 `result.json` 的 `environment` 里）：Windows 11 企业版，只有系统自带的 Windows PowerShell 5.1 和 WebView2 运行时；**没有 Node.js、没有 PowerShell 7、没有 BepInEx、没有游戏**。默认关掉 SmartScreen 和 Defender、不给文件打「来自互联网」标记，以免弹窗打断自动化；加 `-Motw -KeepDefender` 可以还原玩家从浏览器下载时会遇到的拦截。

### 测试过程

主机脚本 `sandbox-test.ps1` 准备好输入（发布包、BepInEx、可选的游戏副本），生成 `.wsb` 配置启动沙盒，沙盒登录后自动运行 `inside.ps1`，跑完把结果写回主机的 `captures\sandbox\<时间>\out\`（`result.json`、日志、截图）。

`inside.ps1` 依次做：

1. **记录环境**：系统版本、PowerShell 版本，PATH 里有没有 node、有没有 pwsh，WebView2 版本，能不能连上 GitHub。
2. **发布包**：核对 SHA-256，解压到用户目录，确认包里自带 `runtime\node\node.exe`。
3. **装插件**：运行包里的 `install-plugin.ps1`，先只检查，再安装 BepInEx 5 和游戏内助手插件。没带游戏时装进一个假的游戏目录。
4. **启动终端**：像玩家一样经资源管理器双击 `格鲁菲终端.exe`，等本地服务响应，记录版本，截图。
5. **自动更新**（`-From <旧版本>`）：装的是 GitHub 上的旧版，终端缩在托盘里启动，等它自己查到 latest、下载、核对哈希、重启安装，再检查 exe 版本、自带 node、插件有没有换成新包里的那份。
6. **攻略同步**：在终端里触发攻略库同步（这一步要用 node），等它完成，记录篇数和耗时。
7. **带存档开游戏**（`-WithSave`）：导入游戏的注册表设置、启动器和资源缓存（都是主机上的副本），通过官方启动器打开游戏，截图确认插件加载、F10 面板可用。

### 常用命令

```powershell
# 从零装机：下载 GitHub latest，装好后跑攻略同步，测完自动关沙盒
pwsh -File tools/sandbox/sandbox-test.ps1

# 测还没发布的本地包，带游戏和存档，测完沙盒留着可以手动玩
pwsh -File tools/sandbox/sandbox-test.ps1 -Zip dist/GlupyTerminal-win-x64.zip -WithSave -Keep

# 自动更新：装 0.0.5，看它能不能自己升到 latest（主机经代理上网时）
pwsh -File tools/sandbox/sandbox-test.ps1 -From 0.0.5 -HostProxy http://127.0.0.1:7890
```

游戏副本和资源缓存放在 `captures\sandbox\game\`（不进 git），第一次约 4.8 GB，以后只同步变化的部分。用于登录的注册表导出文件导入沙盒后立即从主机删除。

### 测试记录：0.1.0（2026-12-14）

所有测试都在上面的初始环境里进行（`nodeOnPath = false`、`pwsh = false`）。

| 测试 | 结果 |
|---|---|
| 从零装机（最终发布包，SHA-256 `53B0FDD9…D3C0`） | 哈希一致；插件安装退出码 0（BepInEx 5.4.22 + 助手 0.1.0）；双击直接启动终端 0.1.0，无安全警告；攻略同步完成，706 篇，36 秒，全程使用包内自带的 node |
| 带游戏和存档（`-WithSave`） | 游戏经官方启动器自动登录；插件加载，F10 面板显示「助手 0.1.0」「游戏数据：已载入」；账号快照导出到终端，招募记录同步成功 |
| 自动更新 0.0.5 → 0.1.0 | 终端在托盘里自己查到 0.1.0，下载并核对哈希后重启安装（替换 18 个文件、新增 4 个，含 `runtime\node`）；游戏内插件换成 0.1.0（`884FDCAC…`）；更新后攻略同步完成，706 篇，27 秒 |
| 自动更新 0.0.6 → 0.1.0 | 终端自己查到 0.1.0 并重启安装（替换 8 个文件、新增 2 个）；游戏内插件从 0.0.6 换成 0.1.0（`884FDCAC…`）；攻略库在 0.0.6 启动时已同步，更新后再同步为 0 篇新增 |

## English

These scripts install and run GlupyTerminal inside **Windows Sandbox** (the disposable Windows built into the OS) under the conditions of a player who has installed nothing, to confirm the release package **does not depend on anything on the development machine**. Every sandbox starts as a fresh system and is wiped when closed; the host is not touched.

### Requirements

| Item | Requirement |
|---|---|
| Host OS | Windows 10 / 11 Pro, Enterprise or Education (Home has no Windows Sandbox) |
| Windows Sandbox | Optional feature `Containers-DisposableClientVM` enabled (admin rights, one reboot) |
| Host tools | PowerShell 7 (`pwsh`); with `-HostProxy`, also `node` on the host (only to run the relay `proxy-relay.mjs`) |
| Network | GitHub must be reachable. The sandbox connects directly by default; if the host goes through a proxy, pass `-HostProxy` and the sandbox uses it as its system proxy (like a player with a proxy app's "system proxy" on) |
| Game test (optional) | The game and its official launcher installed on the host; the game must be closed |

**Starting state inside the sandbox** (recorded under `environment` in `result.json` on every run): Windows 11 Enterprise with only the built-in Windows PowerShell 5.1 and the WebView2 runtime; **no Node.js, no PowerShell 7, no BepInEx, no game**. SmartScreen and Defender are turned off and files are not marked as downloaded from the internet, so no prompt interrupts the run; `-Motw -KeepDefender` restores the prompts a player sees after downloading with a browser.

### Procedure

`sandbox-test.ps1` (host) prepares the inputs (release package, BepInEx, optional game copy), writes a `.wsb` file and starts the sandbox. At logon the sandbox runs `inside.ps1`, which writes its results back to `captures\sandbox\<time>\out\` on the host (`result.json`, logs, screenshots).

`inside.ps1` does, in order:

1. **Environment**: OS and PowerShell versions, whether node or pwsh is on PATH, WebView2 version, whether GitHub is reachable.
2. **Package**: check the SHA-256, extract into the user folder, confirm `runtime\node\node.exe` is bundled.
3. **Plugin**: run the bundled `install-plugin.ps1` in check mode, then install BepInEx 5 and the in-game assistant plugin (into a fake game folder when no game is mapped).
4. **Start**: double-click `格鲁菲终端.exe` through Explorer like a player, wait for the local server, record the version, take a screenshot.
5. **Auto-update** (`-From <old version>`): install the old release from GitHub, start the terminal in the tray, wait for it to find the latest release, download it, check the hash and restart into the new version; then check the exe version, the bundled node and that the game plugin was replaced with the one from the new package.
6. **Guide sync**: trigger the guide library sync (this step needs node), wait for it to finish, record the article count and time.
7. **Game with save** (`-WithSave`): import the game's registry settings, launcher and asset cache (copies from the host), start the game through the official launcher and take a screenshot to confirm the plugin loaded and the F10 panel works.

### Commands

```powershell
# Clean install: download the latest GitHub release, install, run a guide sync; the sandbox closes afterwards
pwsh -File tools/sandbox/sandbox-test.ps1

# Test an unreleased local package with the game and save; keep the sandbox open to play by hand
pwsh -File tools/sandbox/sandbox-test.ps1 -Zip dist/GlupyTerminal-win-x64.zip -WithSave -Keep

# Auto-update: install 0.0.5 and see whether it updates itself to latest (host behind a proxy)
pwsh -File tools/sandbox/sandbox-test.ps1 -From 0.0.5 -HostProxy http://127.0.0.1:7890
```

The game copy and asset cache live in `captures\sandbox\game\` (not in git): about 4.8 GB the first time, only changes afterwards. The registry export used for login is deleted from the host as soon as the sandbox has imported it.

### Test record: 0.1.0 (2026-12-14)

All runs started from the state above (`nodeOnPath = false`, `pwsh = false`).

| Test | Result |
|---|---|
| Clean install (final release package, SHA-256 `53B0FDD9…D3C0`) | Hash matches; plugin install exit code 0 (BepInEx 5.4.22 + assistant 0.1.0); double-click starts terminal 0.1.0 with no security prompt; guide sync done, 706 articles in 36 s, using the bundled node throughout |
| With game and save (`-WithSave`) | The game logs in automatically through the official launcher; the plugin loads and the F10 panel shows "assistant 0.1.0" and "game data loaded"; the account snapshot reaches the terminal and the recruitment history syncs |
| Auto-update 0.0.5 → 0.1.0 | The terminal in the tray finds 0.1.0, downloads and checks it, restarts and installs it (18 files replaced, 4 added, `runtime\node` included); the game plugin is replaced with 0.1.0 (`884FDCAC…`); after the update the guide sync finishes, 706 articles in 27 s |
| Auto-update 0.0.6 → 0.1.0 | The terminal finds 0.1.0, restarts and installs it (8 files replaced, 2 added); the game plugin is replaced from 0.0.6 to 0.1.0 (`884FDCAC…`); the guide library was already synced by 0.0.6 at start, so the sync after the update adds 0 articles |
