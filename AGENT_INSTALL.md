# GlupyTerminal (格鲁菲终端) — install guide for AI agents

For GlupyTerminal 0.4.0, verify game client 2.42.10 and assistant 0.1.39 after installation.

You are an AI agent asked to install **GlupyTerminal** for a user on Windows, from a bare machine to a working setup: environment, terminal, in-game plugin, shortcuts, first start and a check that data sync works. Follow the steps in order. Talk to the user **in their own language** (most users speak Chinese). Human-facing docs: [README.md](README.md) (Chinese), [README.en.md](README.en.md) (English).

What ends up on the machine:

| Part | Where | Needed for |
|---|---|---|
| The terminal (`格鲁菲终端.exe`, portable folder) | install folder, default `%USERPROFILE%\GlupyTerminal` | everything; it only listens on `127.0.0.1` |
| Portable Node.js (`runtime\node\node.exe`) | inside the install folder, shipped in the release zip since 0.0.6 | syncing guides, graduation panels and the art cache. **Nothing to install**: the terminal uses this copy first and only falls back to a system Node.js if it is missing |
| WebView2 Runtime | system-wide | the terminal window (Windows 11 has it) |
| BepInEx 5.4.22 x64 | game folder | loading the plugin |
| In-game plugin `AccountSnapshot.dll` | `<game>\BepInEx\plugins\AccountSnapshot\` | F10 assistant, snapshots, F7 daily run, F11 fishing |
| Shortcuts | Desktop and Start menu; optionally Startup | starting the terminal (with or without the game) |

The flow: **1** preflight (read only) → **2** one consent for the whole plan → **3** WebView2 → **4** close an old terminal → **5** download and verify the terminal → **6** BepInEx and plugin → **7** shortcuts → **8** first start and data-sync check → **9** the user's in-game part → **10** report.

## Ground rules

1. **Informed consent first, once.** Step 2 shows the user the whole plan (disclaimer, every download with its source and size, every change) and asks once. That one yes covers everything in the plan. Ask again only for things outside it: a different folder, enabling a disabled BepInEx, deleting anything, uninstalling.
2. **Never install the plugin while the game is running, and never kill the game.** If `Get-Process 'BrownDust II'` finds it, ask the user to close the game; do the steps that do not need it closed (3, 5, 7) meanwhile.
3. **Touch only**: the install folder; the shortcuts listed in step 7; WebView2 through its official installer (Node.js only in the fallback of step 3); inside the game folder only BepInEx's own files (when installing it), `BepInEx\plugins\AccountSnapshot\`, the key `[Chainloader] HideManagerGameObject` in `BepInEx\config\BepInEx.cfg` and the key `[Export] Directory` in `BepInEx\config\local.browndust.snapshot.cfg`. Never delete or edit the user's other mods or configs. `tools\install-plugin.ps1` already keeps to these limits; use it instead of editing by hand.
4. **Never click security prompts for the user.** UAC ("Do you want to allow this app to make changes?") appears when WebView2 installs system-wide, and SmartScreen may appear on first start. Say beforehand what will pop up and that the user clicks it. No administrator shell is needed.
5. **Shell state does not carry over.** Many agent shells forget variables between calls, so every block below is self-contained and starts by setting `$dir` (the install folder). If the user chose another folder, change that first line in every block.
6. Commands work in Windows PowerShell 5.1 (`powershell`) and PowerShell 7 (`pwsh`). Run them inline. If you save them to a `.ps1` for Windows PowerShell 5.1, save it as UTF-8 **with BOM**, or the Chinese file names break.

## Step 1 — Preflight (changes nothing)

```powershell
$dir = Join-Path $env:USERPROFILE 'GlupyTerminal'   # proposed install folder
# node.exe search order used by the terminal itself: this shell's PATH, then the fresh machine/user PATH from the registry, then common install folders
function Find-NodeExe {
    $dirs = @()
    foreach ($t in 'Process', 'Machine', 'User') {
        $p = [Environment]::GetEnvironmentVariable('PATH', $t); if ($p) { $dirs += $p.Split(';') }
        $s = [Environment]::GetEnvironmentVariable('NVM_SYMLINK', $t); if ($s) { $dirs += $s }
    }
    foreach ($n in 'ProgramW6432', 'ProgramFiles', 'ProgramFiles(x86)') { $v = [Environment]::GetEnvironmentVariable($n); if ($v) { $dirs += (Join-Path $v 'nodejs') } }
    $dirs += (Join-Path $env:LOCALAPPDATA 'Programs\nodejs'), (Join-Path $env:USERPROFILE 'scoop\apps\nodejs-lts\current'), (Join-Path $env:USERPROFILE 'scoop\apps\nodejs\current')
    foreach ($d in $dirs) { try { $d = [Environment]::ExpandEnvironmentVariables($d.Trim().Trim('"')); if ($d -and (Test-Path -LiteralPath (Join-Path $d 'node.exe') -PathType Leaf)) { return (Join-Path $d 'node.exe') } } catch { } }
}
$r = [ordered]@{}
$r['Windows'] = (Get-CimInstance Win32_OperatingSystem).Caption + ' ' + [Environment]::OSVersion.Version
$r['64-bit'] = [Environment]::Is64BitOperatingSystem
$r['PowerShell'] = $PSVersionTable.PSVersion.ToString()
$r['winget'] = [bool](Get-Command winget -ErrorAction SilentlyContinue)
$node = Find-NodeExe
$r['Node.js'] = if ($node) { [string](& $node --version) + ' at ' + $node } else { 'missing' }
$r['node on this shell PATH'] = [bool](Get-Command node -ErrorAction SilentlyContinue)
$wv = @('HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}') | ForEach-Object { (Get-ItemProperty -LiteralPath $_ -ErrorAction SilentlyContinue).pv } | Where-Object { $_ -and $_ -ne '0.0.0.0' } | Select-Object -First 1
$r['WebView2'] = if ($wv) { $wv } else { 'missing' }
$net = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
$r['.NET Framework 4.6.2+'] = [bool]($net -ge 394802)
$game = Get-ChildItem 'HKCU:\SOFTWARE\Neowiz\BrownDust2Starter' -ErrorAction SilentlyContinue | ForEach-Object { (Get-ItemProperty -LiteralPath $_.PSPath).path } | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'BrownDust II.exe')) } | Select-Object -First 1
$r['Game folder'] = if ($game) { $game } else { 'not found in the launcher registry (install-plugin.ps1 also searches default folders)' }
$r['Game running'] = [bool](Get-Process 'BrownDust II' -ErrorAction SilentlyContinue)
$running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*\格鲁菲终端.exe' } | Select-Object -First 1
$r['Terminal running'] = if ($running) { $running.Path } else { 'no' }
$found = @()
if ($running) { $found += Split-Path -Parent $running.Path }
if ($game) { $cfg = Join-Path $game 'BepInEx\config\local.browndust.snapshot.cfg'; if (Test-Path -LiteralPath $cfg) { $line = Select-String -LiteralPath $cfg -Pattern '^\s*Directory\s*=\s*(.+)$' | Select-Object -First 1; if ($line) { $found += Split-Path -Parent (Split-Path -Parent $line.Matches[0].Groups[1].Value.Trim()) } } }
$found += $dir
$found = @($found | Where-Object { Test-Path -LiteralPath (Join-Path $_ '格鲁菲终端.exe') } | Select-Object -Unique | ForEach-Object { if (Test-Path -LiteralPath (Join-Path $_ '.git')) { $_ + ' (source checkout)' } else { $_ } })
$r['Existing install'] = if ($found) { $found -join ' | ' } else { 'none' }
try { $r['Latest release'] = (Invoke-RestMethod 'https://api.github.com/repos/YuuseiP/GlupyTerminal/releases/latest' -UseBasicParsing -TimeoutSec 20).tag_name } catch { $r['Latest release'] = 'GitHub unreachable: ' + $_.Exception.Message }
$r.GetEnumerator() | ForEach-Object { '{0}: {1}' -f $_.Key, $_.Value }
```

Decide from the output:

| Output | Meaning |
|---|---|
| `64-bit: False` | Unsupported. Tell the user and stop |
| `.NET Framework 4.6.2+: False` | Very old Windows 10. Ask the user to run Windows Update first; stop |
| `Existing install: <folder>` | This is an update. Use that folder as `$dir` in every block. `<folder>\captures\` holds the user's snapshots, plans and settings: never delete it. Terminal 0.0.5 and newer update themselves (Settings → 自动更新); re-running this guide is still safe. Several folders: ask the user which one they use |
| `… (source checkout)` | A developer's git checkout, not a release install. Do not copy a release over it; ask the user, and normally pick a separate folder |
| `Node.js: …` (any value, including `missing`) | Informational only. Releases 0.0.6+ bring their own `runtime\node\node.exe`; do **not** install Node.js. The step-3 fallback is only for the rare case that file is missing after step 5 |
| `WebView2: missing` | Step 3 installs it |
| `Terminal running: <path>` | Step 4 |
| `Game running: True` | The plugin step (6) has to wait until the user closes the game |
| `Latest release: GitHub unreachable …` | Network problem. Retry once; if it still fails, ask the user to download `GlupyTerminal-win-x64.zip` and `GlupyTerminal-win-x64.zip.sha256` from https://github.com/YuuseiP/GlupyTerminal/releases/latest in their browser, tell you where they are, and in step 5 use those files instead of downloading |

Install folder: default `%USERPROFILE%\GlupyTerminal`; take the user's choice if they name one. Avoid `C:\Program Files` and other folders that need administrator rights. The folder must stay where it is afterwards (the plugin writes snapshots into it).

## Step 2 — One consent for the whole plan

Write the plan with only the items that apply, in the user's language, and wait for a yes. A Chinese template:

> 格鲁菲终端是非官方工具，游戏内助手会自动操作游戏，可能违反游戏服务条款，有被处罚的风险（详见 https://github.com/YuuseiP/GlupyTerminal/blob/main/DISCLAIMER.md ）。我准备这样装：
> 1. 安装 WebView2 运行时（微软官方，终端窗口要用；安装器约 2 MB，安装时再从微软下载运行时本体）。可能也会弹一次授权。
> 2. 下载格鲁菲终端 vX.Y.Z（约 40 MB，GitHub，里面自带同步攻略用的 Node.js，不用另装），核对 SHA-256 后放到 `C:\Users\…\GlupyTerminal`。
> 3. 往游戏目录装 BepInEx 5.4.22（终端包里自带的官方原版，不用另外下载）和助手插件；游戏需要先关掉。
> 4. 在桌面和开始菜单建快捷方式：「格鲁菲终端」和「格鲁菲终端 + 启动游戏」。
> 5. 可选：开机时自动把终端启动到托盘（F10 助手和自动更新一直可用）。要不要？
>
> 可以开始吗？想换安装位置或者不要某一项，直接告诉我。

## Step 3 — Environment: WebView2 (Node.js only as a fallback)

Skip what step 1 reported as fine. WebView2 is below.

**Node.js — normally skip.** The release brings `runtime\node\node.exe`. Install a system Node.js only if, after step 5, `Test-Path (Join-Path $dir 'runtime\node\node.exe')` is `False` (antivirus removed it, or an old release older than 0.0.6 was used) and re-extracting the zip does not bring it back. Then, with the user's consent (one UAC prompt):

```powershell
winget install --id OpenJS.NodeJS.LTS -e --source winget --accept-package-agreements --accept-source-agreements
```

**Without winget, or if winget fails**: the official installer, checksum-verified. `$kind = 'msi'` asks for UAC once. Use `$kind = 'zip'` if the user has no administrator rights or declines UAC; it unpacks to `%LOCALAPPDATA%\Programs\nodejs` and adds that to the user `Path`. In mainland China, if nodejs.org is slow, set `$base = 'https://npmmirror.com/mirrors/node'`; the checksum still comes from nodejs.org when it can be reached.

```powershell
$kind = 'msi'                       # or 'zip' (no administrator rights needed)
$base = 'https://nodejs.org/dist'   # or 'https://npmmirror.com/mirrors/node'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$v = ((Invoke-RestMethod "$base/index.json" -UseBasicParsing) | Where-Object { $_.lts } | Select-Object -First 1).version
$name = if ($kind -eq 'msi') { "node-$v-x64.msi" } else { "node-$v-win-x64.zip" }
$file = Join-Path $env:TEMP $name
$sums = Join-Path $env:TEMP "node-$v-SHASUMS256.txt"
Invoke-WebRequest "$base/$v/$name" -OutFile $file -UseBasicParsing
try { Invoke-WebRequest "https://nodejs.org/dist/$v/SHASUMS256.txt" -OutFile $sums -UseBasicParsing -TimeoutSec 30 } catch { Invoke-WebRequest "$base/$v/SHASUMS256.txt" -OutFile $sums -UseBasicParsing }
$want = ((Get-Content -LiteralPath $sums | Where-Object { $_ -match ('\s' + [regex]::Escape($name) + '$') }) -split '\s+')[0]
if (-not $want -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $want) { Remove-Item -LiteralPath $file; throw "SHA-256 of $name does not match: download again" }
if ($kind -eq 'msi') {
    $p = Start-Process msiexec.exe -ArgumentList "/i `"$file`" /passive /norestart" -Wait -PassThru
    "msiexec exit code $($p.ExitCode)   (0 or 3010 = installed, 1602 or 1223 = the UAC prompt was declined)"
} else {
    $dest = Join-Path $env:LOCALAPPDATA 'Programs\nodejs'
    $tmp = Join-Path $env:TEMP "node-$v-unpack"
    Expand-Archive -LiteralPath $file -DestinationPath $tmp -Force
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -Path (Join-Path $tmp "node-$v-win-x64\*") -Destination $dest -Recurse -Force
    Remove-Item -LiteralPath $tmp -Recurse -Force
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    if (-not (@($userPath -split ';') -contains $dest)) { [Environment]::SetEnvironmentVariable('Path', ((@($dest) + @($userPath -split ';' | Where-Object { $_ })) -join ';'), 'User') }
    "unpacked Node.js $v to $dest"
}
Remove-Item -LiteralPath $file, $sums -ErrorAction SilentlyContinue
```

**WebView2** (only if missing):

```powershell
winget install --id Microsoft.EdgeWebView2Runtime -e --source winget --accept-package-agreements --accept-source-agreements
```

Without winget: the official Evergreen bootstrapper, signature-checked.

```powershell
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$setup = Join-Path $env:TEMP 'MicrosoftEdgeWebview2Setup.exe'
Invoke-WebRequest 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $setup -UseBasicParsing
$sig = Get-AuthenticodeSignature -LiteralPath $setup
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notlike '*O=Microsoft Corporation*') { throw 'WebView2 setup is not signed by Microsoft' }
Start-Process $setup -ArgumentList '/silent /install' -Wait
```

**Verify the fallback** (only if you installed Node.js; a fresh `Path` from the registry, this shell may be older than the install):

```powershell
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$v = [string](node --version)
if ($v -match '^v(\d+)\.' -and [int]$Matches[1] -ge 18) { "Node.js $v OK" } else { "Node.js missing or older than 18: '$v'" }
```

A fallback Node.js can stay wherever its installer put it; nothing is copied into the terminal folder.

## Step 4 — Close a running terminal

Only if step 1 reported `Terminal running`. Files cannot be replaced while it runs, and an old terminal (0.0.5 and older) still needs a system Node.js. Opening the exe again only brings back the running instance; it does not restart it.

Ask the user: *in the notification area (bottom-right of the taskbar), right-click the 格鲁菲终端 icon → 「退出（停止 F10 助手服务）」*. Then wait until no process from the install folder is left (on quit the terminal may finish a downloaded update first):

```powershell
$dir = Join-Path $env:USERPROFILE 'GlupyTerminal'
for ($i = 0; $i -lt 60; $i++) {
    $left = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($dir + '\', [StringComparison]::OrdinalIgnoreCase) }
    if (-not $left) { break }
    Start-Sleep -Seconds 2
}
if ($left) { 'still running: ' + (($left | ForEach-Object { $_.Path }) -join ', ') } else { 'terminal closed' }
```

If the user prefers, with their OK you may end it with `Stop-Process` instead.

## Step 5 — Download, verify and copy the terminal

```powershell
$dir = Join-Path $env:USERPROFILE 'GlupyTerminal'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$work = Join-Path $env:TEMP ('GlupyTerminal-setup-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $work | Out-Null
$url = 'https://github.com/YuuseiP/GlupyTerminal/releases/latest/download/GlupyTerminal-win-x64.zip'
$zip = Join-Path $work 'GlupyTerminal-win-x64.zip'
Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing                     # or Copy-Item the user's own download
Invoke-WebRequest -Uri ($url + '.sha256') -OutFile ($zip + '.sha256') -UseBasicParsing
$want = ((Get-Content -LiteralPath ($zip + '.sha256') -TotalCount 1) -split '\s+')[0]
$have = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
if ($have -ne $want) { throw "SHA-256 mismatch ($have, expected $want): download again" }
Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $work 'unpacked') -Force
robocopy (Join-Path $work 'unpacked\GlupyTerminal') $dir /E /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "copy failed (robocopy exit code $LASTEXITCODE): is the terminal still running?" }
Get-ChildItem -LiteralPath $dir -Recurse -File | Where-Object { $_.FullName -notlike (Join-Path $dir 'captures\*') } | Unblock-File
Remove-Item -LiteralPath $work -Recurse -Force
$exe = Get-Item -LiteralPath (Join-Path $dir '格鲁菲终端.exe')
'installed ' + $exe.FullName + ' version ' + $exe.VersionInfo.ProductVersion
```

The copy merges into an existing folder and never touches `captures\`. `Unblock-File` removes the "downloaded from the internet" mark, so Windows does not block the DLLs and SmartScreen usually stays quiet.

## Step 6 — BepInEx and the plugin

From 0.1.1 the terminal does this step by itself at every start (it installs the bundled BepInEx 5.4.22 and the plugin when they are missing, with the same limits as rule 3, and waits for the game to close). Running `install-plugin.ps1` here is still recommended: you see the result at once and can pass `-GameDir` when the folder is not found. It also uses the bundled BepInEx zip, so nothing is downloaded.

The game must be closed (rule 2). First a check that changes nothing:

```powershell
$dir = Join-Path $env:USERPROFILE 'GlupyTerminal'
$ps = if (Get-Command pwsh -ErrorAction SilentlyContinue) { 'pwsh' } else { 'powershell' }
& $ps -NoProfile -ExecutionPolicy Bypass -File (Join-Path $dir 'tools\install-plugin.ps1') -Check
```

| Output | What to do |
|---|---|
| `[X] 找不到游戏目录…` (game folder not found) | Ask the user for the folder that contains `BrownDust II.exe`; add `-GameDir "<folder>"` to both commands |
| `[!] BepInEx 没装…` (BepInEx missing) | The install below puts in the bundled BepInEx 5.4.22 (it is in the plan) |
| `[X] 检测到 BepInEx 6…` | Unsupported; only BepInEx 5.4.x x64 works. Tell the user and stop this step |
| `[!] doorstop_config.ini 里 enabled=false` | BepInEx is switched off, maybe on purpose. Ask before setting it to `true` |
| `[!] 游戏正开着…` | Ask the user to close the game, then continue |
| Other `[!]` lines | The install below fixes them |

Then install:

```powershell
$dir = Join-Path $env:USERPROFILE 'GlupyTerminal'
$ps = if (Get-Command pwsh -ErrorAction SilentlyContinue) { 'pwsh' } else { 'powershell' }
& $ps -NoProfile -ExecutionPolicy Bypass -File (Join-Path $dir 'tools\install-plugin.ps1')   # uses runtime\bepinex\ when BepInEx is missing; -InstallBepInEx would download it instead (only for older packages)
"exit code $LASTEXITCODE"
```

Exit codes: `0` success, `1` game folder not found, `2` BepInEx missing / BepInEx 6 / bundled zip damaged / download failed, `3` game running, `4` plugin DLL missing, `5` copy or write failed. On `0` the script has:

- set `HideManagerGameObject = true` in `BepInEx\config\BepInEx.cfg` (the current game build needs it);
- copied `plugin\AccountSnapshot.dll` to `<game>\BepInEx\plugins\AccountSnapshot\` (an older copy is backed up to `$dir\captures\backup\`);
- set `[Export] Directory = $dir\captures\account` in `<game>\BepInEx\config\local.browndust.snapshot.cfg`.

If BepInEx was installed just now, its `config` folder and log appear after the first game start; that is expected.

## Step 7 — Shortcuts

Desktop and Start menu get **格鲁菲终端** (the terminal) and **格鲁菲终端 + 启动游戏** (the terminal plus the official game launcher). Existing shortcuts with these names are updated, not duplicated. Leave out what the user declined.

```powershell
$dir = Join-Path $env:USERPROFILE 'GlupyTerminal'
$autostart = $false     # $true only if the user said yes to starting the terminal in the tray at sign-in
$exe = Join-Path $dir '格鲁菲终端.exe'
$ws = New-Object -ComObject WScript.Shell
$links = @()
foreach ($folder in [Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs')) {
    $links += @{ Path = Join-Path $folder '格鲁菲终端.lnk'; Args = '' }
    $links += @{ Path = Join-Path $folder '格鲁菲终端 + 启动游戏.lnk'; Args = '--launch-game' }
}
$startup = Join-Path ([Environment]::GetFolderPath('Startup')) '格鲁菲终端.lnk'
if ($autostart) { $links += @{ Path = $startup; Args = '--tray' } }
foreach ($l in $links) {
    $s = $ws.CreateShortcut($l.Path)
    $s.TargetPath = $exe; $s.Arguments = $l.Args; $s.WorkingDirectory = $dir
    $s.IconLocation = $exe + ',0'; $s.Description = '格鲁菲终端 GlupyTerminal'
    $s.Save()
    'shortcut: ' + $l.Path + ' ' + $l.Args
}
```

`--tray` starts the terminal hidden in the notification area: the F10 assistant, guide sync and auto update keep working without a window. To undo autostart later, delete `$startup`. Pinning to the taskbar cannot be scripted; the user can right-click the desktop shortcut → 固定到任务栏 if they want.

## Step 8 — First start and data-sync check

Start the terminal **through Explorer**: it then gets Explorer's current environment and is not tied to your shell, so it keeps running after you finish.

```powershell
$dir = Join-Path $env:USERPROFILE 'GlupyTerminal'
Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('"' + (Join-Path $dir '格鲁菲终端.exe') + '"')
$portFile = Join-Path $env:LOCALAPPDATA 'BD2Gear\port.txt'
$ping = $null
for ($i = 0; $i -lt 45 -and -not $ping; $i++) {
    Start-Sleep -Seconds 2
    $port = 4173; if (Test-Path -LiteralPath $portFile) { $port = [int](Get-Content -LiteralPath $portFile -TotalCount 1) }
    try { $ping = Invoke-RestMethod "http://127.0.0.1:$port/api/ping" -UseBasicParsing -TimeoutSec 3 } catch { }
}
if ($ping) { "terminal $($ping.appVersion) is running on port $port" } else { 'no answer after 90 s' }
```

No answer: Windows SmartScreen may be showing "Windows protected your PC" (the exe is not code-signed). Ask the user to look at the screen; if they trust it, they choose **More info → Run anyway** themselves. Then run the block again without the `Start-Process` line. A blank window means WebView2 is missing (step 3).

Then check that guide / panel sync really runs. This is what fails with "没找到 node":

```powershell
$port = 4173; $portFile = Join-Path $env:LOCALAPPDATA 'BD2Gear\port.txt'
if (Test-Path -LiteralPath $portFile) { $port = [int](Get-Content -LiteralPath $portFile -TotalCount 1) }
$base = "http://127.0.0.1:$port"
$start = Invoke-RestMethod -Method Post "$base/api/guide-sync" -UseBasicParsing -TimeoutSec 10
if (-not $start.ok -and $start.error -match 'node') { "NODE PROBLEM: $($start.error)" } else {
    for ($i = 0; $i -lt 100; $i++) { $s = Invoke-RestMethod "$base/api/guide-sync" -UseBasicParsing -TimeoutSec 10; if ($s.state -ne 'running') { break }; Start-Sleep -Seconds 3 }
    "sync state: $($s.state)  updated: $(@($s.changed).Count)  error: $($s.error)"
}
```

| Result | Meaning |
|---|---|
| `sync state: done` | The bundled Node.js works; guides and panels are synced |
| `sync state: running` (after 5 min) | First sync of a new install can take long; it continues in the background. Fine |
| `NODE PROBLEM: …` | `runtime\node\node.exe` is missing (often removed by antivirus). Re-extract it from the release zip; if it keeps disappearing, use the Node.js fallback in step 3, then close (step 4) and start the terminal again |
| `sync state: error` + network words (`fetch failed`, `ENOTFOUND`, `ETIMEDOUT`) | gamekee (the wiki) is unreachable from this network. Not an install problem; the terminal retries at every start and the user can press 「立即同步」 on the 配队 · 选轴 page |

Full sync output: `$dir\captures\logs\guide-sync.log`.

Also check the terminal's own check of the game (about 5 seconds after start):

```powershell
$a = (Invoke-RestMethod "$base/api/update" -UseBasicParsing -TimeoutSec 10).plugin
"in-game assistant: $($a.code)  $($a.message)"
```

`ok` or `installed` is fine. `running` means it waits for the game to close. `noGame` / `missing` / `error` / `bep6`: report the message to the user (step 6 covers the fixes).

## Step 9 — The user's in-game part

Ask the user to:

1. start the game with the **格鲁菲终端 + 启动游戏** shortcut (or the terminal's **▶ 启动游戏** button, or the official launcher);
2. enter the lobby and press **F10**: the assistant panel should appear.

Then verify:

```powershell
$dir = Join-Path $env:USERPROFILE 'GlupyTerminal'
. (Join-Path $dir 'tools\find-game.ps1'); $game = Find-BD2GameDir   # or $game = '<folder with BrownDust II.exe>'
Select-String -LiteralPath (Join-Path $game 'BepInEx\LogOutput.log') -Pattern 'AccountSnapshot' | Select-Object -First 5
Get-ChildItem -LiteralPath (Join-Path $dir 'captures\account') -Filter 'account-*.json' | Sort-Object LastWriteTime -Descending | Select-Object -First 1 Name, LastWriteTime
Test-Path -LiteralPath (Join-Path $dir 'captures\account\assistant-status.json')
```

Success = the plugin appears in `LogOutput.log`, a recent `account-*.json` snapshot exists, and `assistant-status.json` exists. In the terminal, the "助手连接" steps on the Overview page turn complete.

## Step 10 — Report back

A short summary in the user's language:

- install folder, and whether it was a new install or an update;
- what was installed: WebView2, BepInEx (new or already there), the plugin (where the old one was backed up, if any);
- the shortcuts created (and autostart if chosen);
- the data-sync result from step 8;
- what is left for them, if anything (start the game, F10, a pending UAC or SmartScreen prompt);
- daily use is in the README; updates install themselves (Settings → 自动更新).

## Troubleshooting

| Symptom | Fix |
|---|---|
| Guides / panels never update, "没找到 node" | From 0.0.6 the terminal uses `runtime\node\node.exe` in its own folder; it was probably removed by antivirus. Re-extract the release zip (keep `captures\`), or add the folder to the antivirus exclusions. Terminal 0.0.5 and older need a system Node.js LTS (step 3 fallback), and a terminal started before that install must be quit from the tray (step 4) and opened again |
| F10 does nothing, no `AccountSnapshot` in the log | Check `HideManagerGameObject = true`; check `doorstop_config.ini` has `enabled=true`; make sure there is only one `AccountSnapshot.dll` under `BepInEx\plugins` |
| Plugin loaded but silent | Read the Unity log `%USERPROFILE%\AppData\LocalLow\Gamfs\BrownDust II\Player.log` |
| Popup: "游戏客户端已经更新…还没有适配" | The game updated and the plugin switched itself off (the game itself is fine). A newer GlupyTerminal release is needed. From 0.0.5 the terminal's auto update (on by default, Settings → 自动更新) downloads it and swaps the new plugin into the game once the game is closed; status in `captures\update\update-state.json` and `captures\update\update.log`. On 0.0.4 or older, or with auto update off, repeat steps 4–6 when the release is out |
| No snapshots in `captures\account` | Run step 6's check again and look at `[Export] Directory` |
| Terminal window is blank | Install the WebView2 Runtime (step 3) |
| "格鲁菲终端已经在运行（在托盘里）。" | An instance is already running in the tray; use it, or quit it (step 4) before reinstalling |
| Anything else | Have the user open the terminal's 问题反馈 (Feedback) page, record the problem and pack it. The zip in `captures\feedback\` has the logs, status files and an environment report with detected causes (`report.md`). Read it before guessing |

## Uninstall (only when the user asks)

Quit the terminal first (step 4). Then, with `$dir` and `$game` set as in step 9:

```powershell
Remove-Item -Recurse -Force (Join-Path $game 'BepInEx\plugins\AccountSnapshot')
Remove-Item -Force (Join-Path $game 'BepInEx\config\local.browndust.snapshot.cfg'), (Join-Path $game 'BepInEx\config\local.browndust.netproxy.cfg') -ErrorAction SilentlyContinue
foreach ($folder in [Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Startup')) {
    Remove-Item -LiteralPath (Join-Path $folder '格鲁菲终端.lnk'), (Join-Path $folder '格鲁菲终端 + 启动游戏.lnk') -ErrorAction SilentlyContinue
}
```

Each of these needs its own confirmation, because they remove more:

- deleting `$dir` removes the terminal **and all of its local data** (snapshots, plans, settings in `captures\`); `%LOCALAPPDATA%\BD2Gear` only holds the port and window cache;
- removing BepInEx (`BepInEx\`, `winhttp.dll`, `doorstop_config.ini`, `changelog.txt` in the game folder) also disables any other BepInEx mods the user has;
- Node.js and WebView2 may be used by other programs; leave them unless the user asks (Windows Settings → Apps).
