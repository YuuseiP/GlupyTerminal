# 格鲁菲终端 · 安装游戏内助手插件（AccountSnapshot.dll）
# Windows PowerShell 5.1 / PowerShell 7 都能跑；文件存成带 BOM 的 UTF-8，PowerShell 5.1 读中文才不乱码。
#
# 做的事（游戏必须关着）：
#   1. 找到游戏目录（-GameDir 参数 → 运行中的游戏 → 官方启动器注册表 → 默认安装位置）
#   2. 检查 BepInEx 5（x64）；没装时用发布包自带的 runtime\bepinex\BepInEx_x64_5.4.22.0.zip（0.1.1 起），
#      没有自带的（从源码运行）再用 -InstallBepInEx 从 GitHub 官方 Release 下载，或用 -BepInExZip 指定已下载的 zip
#   终端 0.1.1 起启动时会自动做下面这些（Updater.cs 的 EnsureAssistant），这个脚本留给关了自动安装、或想手动装的人
#   3. BepInEx\config\BepInEx.cfg 打开 [Chainloader] HideManagerGameObject（BD2 2.40.15 起必须开，否则插件加载了也不动）
#   4. 复制 AccountSnapshot.dll 到 BepInEx\plugins\AccountSnapshot\（游戏里原来的那份先备份到 captures\backup\）
#   5. 把 BepInEx\config\local.browndust.snapshot.cfg 的 [Export] Directory 指向本终端的 captures\account（只改这一项）
#
# 用法（在终端文件夹里）：
#   powershell -ExecutionPolicy Bypass -File tools\install-plugin.ps1                   # 自动找游戏目录
#   powershell -ExecutionPolicy Bypass -File tools\install-plugin.ps1 -GameDir "D:\Neowiz\Browndust2\BrownDust2_10000002"
#   ... -InstallBepInEx          没装 BepInEx、终端又没自带时，下载安装（官方 GitHub Release，约 600 KB）
#   ... -BepInExZip <zip 路径>   用已经下载好的 BepInEx_x64_5.4.22.0.zip
#   ... -Check                   只检查、报告，不改任何文件（给 agent 先摸底用）
# 退出码：0 成功 / 1 找不到游戏 / 2 缺 BepInEx / 3 游戏开着 / 4 缺插件 DLL / 5 复制或写入失败
param(
    [string]$GameDir = '',
    [string]$Dll = '',
    [string]$BepInExZip = '',
    [switch]$InstallBepInEx,
    [switch]$Check
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'find-game.ps1')

$BepInExUrl = 'https://github.com/BepInEx/BepInEx/releases/download/v5.4.22/BepInEx_x64_5.4.22.0.zip'
$BepInExSize = 622553   # GitHub Release 上这份 zip 的字节数，下载完核对，防止下了一半
$BepInExSha = '4C149960673F0A387BA7C016C837096AB3A41309D9140F88590BB507C59EDA3F'
$bundledBep = Join-Path $root 'runtime\bepinex\BepInEx_x64_5.4.22.0.zip'   # 发布包自带（0.1.1 起）
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Say([string]$t) { Write-Host $t }
function Ok([string]$t) { Write-Host ('  [OK] ' + $t) -ForegroundColor Green }
function Warn([string]$t) { Write-Host ('  [!]  ' + $t) -ForegroundColor Yellow }
function Bad([string]$t) { Write-Host ('  [X]  ' + $t) -ForegroundColor Red }
function Stop-With([string]$t, [int]$code) { Bad $t; exit $code }

# 只改 ini / cfg 里的一个键：有就改值，没有就加在该段开头，段也没有就追加到文件末尾；其它内容原样保留
function Set-IniValue([string]$Path, [string]$Section, [string]$Key, [string]$Value) {
    $want = "$Key = $Value"
    if (-not (Test-Path -LiteralPath $Path)) {
        [IO.File]::WriteAllText($Path, "[$Section]`r`n$want`r`n", $utf8)
        return 'created'
    }
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($l in [IO.File]::ReadAllLines($Path)) { $lines.Add($l) }
    $current = ''; $header = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $t = $lines[$i].Trim()
        if ($t -match '^\[(.+)\]$') {
            $current = $Matches[1]
            if ($current -eq $Section -and $header -lt 0) { $header = $i }
            continue
        }
        if ($current -eq $Section -and $t -match ('^' + [regex]::Escape($Key) + '\s*=')) {
            if ($t -eq $want) { return 'unchanged' }
            $lines[$i] = $want
            [IO.File]::WriteAllLines($Path, $lines, $utf8)
            return 'updated'
        }
    }
    if ($header -ge 0) { $lines.Insert($header + 1, $want) }
    else {
        if ($lines.Count -gt 0 -and $lines[$lines.Count - 1].Trim() -ne '') { $lines.Add('') }
        $lines.Add("[$Section]"); $lines.Add($want)
    }
    [IO.File]::WriteAllLines($Path, $lines, $utf8)
    return 'added'
}

function Get-IniValue([string]$Path, [string]$Section, [string]$Key) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $current = ''
    foreach ($l in [IO.File]::ReadAllLines($Path)) {
        $t = $l.Trim()
        if ($t -match '^\[(.+)\]$') { $current = $Matches[1]; continue }
        if ($current -eq $Section -and $t -match ('^' + [regex]::Escape($Key) + '\s*=\s*(.*)$')) { return $Matches[1].Trim() }
    }
    return $null
}

function Test-GameRunning { return [bool](Get-Process -Name 'BrownDust II' -ErrorAction SilentlyContinue) }

Say ''
Say ('格鲁菲终端 · 助手插件安装' + $(if ($Check) { '（只检查，不改文件）' } else { '' }))
Say ('终端文件夹：' + $root)

# ---------- 环境（只报告，不影响安装） ----------
# 找 node.exe，和终端自己找的顺序一样（tools\app\LocalServer.cs 的 NodeExe）：发布包自带的 runtime\node\node.exe → 当前 PATH → 注册表里最新的系统 / 用户 PATH → 常见安装位置
function Find-NodeExe {
    $bundled = Join-Path $root 'runtime\node\node.exe'
    if (Test-Path -LiteralPath $bundled) { return $bundled }
    $dirs = New-Object System.Collections.Generic.List[string]
    foreach ($t in 'Process', 'Machine', 'User') {
        $p = [Environment]::GetEnvironmentVariable('PATH', $t); if ($p) { $dirs.AddRange([string[]]$p.Split(';')) }
        $s = [Environment]::GetEnvironmentVariable('NVM_SYMLINK', $t); if ($s) { $dirs.Add($s) }
    }
    foreach ($n in 'ProgramW6432', 'ProgramFiles', 'ProgramFiles(x86)') { $v = [Environment]::GetEnvironmentVariable($n); if ($v) { $dirs.Add((Join-Path $v 'nodejs')) } }
    $dirs.Add((Join-Path $env:LOCALAPPDATA 'Programs\nodejs'))
    $dirs.Add((Join-Path $env:USERPROFILE 'scoop\apps\nodejs-lts\current'))
    $dirs.Add((Join-Path $env:USERPROFILE 'scoop\apps\nodejs\current'))
    foreach ($d in $dirs) {
        try {
            $d = [Environment]::ExpandEnvironmentVariables($d.Trim().Trim('"'))
            if (-not $d) { continue }
            $exe = Join-Path $d 'node.exe'
            if (Test-Path -LiteralPath $exe -PathType Leaf) { return $exe }
        } catch { }
    }
    return $null
}
$nodeExe = Find-NodeExe
if (-not $nodeExe) { Warn 'Node.js 没装：终端的攻略库 / 毕业面板同步和立绘缓存要它（装 LTS 版：winget install --id OpenJS.NodeJS.LTS -e，或 https://nodejs.org ）' }
else {
    $nodeVer = [string](& $nodeExe --version 2>$null)
    if ($nodeVer -match '^v(\d+)\.' -and [int]$Matches[1] -lt 18) { Warn ('Node.js ' + $nodeVer + ' 太旧：攻略库同步要 18 以上，请装 LTS 版（' + $nodeExe + '）') }
    else { Ok ('Node.js ' + $nodeVer + '（' + $nodeExe + '）') }
}
$wv = $null
foreach ($k in 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}') {
    if (-not $wv) { $wv = (Get-ItemProperty -LiteralPath $k -ErrorAction SilentlyContinue).pv }
}
if ($wv -and $wv -ne '0.0.0.0') { Ok ('WebView2 运行时 ' + $wv) } else { Warn 'WebView2 运行时没检测到（Windows 11 一般自带）：终端窗口打不开时到 https://developer.microsoft.com/microsoft-edge/webview2/ 装 Evergreen 版' }

# ---------- 1. 游戏目录 ----------
$game = Find-BD2GameDir $GameDir
if (-not $game) {
    if ($GameDir) { Stop-With ("-GameDir 指的不是游戏目录（里面没有 BrownDust II.exe）：$GameDir") 1 }
    Stop-With '找不到游戏目录：请用 -GameDir 指定含 BrownDust II.exe 的文件夹，例如 -GameDir "D:\Neowiz\Browndust2\BrownDust2_10000002"' 1
}
Ok ('游戏目录：' + $game)
$running = Test-GameRunning
if ($running -and -not $Check) { Stop-With '游戏正开着：请先完全退出游戏（包括启动器里的游戏进程）再装' 3 }
if ($running) { Warn '游戏正开着（只检查模式照常报告；真正安装前要先退出游戏）' }

# ---------- 2. BepInEx ----------
$bepCore = Join-Path $game 'BepInEx\core\BepInEx.dll'
$hasBep = (Test-Path -LiteralPath $bepCore) -and (Test-Path -LiteralPath (Join-Path $game 'winhttp.dll'))
if (Test-Path -LiteralPath (Join-Path $game 'BepInEx\core\BepInEx.Core.dll')) {
    Stop-With '检测到 BepInEx 6（BepInEx.Core.dll）：本插件只支持 BepInEx 5.4.x（x64），请换成 BepInEx 5' 2
}
if (-not $hasBep) {
    if ($Check) { Warn $(if (Test-Path -LiteralPath $bundledBep) { 'BepInEx 没装：安装时会用终端自带的 BepInEx 5.4.22' } else { 'BepInEx 没装：安装时加 -InstallBepInEx 自动下载，或按 README 手动装' }) }
    elseif (-not $InstallBepInEx -and -not $BepInExZip -and -not (Test-Path -LiteralPath $bundledBep)) {
        Stop-With ('BepInEx 没装。重新运行并加 -InstallBepInEx（自动从官方 GitHub 下载 5.4.22 x64），或按 README 手动安装：' + $BepInExUrl) 2
    } else {
        $zip = $BepInExZip
        if (-not $zip -and (Test-Path -LiteralPath $bundledBep)) {
            $zip = $bundledBep
            if ((Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash -ne $BepInExSha) { Stop-With ('终端自带的 BepInEx 包校验不通过（文件损坏）：重新下载发布包，或加 -InstallBepInEx 从 GitHub 下载') 2 }
        }
        if (-not $zip) {
            $zip = Join-Path ([IO.Path]::GetTempPath()) 'BepInEx_x64_5.4.22.0.zip'
            Say ('  下载 ' + $BepInExUrl)
            [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
            $ProgressPreference = 'SilentlyContinue'
            Invoke-WebRequest -Uri $BepInExUrl -OutFile $zip -UseBasicParsing
            if ((Get-Item -LiteralPath $zip).Length -ne $BepInExSize) { Stop-With ('下载的 zip 大小不对（应为 ' + $BepInExSize + ' 字节），可能没下完，请重试或手动下载') 2 }
        }
        if (-not (Test-Path -LiteralPath $zip)) { Stop-With ('找不到 BepInEx zip：' + $zip) 2 }
        Expand-Archive -LiteralPath $zip -DestinationPath $game -Force
        if (-not (Test-Path -LiteralPath $bepCore)) { Stop-With 'zip 解压后仍没有 BepInEx\core\BepInEx.dll：确认下的是 BepInEx_x64_5.4.x 的 Windows 版' 2 }
        Ok ('已解压 BepInEx 到游戏目录（' + (Split-Path -Leaf $zip) + '）')
        $hasBep = $true
    }
}
if ($hasBep) {
    $bepVer = (Get-Item -LiteralPath $bepCore).VersionInfo.FileVersion
    if ($bepVer -like '5.4.*') { Ok ('BepInEx ' + $bepVer) } else { Warn ('BepInEx 版本 ' + $bepVer + '：只在 5.4.22 上验证过') }
    $door = Join-Path $game 'doorstop_config.ini'
    if (Test-Path -LiteralPath $door) {
        $doorText = [IO.File]::ReadAllText($door)
        if ($doorText -match '(?m)^\s*enabled\s*=\s*false') { Warn 'doorstop_config.ini 里 enabled=false：BepInEx 被关掉了，改成 true 插件才会加载' }
    } else { Warn '游戏目录里没有 doorstop_config.ini：BepInEx 可能没装完整' }
}

# ---------- 3. BepInEx.cfg：HideManagerGameObject ----------
$bepCfg = Join-Path $game 'BepInEx\config\BepInEx.cfg'
$hide = Get-IniValue $bepCfg 'Chainloader' 'HideManagerGameObject'
if ($hide -eq 'true') { Ok 'BepInEx.cfg：HideManagerGameObject = true' }
elseif ($Check) { Warn ('BepInEx.cfg：HideManagerGameObject 现在是 ' + $(if ($hide) { $hide } else { '（未设置）' }) + '，安装时会改成 true') }
elseif ($hasBep) {
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $bepCfg))
    $r = Set-IniValue $bepCfg 'Chainloader' 'HideManagerGameObject' 'true'
    Ok ('BepInEx.cfg：HideManagerGameObject = true（' + $r + '）')
}

# ---------- 4. 插件 DLL ----------
if (-not $Dll) {
    foreach ($c in (Join-Path $root 'plugin\AccountSnapshot.dll'), (Join-Path $root 'captures\build\AccountSnapshot.dll')) {
        if (-not $Dll -and (Test-Path -LiteralPath $c)) { $Dll = $c }
    }
}
if (-not $Dll -or -not (Test-Path -LiteralPath $Dll)) {
    Stop-With '找不到插件 AccountSnapshot.dll：发布包里在 plugin\ 文件夹；从源码自己编译见 README「从源码构建」' 4
}
$srcHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Dll).Hash
$destDir = Join-Path $game 'BepInEx\plugins\AccountSnapshot'
$dest = Join-Path $destDir 'AccountSnapshot.dll'
$others = @(Get-ChildItem -LiteralPath (Join-Path $game 'BepInEx\plugins') -Recurse -Filter 'AccountSnapshot.dll' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -ne $dest })
foreach ($o in $others) { Warn ('plugins 里还有一份 AccountSnapshot.dll：' + $o.FullName + '（两份会冲突，请删掉它）') }
$destHash = $null
if (Test-Path -LiteralPath $dest) { $destHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $dest).Hash }
if ($destHash -eq $srcHash) { Ok ('插件已是这个版本（' + $srcHash.Substring(0, 16) + '…）') }
elseif ($Check) { Warn ('插件' + $(if ($destHash) { '是另一个版本' } else { '还没装' }) + '，安装时会复制：' + $Dll) }
else {
    [void](New-Item -ItemType Directory -Force -Path $destDir)
    if ($destHash) {
        $bak = Join-Path $root 'captures\backup'
        [void](New-Item -ItemType Directory -Force -Path $bak)
        $bakFile = Join-Path $bak ('AccountSnapshot.' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.dll')
        Copy-Item -LiteralPath $dest -Destination $bakFile -Force
        Ok ('原来的插件已备份：' + $bakFile)
    }
    try { Copy-Item -LiteralPath $Dll -Destination $dest -Force } catch { Stop-With ('复制失败：' + $_.Exception.Message) 5 }
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $dest).Hash -ne $srcHash) { Stop-With '复制后哈希不一致，请重试' 5 }
    Unblock-File -LiteralPath $dest -ErrorAction SilentlyContinue   # 去掉「来自互联网」标记（发布包解压出来的文件都带）
    Ok ('已安装插件：' + $dest + '（' + $srcHash.Substring(0, 16) + '…）')
    $build = Join-Path $root 'captures\build'
    [void](New-Item -ItemType Directory -Force -Path $build)
    $record = '{ "hash": "' + $srcHash + '", "at": "' + (Get-Date).ToString('o') + '" }'
    [IO.File]::WriteAllText((Join-Path $build 'installed-plugin.json'), $record, $utf8)
}

# ---------- 5. 快照目录指向本终端 ----------
$account = Join-Path $root 'captures\account'
$snapCfg = Join-Path $game 'BepInEx\config\local.browndust.snapshot.cfg'
$cur = Get-IniValue $snapCfg 'Export' 'Directory'
if ($cur -eq $account) { Ok ('快照目录已指向本终端：' + $account) }
elseif ($Check) { Warn ('快照目录现在是 ' + $(if ($cur) { $cur } else { '（未设置，默认游戏目录\AccountSnapshots）' }) + '，安装时会改成 ' + $account) }
else {
    [void](New-Item -ItemType Directory -Force -Path $account)
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $snapCfg))
    try { $r = Set-IniValue $snapCfg 'Export' 'Directory' $account } catch { Stop-With ('写 ' + $snapCfg + ' 失败：' + $_.Exception.Message) 5 }
    Ok ('快照目录指向本终端：' + $account + '（' + $r + '）')
}

Say ''
if ($Check) { Say '检查完毕：以上 [!] 项去掉 -Check 重新运行即可处理（游戏要先关掉）。' }
else {
    Say '安装完成。接下来：'
    Say '  1. 打开「格鲁菲终端.exe」'
    Say '  2. 启动游戏、进到大厅；首次加载 BepInEx 会慢一些'
    Say '  3. 游戏里按 F10 打开助手面板；终端「总览」的「助手连接」四步全绿就是连上了'
}
exit 0
