# 格鲁菲终端 · 沙盒里跑的装机测试（由 tools/sandbox/sandbox-test.ps1 生成的 .wsb 在登录时自动运行）
# Windows 沙盒自带的是 Windows PowerShell 5.1：本文件必须存成带 BOM 的 UTF-8，中文才不乱码。
# 模拟一个从没装过任何东西的玩家：核对发布包 → 像浏览器下载那样打上「来自互联网」标记再解压 → 装插件 → 双击启动终端 → 攻略同步。
# 结果写到 C:\Test\out\（映射回主机的 captures\sandbox\<时间>\out\）：result.json、inside.log、截图、终端日志。
param(
    [string]$GameDir = '',     # 映射进来的游戏目录副本；空 = 造一个假游戏目录（只有空的 BrownDust II.exe）
    [switch]$Keep,             # 测完不关沙盒（要进游戏手动测时用）
    [switch]$Motw,             # 打上「来自互联网」标记，模拟用资源管理器解压浏览器下载的包（默认不打：会弹「打开文件 - 安全警告」）
    [switch]$KeepDefender,
    [string]$UpdateTo = '',    # 自动更新测试：装的是旧版，等它自己升到这个版本
    [string]$SaveDir = '',     # 主机带来的存档：注册表 *.reg、启动器、开始菜单、LocalLow\Neowiz
    [string]$GamfsDir = '',    # 主机资源缓存副本（映射进来），联接到 LocalLow\Gamfs     # 保留 SmartScreen 和 Defender（默认在沙盒里关掉）
    [int]$ProxyPort = 0,       # 主机代理中转的端口：代理地址 = 沙盒默认网关:端口，同时设成系统代理
    [string]$Proxy = ''        # 给 Invoke-WebRequest 和终端用的代理，例如 http://172.x.x.1:7890；空 = 直连（和普通玩家一样）
)
$ErrorActionPreference = 'Continue'
$in = 'C:\Test\in'; $out = 'C:\Test\out'
New-Item -ItemType Directory -Force -Path $out | Out-Null
Start-Transcript -Path (Join-Path $out 'inside.log') -Force | Out-Null
$r = [ordered]@{ startedAt = (Get-Date).ToString('s'); steps = [ordered]@{} }
function Step($name, $value) { $r.steps[$name] = $value; Write-Host ("[{0}] {1}" -f $name, ($value | ConvertTo-Json -Compress -Depth 4)) }
function Save-Result { $r.finishedAt = (Get-Date).ToString('s'); ($r | ConvertTo-Json -Depth 6) | Set-Content -LiteralPath (Join-Path $out 'result.json') -Encoding UTF8 }
function Shot($name) {
    try {
        Add-Type -AssemblyName System.Windows.Forms, System.Drawing
        $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
        $bmp.Save((Join-Path $out ($name + '.png')), [System.Drawing.Imaging.ImageFormat]::Png)
        $g.Dispose(); $bmp.Dispose()
    } catch { Write-Host "截图失败：$($_.Exception.Message)" }
}
if ($ProxyPort -and -not $Proxy) {
    # 默认网关就是主机在沙盒虚拟网卡上的地址；网络刚登录时可能还没好，等一会儿
    $gw = ''
    for ($i = 0; $i -lt 30 -and -not $gw; $i++) {
        $gw = [string](Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Sort-Object RouteMetric | Select-Object -First 1).NextHop
        if (-not $gw) { Start-Sleep -Seconds 2 }
    }
    if ($gw) { $Proxy = "http://${gw}:$ProxyPort" }
}
if ($Proxy) {
    $env:HTTP_PROXY = $Proxy; $env:HTTPS_PROXY = $Proxy
    $webProxy = New-Object System.Net.WebProxy($Proxy, $true)   # 第二个参数：本机地址不走代理（终端的本地服务在 127.0.0.1）
    [System.Net.WebRequest]::DefaultWebProxy = $webProxy
    # 系统代理（= 玩家开着 Clash 等代理软件的「系统代理」）：终端的更新器、WebView2 都读它
    $inet = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    Set-ItemProperty -Path $inet -Name ProxyEnable -Value 1 -Type DWord
    Set-ItemProperty -Path $inet -Name ProxyServer -Value ([Uri]$Proxy).Authority
    Set-ItemProperty -Path $inet -Name ProxyOverride -Value 'localhost;127.*;<local>'
}
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'

# 沙盒默认关掉 SmartScreen 和 Defender 实时防护（只影响这台一次性沙盒）；要测玩家真实遇到的拦截时加 -KeepDefender
if (-not $KeepDefender) {
    try { Set-MpPreference -DisableRealtimeMonitoring $true -DisableIOAVProtection $true -ErrorAction Stop } catch { if ($_.Exception.Message -match '0x800106ba') { Write-Host 'Defender 服务没在运行（沙盒默认如此），不用关' } else { Write-Host "关 Defender 失败：$($_.Exception.Message)" } }
    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Force | Out-Null
    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Name EnableSmartScreen -Value 0 -Type DWord
    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer' -Name SmartScreenEnabled -Value 'Off'
}

try {
    # ---------- 1. 环境：确认真的是「什么都没装」 ----------
    $wv = @('HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}') |
        ForEach-Object { (Get-ItemProperty -LiteralPath $_ -ErrorAction SilentlyContinue).pv } | Where-Object { $_ -and $_ -ne '0.0.0.0' } | Select-Object -First 1
    $netRelease = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
    Step 'environment' ([ordered]@{
        os = [string](Get-CimInstance Win32_OperatingSystem).Caption + ' ' + [Environment]::OSVersion.Version
        powershell = $PSVersionTable.PSVersion.ToString()
        proxy = $Proxy
        githubReachable = $(try { [bool](Invoke-WebRequest 'https://api.github.com/' -UseBasicParsing -TimeoutSec 20) } catch { $false })
        nodeOnPath = [bool](Get-Command node -ErrorAction SilentlyContinue)
        nodeProgramFiles = (Test-Path 'C:\Program Files\nodejs\node.exe')
        pwsh = [bool](Get-Command pwsh -ErrorAction SilentlyContinue)
        webView2 = if ($wv) { $wv } else { 'missing' }
        netFrameworkRelease = $netRelease
        user = $env:USERNAME
    })

    # ---------- 2. 发布包：核对 SHA-256，像浏览器下载那样打标记，再解压 ----------
    $zipIn = Get-ChildItem -LiteralPath $in -Filter 'GlupyTerminal*.zip' | Select-Object -First 1
    if (-not $zipIn) { throw "C:\Test\in 里没有发布包 zip" }
    $work = 'C:\Test\work'; New-Item -ItemType Directory -Force -Path $work | Out-Null
    $zip = Join-Path $work $zipIn.Name
    Copy-Item -LiteralPath $zipIn.FullName -Destination $zip -Force
    $want = ''
    $shaFile = $zipIn.FullName + '.sha256'
    if (Test-Path -LiteralPath $shaFile) { $want = ((Get-Content -LiteralPath $shaFile -TotalCount 1) -split '\s+')[0] }
    $got = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    $zoneText = "[ZoneTransfer]`r`nZoneId=3`r`nHostUrl=https://github.com/`r`n"
    if ($Motw) { Set-Content -LiteralPath $zip -Stream 'Zone.Identifier' -Value $zoneText }
    $dir = Join-Path $env:USERPROFILE 'GlupyTerminal'
    $tmp = Join-Path $work 'unpacked'
    Expand-Archive -LiteralPath $zip -DestinationPath $tmp -Force
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Copy-Item -Path (Join-Path $tmp 'GlupyTerminal\*') -Destination $dir -Recurse -Force
    if ($Motw) { Get-ChildItem -LiteralPath $dir -Recurse -File | ForEach-Object { Set-Content -LiteralPath $_.FullName -Stream 'Zone.Identifier' -Value $zoneText } }
    $exe = Join-Path $dir '格鲁菲终端.exe'
    Step 'package' ([ordered]@{
        zip = $zipIn.Name; sha256 = $got; sha256Expected = $want; sha256Ok = ($want -eq '' -or $want -eq $got)
        motw = [bool]$Motw; installDir = $dir
        exe = (Test-Path -LiteralPath $exe); bundledNode = (Test-Path -LiteralPath (Join-Path $dir 'runtime\node\node.exe'))
        files = @(Get-ChildItem -LiteralPath $dir -Recurse -File).Count
    })

    # ---------- 3. 插件：真游戏目录副本，或假游戏目录 ----------
    if (-not $GameDir) {
        $GameDir = 'C:\FakeGame\BrownDust2_10000002'
        New-Item -ItemType Directory -Force -Path $GameDir | Out-Null
        Set-Content -LiteralPath (Join-Path $GameDir 'BrownDust II.exe') -Value '' -NoNewline
        $fake = $true
    } else { $fake = $false }
    $installer = Join-Path $dir 'tools\install-plugin.ps1'
    $checkOut = & powershell -NoProfile -ExecutionPolicy Bypass -File $installer -Check -GameDir $GameDir 2>&1 | Out-String
    $checkCode = $LASTEXITCODE
    $bepZip = Join-Path $in 'BepInEx_x64_5.4.22.0.zip'
    if (Test-Path -LiteralPath $bepZip) {
        $installOut = & powershell -NoProfile -ExecutionPolicy Bypass -File $installer -BepInExZip $bepZip -GameDir $GameDir 2>&1 | Out-String
    } else {
        $installOut = & powershell -NoProfile -ExecutionPolicy Bypass -File $installer -InstallBepInEx -GameDir $GameDir 2>&1 | Out-String
    }
    $installCode = $LASTEXITCODE
    $pluginDll = Join-Path $GameDir 'BepInEx\plugins\AccountSnapshot\AccountSnapshot.dll'
    Step 'plugin' ([ordered]@{
        gameDir = $GameDir; fakeGame = $fake
        checkExit = $checkCode; check = $checkOut.Trim()
        installExit = $installCode; install = $installOut.Trim()
        pluginInstalled = (Test-Path -LiteralPath $pluginDll)
        bepInEx = (Test-Path -LiteralPath (Join-Path $GameDir 'BepInEx\core\BepInEx.dll'))
    })
    Save-Result

    # ---------- 3.5 存档：登录状态、启动器、资源缓存 ----------
    if ($SaveDir) {
        $regOk = @()
        foreach ($f in Get-ChildItem -LiteralPath $SaveDir -Filter '*.reg') {
            & reg.exe import $f.FullName 2>&1 | Out-Null
            $regOk += ($f.BaseName + '=' + $LASTEXITCODE)
        }
        robocopy (Join-Path $SaveDir 'Starter') (Join-Path $env:ProgramData 'Neowiz\BrownDust2Starter') /E /NFL /NDL /NJH /NJS /NP | Out-Null
        robocopy (Join-Path $SaveDir 'StartMenu') (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\BrownDust2') /E /NFL /NDL /NJH /NJS /NP | Out-Null
        $localLow = Join-Path $env:USERPROFILE 'AppData\LocalLow'
        robocopy (Join-Path $SaveDir 'LocalLowNeowiz') (Join-Path $localLow 'Neowiz') /E /NFL /NDL /NJH /NJS /NP | Out-Null
        $linked = $false
        if ($GamfsDir -and (Test-Path -LiteralPath $GamfsDir)) {
            New-Item -ItemType Directory -Force -Path $localLow | Out-Null
            $target = Join-Path $localLow 'Gamfs'
            if (-not (Test-Path -LiteralPath $target)) { & cmd.exe /c mklink /J "$target" "$GamfsDir" | Out-Null }
            $linked = Test-Path -LiteralPath (Join-Path $target 'BrownDust II\SoundData')
            if (-not $linked) {
                # 联接不行就整份复制
                robocopy $GamfsDir $target /E /NFL /NDL /NJH /NJS /NP | Out-Null
                $linked = Test-Path -LiteralPath (Join-Path $target 'BrownDust II\SoundData')
            }
        }
        Step 'save' ([ordered]@{
            registry = ($regOk -join ', ')
            starter = (Test-Path -LiteralPath (Join-Path $env:ProgramData 'Neowiz\BrownDust2Starter\BrownDust2Starter.exe'))
            gamfsLinked = $linked
            gameStarted = $false
        })
        Save-Result
    }

    # ---------- 4. 像玩家一样双击启动终端（经资源管理器），看能不能起来 ----------
    $portFile = Join-Path $env:LOCALAPPDATA 'BD2Gear\port.txt'
    function Ping-Terminal([int]$seconds) {
        for ($i = 0; $i -lt [Math]::Ceiling($seconds / 2); $i++) {
            Start-Sleep -Seconds 2
            $port = 4173; if (Test-Path -LiteralPath $portFile) { $port = [int](Get-Content -LiteralPath $portFile -TotalCount 1) }
            try { $p = Invoke-RestMethod "http://127.0.0.1:$port/api/ping" -UseBasicParsing -TimeoutSec 3; if ($p) { return @{ port = $port; ping = $p } } } catch { }
        }
        return $null
    }
    if ($UpdateTo) {
        # 自动更新只在终端缩在托盘里（且游戏没开）时自动装：用 --tray 启动；假游戏目录告诉更新器，好测插件替换
        $env:GLUPY_GAME_DIR = $GameDir
        $pluginBefore = if (Test-Path -LiteralPath $pluginDll) { (Get-FileHash -LiteralPath $pluginDll).Hash } else { '' }
        Start-Process -FilePath $exe -ArgumentList '--tray' -WorkingDirectory $dir
    } else {
        Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('"' + $exe + '"')
    }
    $up = Ping-Terminal 60
    Start-Sleep -Seconds 8
    Shot '1-after-double-click'
    $blocked = $false
    if (-not $up) {
        # 多半是 SmartScreen「Windows 已保护你的电脑」：记下来，再解除标记直接启动，继续测后面的
        $blocked = $true
        Get-ChildItem -LiteralPath $dir -Recurse -File | Unblock-File
        Start-Process -FilePath $exe -WorkingDirectory $dir
        $up = Ping-Terminal 60
        Start-Sleep -Seconds 8
        Shot '2-after-unblock'
    }
    Step 'start' ([ordered]@{
        runningAfterDoubleClick = (-not $blocked); runningAfterUnblock = [bool]$up
        port = if ($up) { $up.port } else { $null }
        appVersion = if ($up) { $up.ping.appVersion } else { $null }
        processes = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { $_.ProcessName + ' ' + $_.Path })
    })
    Save-Result

    # ---------- 4.5 自动更新：旧版自己查到新版、下载、在托盘里重启装好 ----------
    if ($UpdateTo -and $up) {
        $fromVersion = [string]$up.ping.appVersion
        $t0 = Get-Date; $seen = @($fromVersion); $now = $fromVersion
        while (((Get-Date) - $t0).TotalMinutes -lt 15 -and $now -ne $UpdateTo) {
            Start-Sleep -Seconds 5
            $p = Ping-Terminal 4
            if ($p) { $now = [string]$p.ping.appVersion; $up = $p; if ($seen[-1] -ne $now) { $seen += $now } }
            # 实时把更新日志抄回主机（out\update.log），主机上随时能看到进度
            $live = Join-Path $dir 'captures\update\update.log'
            if (Test-Path -LiteralPath $live) { Copy-Item -LiteralPath $live -Destination $out -Force -ErrorAction SilentlyContinue }
            Set-Content -LiteralPath (Join-Path $out 'progress.txt') -Value ("{0}  当前版本 {1}，已等 {2} 秒" -f (Get-Date).ToString('HH:mm:ss'), $now, [int]((Get-Date) - $t0).TotalSeconds)
        }
        $updLog = Join-Path $dir 'captures\update\update.log'
        if (Test-Path -LiteralPath $updLog) { Copy-Item -LiteralPath $updLog -Destination $out -Force }
        $state = Join-Path $dir 'captures\update\update-state.json'
        if (Test-Path -LiteralPath $state) { Copy-Item -LiteralPath $state -Destination $out -Force }
        Start-Sleep -Seconds 15   # 插件替换在重启后做，给它一点时间
        Step 'update' ([ordered]@{
            from = $fromVersion; expected = $UpdateTo; versionsSeen = $seen; updated = ($now -eq $UpdateTo)
            seconds = [int]((Get-Date) - $t0).TotalSeconds
            exeVersion = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
            bundledNode = (Test-Path -LiteralPath (Join-Path $dir 'runtime\node\node.exe'))
            pluginBefore = $pluginBefore
            pluginAfter = if (Test-Path -LiteralPath $pluginDll) { (Get-FileHash -LiteralPath $pluginDll).Hash } else { '' }
            pluginInPackage = if (Test-Path -LiteralPath (Join-Path $dir 'plugin\AccountSnapshot.dll')) { (Get-FileHash -LiteralPath (Join-Path $dir 'plugin\AccountSnapshot.dll')).Hash } else { '' }
        })
        Save-Result
    }

    # ---------- 5. 攻略同步（这一步要 node；这台机器上没装 Node.js，只有包里那份） ----------
    if ($up) {
        $base = "http://127.0.0.1:$($up.port)"
        $start = $null; try { $start = Invoke-RestMethod -Method Post "$base/api/guide-sync" -UseBasicParsing -TimeoutSec 10 } catch { $start = @{ ok = $false; error = $_.Exception.Message } }
        $s = $null; $t0 = Get-Date
        if ($start.ok -or -not ($start.error -match 'node')) {
            for ($i = 0; $i -lt 200; $i++) { try { $s = Invoke-RestMethod "$base/api/guide-sync" -UseBasicParsing -TimeoutSec 10 } catch { }; if ($s -and $s.state -ne 'running') { break }; Start-Sleep -Seconds 3 }
        }
        Step 'guideSync' ([ordered]@{
            startOk = [bool]$start.ok; startError = [string]$start.error
            state = if ($s) { [string]$s.state } else { $null }; updated = if ($s) { @($s.changed).Count } else { 0 }
            error = if ($s) { [string]$s.error } else { $null }
            seconds = [int]((Get-Date) - $t0).TotalSeconds
        })
        Shot '3-after-sync'
    }

    # ---------- 6. 带了存档就直接开游戏（走官方启动器，和终端「启动游戏」按钮一样） ----------
    if ($SaveDir -and $r.steps.save.starter) {
        $starter = Join-Path $env:ProgramData 'Neowiz\BrownDust2Starter\BrownDust2Starter.exe'
        Start-Process -FilePath $starter -ArgumentList '"browndust2:games/10000002?usn=0"' -WorkingDirectory (Split-Path $starter)
        $game = $null
        for ($i = 0; $i -lt 60 -and -not $game; $i++) { Start-Sleep -Seconds 3; $game = Get-Process -Name 'BrownDust II' -ErrorAction SilentlyContinue }
        $r.steps.save.gameStarted = [bool]$game
        Start-Sleep -Seconds 60
        Shot '4-game'
        Save-Result
    }
} catch {
    $r.fatal = $_.Exception.Message + ' @ ' + $_.InvocationInfo.PositionMessage
    Write-Host "出错：$($r.fatal)"
} finally {
    # 终端日志和同步日志带回主机
    try {
        $logs = Join-Path $env:USERPROFILE 'GlupyTerminal\captures\logs'
        if (Test-Path -LiteralPath $logs) { Copy-Item -Path (Join-Path $logs '*') -Destination $out -Force -ErrorAction SilentlyContinue }
    } catch { }
    Save-Result
    Stop-Transcript | Out-Null
    Set-Content -LiteralPath (Join-Path $out 'done.flag') -Value (Get-Date).ToString('s')
    if (-not $Keep) { Start-Sleep -Seconds 3; Stop-Computer -Force }
}
