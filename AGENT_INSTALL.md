# GlupyTerminal (格鲁菲终端) — install guide for AI agents

You are an AI agent asked to install **GlupyTerminal** for a user on Windows. Follow the steps below in order. Talk to the user **in their own language** (most users speak Chinese). Human-facing docs: [README.md](README.md) (Chinese), [README.en.md](README.en.md) (English).

What gets installed:

- **The terminal**: a portable folder with `格鲁菲终端.exe` (a desktop app; it only listens on `127.0.0.1`).
- **The in-game plugin** `AccountSnapshot.dll`: a BepInEx 5 plugin copied into the game folder.
- **BepInEx 5.4.22 x64** (the mod loader), only if it is not installed yet and the user agrees.

## Ground rules

1. **Get informed consent first.** Before installing anything, tell the user in one or two sentences: this is an unofficial tool; the plugin automates the game, which may violate the game's Terms of Service and can get the account penalized ([DISCLAIMER.md](DISCLAIMER.md)). Continue only if they agree.
2. **Never install while the game is running, and never kill the game yourself.** If `Get-Process 'BrownDust II'` finds it, ask the user to close the game and wait for them.
3. **Ask before every download** (the release zip, BepInEx, Node.js, WebView2): say what, from where, roughly how big.
4. **Touch only these places**: the install folder; inside the game folder only `BepInEx\plugins\AccountSnapshot\`, the key `[Chainloader] HideManagerGameObject` in `BepInEx\config\BepInEx.cfg`, the key `[Export] Directory` in `BepInEx\config\local.browndust.snapshot.cfg`, and the BepInEx files themselves when installing BepInEx with consent. Do not delete or edit the user's other mods or configs. `tools\install-plugin.ps1` already follows these limits; prefer it over manual edits.
5. **Do not bypass security prompts for the user** (SmartScreen, UAC). Explain what they will see and let them decide. Administrator rights are not needed.
6. Use Windows PowerShell 5.1 (`powershell`) or PowerShell 7 (`pwsh`); the commands below work in both.

## Step 1 — Preflight

```powershell
[Environment]::Is64BitOperatingSystem      # must be True
Get-Process 'BrownDust II' -ErrorAction SilentlyContinue   # must return nothing (game closed)
```

Pick the install folder. Default: `$env:USERPROFILE\GlupyTerminal`; use another folder if the user names one. Avoid `C:\Program Files` and other folders that need admin rights. The folder must stay where it is afterwards (the plugin writes snapshots into it).

## Step 2 — Download and extract the release

The release asset is a zip with a top-level `GlupyTerminal\` folder.

```powershell
$parent = $env:USERPROFILE                     # parent folder; the app ends up in "$parent\GlupyTerminal"
$zip = Join-Path $env:TEMP 'GlupyTerminal-win-x64.zip'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
Invoke-WebRequest -Uri 'https://github.com/YuuseiP/GlupyTerminal/releases/latest/download/GlupyTerminal-win-x64.zip' -OutFile $zip -UseBasicParsing
Expand-Archive -LiteralPath $zip -DestinationPath $parent -Force
$dir = Join-Path $parent 'GlupyTerminal'
Get-ChildItem -LiteralPath $dir -Recurse -File | Unblock-File   # remove the "downloaded from the internet" mark
Test-Path (Join-Path $dir '格鲁菲终端.exe')                     # must be True
```

Updating an existing install: extracting over it is fine. Never delete `$dir\captures\` — it holds the user's snapshots, plans and settings.

## Step 3 — Check the environment

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "$dir\tools\install-plugin.ps1" -Check
```

This changes nothing. Read every line:

| Output | What to do |
|---|---|
| `[!] Node.js 没装…` (Node.js missing) | Recommended, not required. With the user's OK: `winget install --id OpenJS.NodeJS.LTS -e`, or send them to https://nodejs.org |
| `[!] WebView2 运行时没检测到…` (WebView2 missing) | With the user's OK: `winget install --id Microsoft.EdgeWebView2Runtime -e`, or https://developer.microsoft.com/microsoft-edge/webview2/ |
| `[X] 找不到游戏目录…` (game folder not found) | Ask the user for the folder that contains `BrownDust II.exe` and re-run with `-GameDir "<folder>"` |
| `[!] BepInEx 没装…` (BepInEx missing) | Go to step 4 with `-InstallBepInEx` (after asking) |
| `[X] 检测到 BepInEx 6…` | Unsupported. Tell the user; only BepInEx 5.4.x x64 works. Stop |
| `[!] doorstop_config.ini 里 enabled=false` | BepInEx is disabled; ask the user before setting it to `true` |
| Other `[!]` lines | Step 4 fixes them |

## Step 4 — Install BepInEx (if needed) and the plugin

The game must be closed. If BepInEx is missing, first ask: *"BepInEx 5.4.22 (x64, ~600 KB) will be downloaded from its official GitHub release and extracted into the game folder — OK?"*

```powershell
# BepInEx already installed:
powershell -NoProfile -ExecutionPolicy Bypass -File "$dir\tools\install-plugin.ps1"
# BepInEx missing (after the user agreed):
powershell -NoProfile -ExecutionPolicy Bypass -File "$dir\tools\install-plugin.ps1" -InstallBepInEx
# Add -GameDir "<folder with BrownDust II.exe>" if the game folder was not found automatically.
```

Exit codes: `0` success, `1` game folder not found, `2` BepInEx missing / BepInEx 6, `3` game running, `4` plugin DLL missing, `5` copy or write failed. On `0`, the script has:

- enabled `HideManagerGameObject = true` in `BepInEx\config\BepInEx.cfg` (required by the current game build);
- copied `plugin\AccountSnapshot.dll` to `<game>\BepInEx\plugins\AccountSnapshot\` (an older copy is backed up to `$dir\captures\backup\`);
- set `[Export] Directory = $dir\captures\account` in `<game>\BepInEx\config\local.browndust.snapshot.cfg`.

If BepInEx was installed just now, its `config` folder and log appear after the first game start; that is expected.

## Step 5 — Optional desktop shortcuts

Ask the user whether they want them.

```powershell
$desk = [Environment]::GetFolderPath('Desktop')
$ws = New-Object -ComObject WScript.Shell
$s = $ws.CreateShortcut((Join-Path $desk '格鲁菲终端.lnk')); $s.TargetPath = Join-Path $dir '格鲁菲终端.exe'; $s.WorkingDirectory = $dir; $s.Save()
$s = $ws.CreateShortcut((Join-Path $desk '格鲁菲终端 + 启动游戏.lnk')); $s.TargetPath = Join-Path $dir '格鲁菲终端.exe'; $s.Arguments = '--launch-game'; $s.WorkingDirectory = $dir; $s.Save()
```

## Step 6 — First start (the user does the in-game part)

```powershell
Start-Process (Join-Path $dir '格鲁菲终端.exe')
```

- Windows SmartScreen may say "Windows protected your PC" because the exe is not code-signed. Tell the user they can choose **More info → Run anyway** if they trust it; do not click it for them.
- Then ask the user to start the game (the terminal's **▶ 启动游戏** button or the official launcher), enter the lobby and press **F10**. The assistant panel should appear.

## Step 7 — Verify

After the user has reached the lobby:

```powershell
$game = (Get-ItemProperty 'HKCU:\SOFTWARE\Neowiz\BrownDust2Starter\*' -ErrorAction SilentlyContinue | Where-Object { $_.path -and (Test-Path (Join-Path $_.path 'BrownDust II.exe')) } | Select-Object -First 1).path
Select-String -Path (Join-Path $game 'BepInEx\LogOutput.log') -Pattern 'AccountSnapshot' | Select-Object -First 5
Get-ChildItem (Join-Path $dir 'captures\account') -Filter 'account-*.json' | Sort-Object LastWriteTime -Descending | Select-Object -First 1 Name, LastWriteTime
Test-Path (Join-Path $dir 'captures\account\assistant-status.json')
```

Success = the plugin appears in `LogOutput.log`, a recent `account-*.json` snapshot exists and `assistant-status.json` exists. In the terminal, the "助手连接" steps on the Overview page turn complete.

## Troubleshooting

| Symptom | Fix |
|---|---|
| F10 does nothing, no `AccountSnapshot` in the log | Check `HideManagerGameObject = true`; check `doorstop_config.ini` has `enabled=true`; make sure there is only one `AccountSnapshot.dll` under `BepInEx\plugins` |
| Plugin loaded but silent | Read the Unity log `%USERPROFILE%\AppData\LocalLow\Gamfs\BrownDust II\Player.log` |
| Popup: "游戏客户端已经更新…还没有适配" | The game updated and the plugin disabled itself (the game itself is fine). The user needs a newer GlupyTerminal release. From 0.0.5 the terminal's auto update (on by default, Settings → 自动更新) downloads it and swaps the new plugin into the game once the game is closed; status is in `captures\update\update-state.json` and `captures\update\update.log`. On 0.0.4 or older, or with auto update off, repeat steps 2 and 4 when the release is out |
| No snapshots in `captures\account` | Re-run `install-plugin.ps1 -Check` and check `[Export] Directory` |
| Terminal window is blank | Install the WebView2 Runtime |
| Guides / panels never update, "没找到 node" | Install Node.js LTS and restart the terminal |
| Anything else | Have the user open the terminal's "问题反馈" (Feedback) page, record the problem and pack it; the zip in `captures\feedback\` has the logs, status files and an environment report with detected causes (`report.md`). Read it before guessing |

## Uninstall (only when the user asks)

```powershell
Remove-Item -Recurse -Force (Join-Path $game 'BepInEx\plugins\AccountSnapshot')
Remove-Item -Force (Join-Path $game 'BepInEx\config\local.browndust.snapshot.cfg'), (Join-Path $game 'BepInEx\config\local.browndust.netproxy.cfg') -ErrorAction SilentlyContinue
```

Removing BepInEx itself (`BepInEx\`, `winhttp.dll`, `doorstop_config.ini`, `changelog.txt` in the game folder) also disables any other BepInEx mods the user has — confirm first. Deleting `$dir` removes the terminal and all of its local data.

## Report back to the user

Finish with a short summary in the user's language: install folder, game folder, whether BepInEx was newly installed, where the old plugin was backed up (if any), and what is left for them to do (start the game, press F10, the SmartScreen prompt). Point them to the README for daily use.
