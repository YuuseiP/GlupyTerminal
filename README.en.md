# GlupyTerminal (格鲁菲终端)

**An unofficial automation assistant for the PC version of BD2**: a desktop terminal (team setups, gear progression, Book of Doom, gear analysis, pull history…) plus an in-game F10 assistant plugin (BepInEx 5). The terminal works out the plans; the in-game assistant carries them out.

[中文](README.md) · [Changelog](CHANGELOG.md) · [Disclaimer](DISCLAIMER.md) · [Third-party notices](THIRD_PARTY_NOTICES.md)

> [!WARNING]
> **Read the [Disclaimer](DISCLAIMER.md) before using this.** This is an unofficial fan-made tool with no connection to BD2's developer or publisher. It runs inside the game process via BepInEx and automates the game. **Third-party programs like this may violate the game's Terms of Service and your account may be penalized. You use it at your own risk.**
>
> - The terminal UI and the in-game panel are **Chinese only** for now, and the data comes from a Chinese community wiki.
> - The in-game plugin **only supports specific game client builds** (see the [Changelog](CHANGELOG.md)). After a game update it disables its own features and shows a popup (the game keeps working); wait for a plugin release that supports the new build.

The name comes from Glupy (格鲁菲), as in the in-game Glupy Diner.

## Contents

- [Features](#features)
- [Requirements](#requirements)
- [Option 1: let an AI agent install it](#option-1-let-an-ai-agent-install-it)
- [Option 2: manual install (full tutorial)](#option-2-manual-install-full-tutorial)
- [Everyday use](#everyday-use)
- [Upgrading](#upgrading)
- [After a game update](#after-a-game-update)
- [Uninstall](#uninstall)
- [Troubleshooting](#troubleshooting)
- [Reporting a problem](#reporting-a-problem)
- [Data and privacy](#data-and-privacy)
- [Building from source](#building-from-source)
- [License and notices](#license-and-notices)

## Features

**Desktop terminal `格鲁菲终端.exe`** (single window + tray icon; its local server listens on `127.0.0.1` only)

| Page | What it does |
|---|---|
| Overview (总览) | One-click task center (syncs plans to the in-game assistant), progression & account summary, last daily run, assistant connection status |
| Daily (日常) | Toggles, order and options for the one-click daily routine (PvP modes use free tickets only), plus today's report (results and logs kept for 7 days) |
| Teams (配队) | Picks team setups from community guides (judged by SP / CD), one-click gear for a setup, turn-by-turn tactics guide, PvP attack / defense / gear |
| Growth (养成) | One-click upgrade / refine / dismantle lists (dismantling is confirmed again in game), lock suggestions, sub-stat rerolls |
| Book of Doom (末日之书) | Gear sets with one-click equip, lineup suggestions |
| Trade runs (跑商, in testing) | Sell-day calendar, what to sell today, dish profits, recipes, today's income; automated trade runs (haggle and buy ingredients, absorb, cook, sell, steal) and map runs. Mostly off by default, see [Trade and map runs](#trade-and-map-runs-in-testing) |
| Soul Wager (魂之盘) | Auto play: clears the current season's remaining gates in order, plays one chosen gate, or replays the whole season, including shopping, upgrades, placement and starting battles; off by default and only runs after you press start, see [Soul Wager auto play](#soul-wager-auto-play). Battle log: result, remaining HP and shop statistics of every battle (the ones you play yourself too) |
| Gear analysis (装备分析) | Scores gear against the community wiki's "graduation" panels. Open 装备制作 to craft from a list or selected recipes, set quality and quantity targets, and sync with F10 |
| Costumes (服装) | Upgrade levels: each costume's SP / CD per level, cost-cut levels and potential, with your current +N from the game snapshot next to the wiki's recommended minimum / graduation level; pull plan: how many copies are still missing, ordered by the wiki's pull tags and tiers; C settings: mark which costumes count as damage dealers, team and gear logic follow it |
| Collection / Pull history | Collection progress, filling gear collection gaps (missing gear that can be crafted is synced to the F10 assistant, which stops once collected); rainbow-pull timeline and current banner analysis |
| Mod settings (MOD 设置) | Edits BepInEx plugin configs with Chinese labels (applied on next game start) |
| Settings (设置) | Three UI themes, image / video backgrounds, whether to start the game when the terminal opens (off by default), auto update & in-game assistant options, gear analysis settings, art cache |
| Feedback (问题反馈) | Record a problem, pack the logs (user name etc. removed) and open a prefilled GitHub issue in one click; see [Reporting a problem](#reporting-a-problem) |

**In-game assistant plugin `AccountSnapshot.dll`** (a BepInEx 5 plugin)

- **F10** assistant panel: overview / daily / growth / equip / teams / battle / fishing / trade
- **F7** one-click daily routine: rewards, missions, mail, event exchanges, free shop items, in order
- **F11** auto fishing
- Account snapshots: reads characters, costumes, gear and resources for the terminal (read-only)
- Executes plans synced from the terminal: equipping, upgrading / refining / dismantling, formation per guide, etc.
- Dismantle guard: asks before you manually dismantle locked or useful gear
- Version guard: disables itself on unsupported client builds

## Requirements

| Requirement | Notes |
|---|---|
| Windows 10 / 11, 64-bit | |
| BD2 PC (installed through the official launcher) | The plugin supports specific client builds only, see the [Changelog](CHANGELOG.md) |
| [BepInEx 5.4.22 (x64)](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.22) (**no manual install needed from 0.1.1**) | Mod loader the plugin runs on. From 0.1.1 the package ships the official build and the terminal installs it when the game doesn't have it. Only tested with 5.4.22; BepInEx 6 is not supported |
| [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) | Renders the terminal window; usually preinstalled on Windows 11 |
| [Node.js](https://nodejs.org/) (**not needed from 0.0.6**) | Used to sync guides, panels and the art cache. From 0.0.6 the release ships a portable copy (`runtime\node\node.exe`); 0.0.5 and older need Node.js LTS (18+) installed |

## Option 1: let an AI agent install it

If you use an AI agent that can operate your computer (Claude Code, Codex, Cursor, Antigravity…), send it this sentence:

```text
Install GlupyTerminal for me by following https://raw.githubusercontent.com/YuuseiP/GlupyTerminal/main/AGENT_INSTALL.md, and ask me before anything that needs my confirmation or my hands.
```

The agent checks your machine, shows you the whole plan once for approval, then sets everything up from scratch: WebView2 if missing, the terminal (SHA-256 verified, Node.js included), BepInEx and the plugin, the snapshot folder, and desktop and Start menu shortcuts (optionally starting in the tray at sign-in). Finally it opens the terminal and checks that guide sync works. Installing WebView2 may show one Windows administrator prompt that you click yourself (Windows 11 usually has it already), and pressing F10 in the game is also yours. The full agent runbook is [AGENT_INSTALL.md](AGENT_INSTALL.md).

## Option 2: manual install (full tutorial)

### Step 1: download and extract the terminal

1. Download `GlupyTerminal-win-x64.zip` from [Releases](https://github.com/YuuseiP/GlupyTerminal/releases/latest).
2. Extract it to a **permanent** location, e.g. `D:\Games`, which gives you `D:\Games\GlupyTerminal`. Don't move it afterwards (the plugin writes snapshots into it) and avoid admin-only folders such as `C:\Program Files`.

```text
GlupyTerminal\
├─ 格鲁菲终端.exe          ← the terminal
├─ plugin\
│  └─ AccountSnapshot.dll  ← the in-game assistant plugin
├─ runtime\
│  ├─ node\               ← portable Node.js (guide sync)
│  ├─ bepinex\            ← official BepInEx 5.4.22 zip (installed into the game by the terminal)
│  └─ soul\               ← decision program for Soul Wager auto play
├─ install-plugin.cmd      ← manual plugin installer (optional, see "Manual BepInEx and plugin install" below)
├─ ui\  data\  tools\ …    ← UI, data and scripts
└─ README.md  LICENSE …
```

### Step 2: open the terminal, it installs BepInEx and the plugin

1. **Quit the game first** (if it is running, the terminal waits until you close it).
2. Double-click `格鲁菲终端.exe`. On first run Windows SmartScreen may say "Windows protected your PC" (the exe is not code-signed); choose "More info → Run anyway".
3. About 5 seconds after start the terminal finds the game folder (the official launcher's record, the running game, default install locations on each drive), then:
   - no BepInEx in the game: installs the bundled BepInEx 5.4.22 (official zip, SHA-256 verified, no download);
   - no assistant plugin: copies `plugin\AccountSnapshot.dll` to `<game folder>\BepInEx\plugins\AccountSnapshot\`;
   - turns on the required `HideManagerGameObject` in `BepInEx.cfg` and points the plugin's snapshot folder at this terminal. The snapshot folder belongs to the terminal that is running: if it pointed at another terminal folder (say an old version you didn't delete), it is switched over as long as that terminal isn't running; a switch made while the game is running takes effect after restarting the game, and the status bar says so.
4. When the status bar shows "已自动安装 BepInEx 和助手插件" (BepInEx and plugin installed) you're set; the result or the reason it failed is also shown in the "游戏内助手" (in-game assistant) row of Settings → 自动更新 (Auto update). If the status bar says the game folder wasn't found, start the game once and close it; the terminal then finds the folder from the game process.

If you'd rather the terminal didn't touch the game folder, pick "不自动安装，只提示" (don't install, only show a hint) under Settings → 自动更新 and install by hand as described in "Manual BepInEx and plugin install" below.

### Step 3: check in game

1. Click "▶ 启动游戏" (Start game) in the terminal, or start the game from the official launcher as usual, and enter the lobby (the first start with BepInEx is a bit slower).
2. Press **F10** in game. If the assistant panel appears, the plugin is working.
3. Back in the terminal's Overview page, the "助手连接" (assistant connection) steps should be complete and a snapshot time shown. Done.

### Manual BepInEx and plugin install (optional)

The terminal does all of this by itself, so you normally don't need it. Use it if you turned automatic install off or prefer doing it by hand.

#### A. Find the game folder

The game folder is **the folder that contains `BrownDust II.exe`**. Games installed by the official launcher are usually in:

```text
D:\Neowiz\Browndust2\BrownDust2_10000002
```

(The drive letter depends on what you chose at install time; it may also be any other folder you picked.) If unsure: start the game → Task Manager → right-click `BrownDust II` → "Open file location". Below it is called `<game folder>`.

#### B. Install BepInEx 5

1. **Fully exit the game and the official launcher.**
2. Use `runtime\bepinex\BepInEx_x64_5.4.22.0.zip` from the terminal folder, or download [`BepInEx_x64_5.4.22.0.zip`](https://github.com/BepInEx/BepInEx/releases/download/v5.4.22/BepInEx_x64_5.4.22.0.zip) from the official BepInEx GitHub release (~600 KB). It must be the Windows **x64**, **5.4.x** build.
3. Extract **everything** in the zip into `<game folder>`, next to `BrownDust II.exe`:

   ```text
   <game folder>\
   ├─ BrownDust II.exe
   ├─ BrownDust II_Data\
   ├─ BepInEx\              ← new
   │  └─ core\
   ├─ winhttp.dll           ← new
   ├─ doorstop_config.ini   ← new
   └─ changelog.txt         ← new
   ```

4. Start the game once, wait for the title screen, then quit. BepInEx creates `BepInEx\config\`, `BepInEx\plugins\` and the log `BepInEx\LogOutput.log`; that means it works (the first start is a bit slower).
5. Open `<game folder>\BepInEx\config\BepInEx.cfg` in Notepad, find the `[Chainloader]` section and change

   ```ini
   HideManagerGameObject = false
   ```

   to

   ```ini
   HideManagerGameObject = true
   ```

   **This is required**: the current game build removes BepInEx's manager object on the first frame; without this setting the plugin loads but never does anything.

#### C. Add the plugin DLL

> Shortcut: with the game closed, double-click `install-plugin.cmd` in the terminal folder. It does all of A–C (finds the game folder, installs the bundled BepInEx if it is missing, backs up an older plugin, changes only the two settings it needs).

Manually:

1. Create the folder `AccountSnapshot` in `<game folder>\BepInEx\plugins\`.
2. Copy `plugin\AccountSnapshot.dll` from the terminal folder into it:

   ```text
   <game folder>\BepInEx\plugins\AccountSnapshot\AccountSnapshot.dll
   ```

   There must be only one `AccountSnapshot.dll` under `plugins`; delete older copies first.
3. Tell the plugin to write snapshots into the terminal folder: create (or open) `<game folder>\BepInEx\config\local.browndust.snapshot.cfg` and make sure it contains these two lines (use your own terminal folder followed by `\captures\account`):

   ```ini
   [Export]
   Directory = D:\Games\GlupyTerminal\captures\account
   ```

   If the file already has other content, change only the `Directory` line under `[Export]`. Without it, snapshots go to `<game folder>\AccountSnapshots` and the terminal can't see them.

## Everyday use

- With both open, the terminal asks the plugin to refresh the snapshot whenever you switch to the terminal window; you can also click "⟳ 手动快照" (manual snapshot) in the status bar.
- The terminal's one-click buttons only sync plans to the in-game assistant. Anything that changes game data (equipping, upgrading, dismantling…) needs one more click in the F10 panel or a confirmation dialog in game (except the daily routine, trade / map runs and Soul Wager auto play, which start right away). **Dismantling cannot be undone; check the list before confirming.**
- One-click daily: press **F7** in game, or start it from the F10 "日常" tab or the terminal's Daily page.
- Plugin options can be changed on the terminal's Mod settings page; they apply on the next game start.
- When the game loses its connection and shows a "restart the game" window, every automated routine stops at once and the window is left for you. Nothing resumes by itself after you log in again; press start when you want it.

### Trade and map runs (in testing)

Both are still being tested and have only run on the author's own account so far. Watch the first run to the end, press "停止" (stop) if something looks wrong, and report it from the Feedback page.

- **Starting**: log in, stand on a map where you can walk, then press "开始跑商" on the terminal's 跑商 page or the same button in game under **F10** → "跑商". For the first minute or two after login the assistant reads the maps of each pack; starting after that gives better results.
- **On by default**: selling cooked dishes on their sell day, and "天赋熟练度满了自动升级" (upgrading a talent once its proficiency is full, which costs gold and talent books; turn it off on the same page). Haggling and buying ingredients, absorbing, cooking, stealing, repeated haggling and map runs have to be switched on by you; the trade item in the daily routine is off as well.
- **Map runs**: picks maps by the chests and ingredients still left this week, walks there, opens chests, picks up gathering spots and field items and activates waypoints, using the research, absorb, speed-up, summon and overwhelm talents. The number of maps per day follows the characters you own and the uses left, and you can set a limit. Each chest is available once per week.
- **What it spends**: gold and 天赋神药 (talent potions), both with a minimum you can set. It never touches diamonds and never pulls.
- **What it never sells**: recruitment contracts. Ingredients and other raw materials are not sold unless you turn that on.
- **Confirmation windows**: it presses "Cancel" when there is one and skips that item; it never presses OK on a window that shows a price.
- **Packs it cannot enter**: packs that are locked or whose story is unfinished are skipped.
- **Stopping**: press "停止" in the terminal or in F10; it finishes the current action first. A normal run ends at 奇幻广场 (pack 3009).

### Soul Wager auto play

Off by default; you have to start it yourself every time you open the game.

- **Starting**: keep the terminal open (in the tray is fine), log in to the game and wait a few seconds (the first time, the assistant exports the Soul Wager data tables from your own game). Stand on a normal map where you can walk, or be in the main menu or in Soul Wager, then press "开始自动打" on the terminal's Soul Wager page, or the same button in game under **F10** → "日常". Unlike the other one-click buttons it starts right away, without another confirmation in game.
- **What it does**: goes to the Soul Wager lobby and plays the current season's uncleared gates in order. When a run is out of lives or can no longer catch up, it gives that run up and starts over, until every gate is cleared or your run limit is reached. Battles are really played by the game, and the game reports the results itself.
- **One gate only ("指定大关")**: pick a gate and press "只打第 N 大关"; it stops after one clear. Gates you have already cleared can be picked; locked ones cannot until the gate before them is cleared.
- **Replay from the start ("从头重打")**: clears every gate once more from gate 1 on, then stops. Progress is saved: after stopping, closing the game or losing the connection, press "接着从头重打" to carry on, or "重新从第 1 大关开始" to start again from gate 1. A new season discards the old progress.
- **Those two are greyed out or missing**: the assistant does not know yet which gates you have cleared this season. Open the Soul Wager lobby once and they become available.
- **Rewards for replays**: the clear reward is given only once per gate, so replays earn none. The weekly missions say battles on any board count, so replays should count too, but this has not been confirmed.
- **Stopping**: press "停止" in the terminal or in F10; the current battle is finished by the game first. Don't click around in Soul Wager while it plays: it stops as soon as you do. It also stops, tells you why and does not retry when the server refuses a request, the gold doesn't add up or an unknown popup appears.
- **What it spends**: only the Soul Wager gold handed out within the run (buying, upgrading, refreshing). Your account's currencies, stamina and gear are not touched.
- **A run you started by hand** is never given up silently: it stops first and asks whether to continue that run or give it up and start over. The same goes for any open run in a gate other than the one to be played, including runs auto play started itself; press "先不打" to leave it alone.
- **Clear rates**: the rates on the page ("几成", tenths) come from a simulator, not from real games. The simulation uses one fixed set of costume upgrade levels; with yours, the real rate will be higher or lower.

## Upgrading

**From 0.0.5 on the terminal updates itself** (on by default; switch to notify-only or off under Settings → 自动更新 / Auto update). It checks this repository's Releases periodically and verifies the SHA-256 of every download. The update is installed automatically when the terminal sits in the tray and the game is closed, when you quit from the tray, or the next time you open the terminal; the status bar also offers a "重启更新" (restart to update) button. The in-game plugin `AccountSnapshot.dll` shipped with the new version is swapped into the game automatically (after the game closes if it is running; the old plugin is backed up to `captures\backup\`). From 0.1.1 the terminal also checks the game every time it starts: missing BepInEx or plugin is installed, and a plugin older than the one the terminal ships is replaced (a newer one is left alone), so extracting a release over the folder by hand no longer needs a separate plugin install. Replaced files are backed up to `captures\update\backup\`; snapshots, settings and plans in `captures\` are never touched.

0.0.4 and older have no auto update yet; upgrade those once by hand:

1. Close the game and quit the terminal from the tray.
2. Download the new `GlupyTerminal-win-x64.zip` from [Releases](https://github.com/YuuseiP/GlupyTerminal/releases/latest) and extract it over your existing terminal folder (snapshots, settings and plans in `captures\` aren't in the package, so they are kept).
3. Open the terminal: from 0.1.1 it swaps the new plugin into the game by itself (after the game closes if it is running; the old one is backed up first), so `install-plugin.cmd` is no longer needed.
4. Open the terminal and the game; the version at the bottom of the terminal sidebar and in the F10 panel footer should both show the new version. Your daily switches, options and order are kept.

## After a game update

The plugin has a version guard: when the game client changes, it disables F7 / F10 / F11 and snapshots and shows a popup (you can keep playing normally). Wait for a GlupyTerminal release that supports the new client. With auto update on (default from 0.0.5), the terminal checks every 30 minutes while the plugin is disabled, downloads the release as soon as it is out and swaps the new plugin in once the game is closed — nothing to do by hand. Without auto update, replace `AccountSnapshot.dll` as in [adding the plugin by hand](#c-add-the-plugin-dll) (or re-run `install-plugin.cmd`).

## Uninstall

1. Plugin only: delete `<game folder>\BepInEx\plugins\AccountSnapshot\` and, in `<game folder>\BepInEx\config\`, `local.browndust.snapshot.cfg` and `local.browndust.netproxy.cfg`.
2. BepInEx too: also delete `BepInEx\`, `winhttp.dll`, `doorstop_config.ini` and `changelog.txt` from `<game folder>` (any other BepInEx mods stop working as well).
3. The terminal: quit it from the tray, then delete its folder and `%LOCALAPPDATA%\BD2Gear` (port record and window cache).

## Troubleshooting

| Symptom | What to check |
|---|---|
| F10 does nothing | `HideManagerGameObject = true` in `BepInEx.cfg`; `AccountSnapshot` in `<game folder>\BepInEx\LogOutput.log`; if the plugin is silent, the Unity log `%USERPROFILE%\AppData\LocalLow\Gamfs\BrownDust II\Player.log` |
| Status bar says "游戏内助手没装上" (assistant not installed) or "没找到游戏目录" (game folder not found) | Hover over it for the reason, or see the "游戏内助手" row under Settings → 自动更新. Game folder not found: start the game once and close it; BepInEx 6 installed: switch to BepInEx 5.4.22; damaged package files: download the release again. You can also follow [Manual BepInEx and plugin install](#manual-bepinex-and-plugin-install-optional) |
| Popup "游戏客户端已经更新…还没有适配" (client updated, not supported yet) | See [After a game update](#after-a-game-update) |
| Assistant connection never turns green / no snapshots | Within about 10 seconds of starting, the terminal points `Directory` in `local.browndust.snapshot.cfg` at its own `captures\account`; if the status bar says to restart the game, close the game and start it again. Still stuck: run `install-plugin.cmd -Check` |
| Blank terminal window | Install the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) |
| Guides / panels never update, "没找到 node" | From 0.0.6: check that `runtime\node\node.exe` is still in the terminal folder (re-extract the release if antivirus removed it). 0.0.5 and older: install [Node.js](https://nodejs.org/) LTS (the official installer's default location is fine). If the terminal was already open when Node.js was installed (tray included), right-click the tray icon → 退出 (Quit) and open it again: 0.0.5 and older only see the environment from when they started, and opening the exe again just brings back the running one. Later versions look for node again before every sync, so pressing 「立即同步」 (Sync now) on the 配队 · 选轴 page is enough |
| "开始自动打" (start auto play) on the Soul Wager page is greyed out | The reason is shown next to the button. "缺魂之盘的决策程序": `runtime\soul\soul-decide.exe` was most likely removed by antivirus; re-extract the release or add the terminal folder to the exclusions. "还没有魂之盘的数据表": log in to the game and wait a few seconds |
| Port 4173 in use | The terminal switches ports automatically; the actual port is in `%LOCALAPPDATA%\BD2Gear\port.txt` |

## Reporting a problem

If your issue isn't listed above, use the terminal's built-in Feedback page:

1. Open "系统 → 问题反馈" (System → Feedback) in the sidebar, or "反馈问题" in the status bar. Pick a category and describe what happened.
2. Press "开始记录" (Start recording), reproduce the problem in the game, then come back and press "结束并打包" (Stop and pack). "直接打包（不录）" packs without recording.
3. Press "在 GitHub 提交反馈" (Submit on GitHub): your browser opens a prefilled issue and Explorer selects the zip; drag the zip into the issue box and submit. Without a GitHub account, email the zip to **y2457136@163.com** ("用邮件发送" fills in the subject and text; with webmail use "复制邮箱地址" / "复制文字版" and attach the zip yourself).

The zip is saved to `<terminal folder>\captures\feedback\` (last 10 kept). It holds the plugin and Unity logs written while recording, the terminal log, assistant status files, BepInEx configs, page errors and environment info (Windows / .NET / Node.js / game and plugin versions). User name, PC name, profile paths, tokens and emails are removed; **the account snapshot is not included** unless you tick "附上账号快照" (attach account snapshot). You can unzip and check it before sending.

## Data and privacy

- Snapshots, plans and settings stay on your PC in the terminal's `captures\` folder. The project **uploads no account data** and has no analytics or telemetry. Feedback zips also stay on your PC; the terminal never sends them, you decide whether and where to share them.
- The terminal reads public content from the [GameKee BD2 wiki](https://www.gamekee.com/zsca2/) (guides, tiers, panels) and [BD2 DB](https://browndust2-db.souseha.com/) (character and gear art, cached locally).
- The plugin runs inside the game and only uses the game's own functions and connections. It includes an option to route the game's connections through a local proxy, which is off by default.

## Building from source

You need [PowerShell 7](https://github.com/PowerShell/PowerShell), the .NET Framework 4 compiler that ships with Windows (`csc.exe`) and an installed copy of the game (the plugin compiles against the game's assemblies).

```powershell
pwsh -File tools/build-app.ps1 -PublicIcon                  # build 格鲁菲终端.exe (WebView2 DLLs are in tools/app/runtime)
pwsh -File tools/snapshot.ps1 -Action Build                 # build the plugin to captures/build/AccountSnapshot.dll (supported client builds only)
pwsh -File tools/install-plugin.ps1                         # install the built plugin into the game (game closed)
node tools/selftest.mjs --quiet                             # self-test
pwsh -File tools/package-release.ps1                        # build the release zip into dist/ (also needs the .NET SDK to compile the Soul Wager decision program in tools/soul)
pwsh -File tools/sandbox/sandbox-test.ps1 -Zip dist/GlupyTerminal-win-x64.zip -WithSave -Keep   # install test in Windows Sandbox (a fresh Windows), with the game and its login state
```

Both the terminal and the plugin are limited to C# 5 (the compiler bundled with .NET Framework 4). The plugin calls obfuscated game functions; after a major game update they must be re-checked (`tools/check-obf-names.ps1`).

## License and notices

- The source code in this repository is released under the [MIT License](LICENSE).
- The MIT License only covers code written for this project. It does **not** cover third-party components, community data, game content or the program icon illustration; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for the bundled WebView2 SDK and Montserrat font and for the data sources (GameKee, BD2 DB).
- BD2 / Brown Dust 2 and all in-game names, images and text belong to NEOWIZ, GAMFS N and other rights holders. This is an unofficial fan project, not affiliated with or endorsed by them.
- See [DISCLAIMER.md](DISCLAIMER.md) for risks and limitation of liability. Rights holders with concerns can reach out via [Issues](https://github.com/YuuseiP/GlupyTerminal/issues).
