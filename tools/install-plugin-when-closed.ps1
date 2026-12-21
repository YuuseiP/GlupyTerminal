# 等游戏关闭后自动安装助手插件（captures/build/AccountSnapshot.dll → 游戏 BepInEx\plugins\AccountSnapshot\）。
# 用法：powershell -ExecutionPolicy Bypass -File tools/install-plugin-when-closed.ps1 [-Hash 前缀] [-TimeoutHours 12]
# - 游戏开着就每 5 秒看一次，关了再复制；装前把游戏里原来的 DLL 备份成 captures/build/AccountSnapshot.prev-installed.dll
# - 装完核对哈希（给了 -Hash 就比对前缀），结果写 captures/build/install-plugin.log
param(
    [string]$Hash = "",
    [double]$TimeoutHours = 12,
    [string]$GameDir = ""   # 留空 = 自动找（tools/find-game.ps1）
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot "find-game.ps1")
$GameDir = Find-BD2GameDir $GameDir
if (-not $GameDir) { Write-Output "找不到游戏目录，请用 -GameDir 指定含 BrownDust II.exe 的文件夹"; exit 1 }
$src = Join-Path $root "captures\build\AccountSnapshot.dll"
$dst = Join-Path $GameDir "BepInEx\plugins\AccountSnapshot\AccountSnapshot.dll"
$backup = Join-Path $root "captures\build\AccountSnapshot.prev-installed.dll"
$logFile = Join-Path $root "captures\build\install-plugin.log"
function Write-Log([string]$text) {
    $line = (Get-Date -Format "yyyy-MM-dd HH:mm:ss") + "  " + $text
    Write-Output $line
    Add-Content -Path $logFile -Value $line -Encoding UTF8
}
function Test-GameRunning { [bool](Get-Process | Where-Object { $_.ProcessName -like '*BrownDust*' }) }
# 记下游戏目录里现在是哪一版（终端据此提示「插件已装新版，要进一次游戏」）
function Write-Installed([string]$hash) {
    $record = [ordered]@{ hash = $hash; at = (Get-Date).ToString("o") }
    $record | ConvertTo-Json | Set-Content -Path (Join-Path $root "captures\build\installed-plugin.json") -Encoding UTF8
}

# 同一时间只留一个在等：重复挂上的直接退出（几个一起等会互相覆盖备份）
$mutex = New-Object System.Threading.Mutex($false, 'Global\BD2PluginInstallWaiter')
if (-not $mutex.WaitOne(0)) { Write-Log "已经有一个安装脚本在等，这个不重复等"; exit 0 }

$srcHash = (Get-FileHash $src -Algorithm SHA256).Hash
if ($Hash -ne "" -and -not $srcHash.StartsWith($Hash.ToUpper())) { Write-Log "要装的 DLL 哈希 $($srcHash.Substring(0,16)) 和指定的 $Hash 不一致，不装"; exit 2 }
if ((Test-Path $dst) -and (Get-FileHash $dst -Algorithm SHA256).Hash -eq $srcHash) { Write-Installed $srcHash; Write-Log "游戏里已经是这个版本（$($srcHash.Substring(0,16))），不用装"; exit 0 }

$deadline = (Get-Date).AddHours($TimeoutHours)
if (Test-GameRunning) { Write-Log "游戏开着，等它关闭后安装 $($srcHash.Substring(0,16))…（最多等 $TimeoutHours 小时）" }
while (Test-GameRunning) {
    if ((Get-Date) -gt $deadline) { Write-Log "等了 $TimeoutHours 小时游戏还开着，放弃"; exit 3 }
    Start-Sleep -Seconds 5
}
Start-Sleep -Seconds 3   # 等进程彻底退出、文件解锁
# 没指定哈希时装「关游戏那一刻」最新编译的那份：等待期间又编译过，就装新的（snapshot.ps1 每次 Build 都会挂上这个脚本）
if ($Hash -eq "") { $srcHash = (Get-FileHash $src -Algorithm SHA256).Hash }
if ((Test-Path $dst) -and (Get-FileHash $dst -Algorithm SHA256).Hash -eq $srcHash) { Write-Installed $srcHash; Write-Log "游戏里已经是这个版本（$($srcHash.Substring(0,16))），不用装"; exit 0 }

for ($try = 1; $try -le 10; $try++) {
    try {
        if (Test-Path $dst) { Copy-Item $dst $backup -Force }
        Copy-Item $src $dst -Force
        break
    } catch {
        if ($try -eq 10) { Write-Log "复制失败：$($_.Exception.Message)"; exit 4 }
        Start-Sleep -Seconds 3
    }
}
$dstHash = (Get-FileHash $dst -Algorithm SHA256).Hash
if ($dstHash -eq $srcHash) { Write-Installed $dstHash; Write-Log "已装好 $($dstHash.Substring(0,16))…（原来的备份在 captures\build\AccountSnapshot.prev-installed.dll）"; exit 0 }
Write-Log "装完哈希不对：$dstHash"; exit 5
