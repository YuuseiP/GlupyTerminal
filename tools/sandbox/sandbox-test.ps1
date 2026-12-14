# 格鲁菲终端 · 在 Windows 沙盒（一台每次都全新的 Windows）里做装机测试
# 沙盒里没有 Node.js、没有 pwsh、没有 BepInEx，关掉就全部清空，测多少次都不会弄脏本机。
# 用法（pwsh 7）：
#   pwsh -File tools/sandbox/sandbox-test.ps1                         # 测 GitHub 上最新的发布包，假游戏目录，测完自动关
#   pwsh -File tools/sandbox/sandbox-test.ps1 -Zip dist\GlupyTerminal-win-x64.zip   # 测本地刚打的包（发版前）
#   pwsh -File tools/sandbox/sandbox-test.ps1 -WithGame -Keep         # 把游戏复制一份映射进去，测完不关，留给人进游戏按 F10
#   pwsh -File tools/sandbox/sandbox-test.ps1 -WithSave -Keep         # 再带上本机的登录状态和资源缓存，进沙盒直接开游戏（游戏要先关掉）
#   pwsh -File tools/sandbox/sandbox-test.ps1 -From 0.0.5            # 自动更新测试：装旧版，缩到托盘，等它自己升到 GitHub latest
#   ... -HostProxy http://127.0.0.1:7890   沙盒经主机的代理上网（沙盒里设成系统代理，和开着代理的玩家一样）
#   ... -Motw      打上「来自互联网」标记（模拟浏览器下载，会弹安全警告；和 -KeepDefender 一起用就是玩家的真实情况）   ... -Proxy http://<主机 IP>:7890   沙盒里走代理（Clash 要开「允许局域网」）
# 结果：captures\sandbox\<时间>\out\（result.json、inside.log、截图 *.png、终端日志）
param(
    [string]$Zip = '',
    [string]$From = '',          # 自动更新测试：装 GitHub 上的这个旧版（如 0.0.5），看它能不能自己升到 latest
    [switch]$WithGame,
    [switch]$WithSave,
    [string]$GameSource = '',   # 空 = 从官方启动器的注册表读游戏目录
    [switch]$Keep,
    [switch]$Motw,
    [switch]$KeepDefender,
    [string]$Proxy = '',
    [string]$HostProxy = '',     # 主机上的 HTTP 代理（如 http://127.0.0.1:7890）：经 proxy-relay.mjs 中转给沙盒，沙盒里设成系统代理（= 开着代理的玩家）
    [int]$RelayPort = 18790,
    [int]$TimeoutMinutes = 20
)
$ErrorActionPreference = 'Stop'
if ($WithSave) { $WithGame = $true }
if ($WithGame -and -not $GameSource) {
    $GameSource = [string](Get-ItemProperty 'HKCU:\Software\Neowiz\BrownDust2Starter\10000002' -ErrorAction SilentlyContinue).path
    if (-not $GameSource -or -not (Test-Path -LiteralPath (Join-Path $GameSource 'BrownDust II.exe'))) { throw '找不到游戏目录：用 -GameSource "<含 BrownDust II.exe 的文件夹>" 指定' }
}
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$sandboxExe = Join-Path $env:WINDIR 'System32\WindowsSandbox.exe'
if (-not (Test-Path -LiteralPath $sandboxExe)) {
    throw 'Windows 沙盒没开：管理员 PowerShell 里运行 Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All，然后重启'
}
if (Get-Process -Name 'WindowsSandbox', 'WindowsSandboxClient', 'WindowsSandboxRemoteSession' -ErrorAction SilentlyContinue) {
    throw '已经有一个沙盒开着（同一时间只能开一个），先把它关掉'
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$runDir = Join-Path $root "captures\sandbox\$stamp"
$inDir = Join-Path $runDir 'in'; $outDir = Join-Path $runDir 'out'
New-Item -ItemType Directory -Force -Path $inDir, $outDir | Out-Null

# 发布包：指定的本地 zip，或者 GitHub 最新版（和玩家下载的同一份）
$updateTo = ''
if ($From) {
    $base = "https://github.com/YuuseiP/GlupyTerminal/releases/download/v$From"
    Invoke-WebRequest "$base/GlupyTerminal-win-x64.zip" -OutFile (Join-Path $inDir 'GlupyTerminal-win-x64.zip')
    Invoke-WebRequest "$base/GlupyTerminal-win-x64.zip.sha256" -OutFile (Join-Path $inDir 'GlupyTerminal-win-x64.zip.sha256')
    $updateTo = ([string](Invoke-RestMethod 'https://api.github.com/repos/YuuseiP/GlupyTerminal/releases/latest').tag_name).TrimStart('v')
    Write-Host "自动更新测试：$From → $updateTo"
} elseif ($Zip) {
    $Zip = (Resolve-Path -LiteralPath $Zip).Path
    Copy-Item -LiteralPath $Zip -Destination (Join-Path $inDir 'GlupyTerminal-win-x64.zip')
    if (Test-Path -LiteralPath ($Zip + '.sha256')) { Copy-Item -LiteralPath ($Zip + '.sha256') -Destination (Join-Path $inDir 'GlupyTerminal-win-x64.zip.sha256') }
} else {
    $base = 'https://github.com/YuuseiP/GlupyTerminal/releases/latest/download'
    Invoke-WebRequest "$base/GlupyTerminal-win-x64.zip" -OutFile (Join-Path $inDir 'GlupyTerminal-win-x64.zip')
    Invoke-WebRequest "$base/GlupyTerminal-win-x64.zip.sha256" -OutFile (Join-Path $inDir 'GlupyTerminal-win-x64.zip.sha256')
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'inside.ps1') -Destination $inDir
# BepInEx 由主机先下好带进去（沙盒里直连 GitHub 不稳）
$bepCache = Join-Path $root 'captures\sandbox\cache\BepInEx_x64_5.4.22.0.zip'
if (-not (Test-Path -LiteralPath $bepCache)) {
    New-Item -ItemType Directory -Force -Path (Split-Path $bepCache) | Out-Null
    Invoke-WebRequest 'https://github.com/BepInEx/BepInEx/releases/download/v5.4.22/BepInEx_x64_5.4.22.0.zip' -OutFile $bepCache
}
Copy-Item -LiteralPath $bepCache -Destination (Join-Path $inDir 'BepInEx_x64_5.4.22.0.zip')

$mapped = New-Object System.Collections.Generic.List[string]
function Add-Map($hostDir, $sandboxDir, [bool]$readOnly) {
    $mapped.Add(("    <MappedFolder><HostFolder>{0}</HostFolder><SandboxFolder>{1}</SandboxFolder><ReadOnly>{2}</ReadOnly></MappedFolder>" -f
        [Security.SecurityElement]::Escape($hostDir), [Security.SecurityElement]::Escape($sandboxDir), $readOnly.ToString().ToLower()))
}
Add-Map $inDir 'C:\Test\in' $true
Add-Map $outDir 'C:\Test\out' $false

$inner = @()
if ($WithGame) {
    # 复制一份游戏目录（约 1.3 GB，不含 BepInEx 和以前的 MOD 备份），映射成可写：沙盒里装 BepInEx 只改这份副本，本机的游戏不动
    $gameCopy = Join-Path $root 'captures\sandbox\game\BrownDust2_10000002'
    if (-not (Test-Path -LiteralPath (Join-Path $gameCopy 'BrownDust II.exe'))) {
        New-Item -ItemType Directory -Force -Path $gameCopy | Out-Null
        robocopy $GameSource $gameCopy /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XD BepInEx _BD2_MOD_BACKUP /XF winhttp.dll doorstop_config.ini | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "复制游戏目录失败（robocopy $LASTEXITCODE）" }
    } else {
        # 上次测试装进副本的 BepInEx 清掉，回到「没装过 MOD」的样子
        foreach ($p in 'BepInEx', 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version') {
            $full = Join-Path $gameCopy $p
            if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
        }
    }
    Add-Map $gameCopy 'C:\Games\BrownDust2_10000002' $false
    $inner += '-GameDir', 'C:\Games\BrownDust2_10000002'
}
if ($WithSave) {
    # 存档 = 游戏的注册表（PlayerPrefs，含自动登录）、启动器（程序、注册表、协议、开始菜单）、LocalLow 里的资源缓存
    if (Get-Process -Name 'BrownDust II' -ErrorAction SilentlyContinue) { throw '游戏开着：先关掉游戏再带存档进沙盒（不然缓存和登录状态可能复制到一半）' }
    $save = Join-Path $inDir 'save'
    New-Item -ItemType Directory -Force -Path $save | Out-Null
    $regs = [ordered]@{ 'gamfs' = 'HKCU\Software\Gamfs\BrownDust II'; 'starter' = 'HKCU\Software\Neowiz\BrownDust2Starter'; 'shared' = 'HKCU\Software\Neowiz\shared'; 'protocol' = 'HKLM\SOFTWARE\Classes\browndust2' }
    foreach ($name in $regs.Keys) {
        & reg.exe export $regs[$name] (Join-Path $save "$name.reg") /y | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "导出注册表失败：$($regs[$name])" }
    }
    # 启动器记的游戏路径改成沙盒里的位置
    $starterReg = Join-Path $save 'starter.reg'
    $text = [IO.File]::ReadAllText($starterReg, [Text.Encoding]::Unicode)
    $text = $text.Replace($GameSource.Replace('\', '\\'), 'C:\\Games\\BrownDust2_10000002')
    [IO.File]::WriteAllText($starterReg, $text, [Text.Encoding]::Unicode)
    $starterDir = Join-Path $env:ProgramData 'Neowiz\BrownDust2Starter'
    robocopy $starterDir (Join-Path $save 'Starter') /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XD Log | Out-Null
    robocopy (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\BrownDust2') (Join-Path $save 'StartMenu') /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    $localLow = Join-Path $env:USERPROFILE 'AppData\LocalLow'
    robocopy (Join-Path $localLow 'Neowiz') (Join-Path $save 'LocalLowNeowiz') /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    # 资源缓存约 3.5 GB：复制一份（以后增量同步），可写映射，沙盒里用目录联接接到 LocalLow\Gamfs
    $gamfsCopy = Join-Path $root 'captures\sandbox\game\LocalLow-Gamfs'
    Write-Host '同步资源缓存（第一次约 3.5 GB）…'
    robocopy (Join-Path $localLow 'Gamfs') $gamfsCopy /MIR /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XF *.log | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "复制资源缓存失败（robocopy $LASTEXITCODE）" }
    Add-Map $gamfsCopy 'C:\Games\LocalLowGamfs' $false
    $inner += '-SaveDir', 'C:\Test\in\save', '-GamfsDir', 'C:\Games\LocalLowGamfs'
}
if ($updateTo) { $inner += '-UpdateTo', $updateTo }
if ($Keep) { $inner += '-Keep' }
if ($Motw) { $inner += '-Motw' }
if ($KeepDefender) { $inner += '-KeepDefender' }
if ($Proxy) { $inner += '-Proxy', $Proxy }
if ($HostProxy -and -not $Proxy) {
    # 沙盒连不到主机的 127.0.0.1：用 node 在主机上开一个只接受沙盒网段的中转端口，沙盒关掉后它自己退出
    $node = Get-Command node -ErrorAction SilentlyContinue
    if (-not $node) { throw '-HostProxy 需要主机上有 node（用来跑 tools/sandbox/proxy-relay.mjs）' }
    Get-CimInstance Win32_Process -Filter "Name='node.exe'" | Where-Object { $_.CommandLine -match 'proxy-relay\.mjs' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    $target = ([Uri]$HostProxy).Authority
    $relayLog = Join-Path $runDir 'proxy-relay.log'
    Start-Process -FilePath $node.Source -ArgumentList ('"' + (Join-Path $PSScriptRoot 'proxy-relay.mjs') + '"'), $target, $RelayPort -WindowStyle Hidden -RedirectStandardOutput $relayLog -RedirectStandardError ($relayLog + '.err') | Out-Null
    Start-Sleep -Seconds 2
    Write-Host "代理中转：沙盒 → 主机:$RelayPort → $target"
    $inner += '-ProxyPort', $RelayPort
}

$wsb = Join-Path $runDir 'test.wsb'
@"
<Configuration>
  <VGpu>Enable</VGpu>
  <Networking>Enable</Networking>
  <MemoryInMB>8192</MemoryInMB>
  <ClipboardRedirection>Enable</ClipboardRedirection>
  <MappedFolders>
$($mapped -join "`n")
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Test\in\inside.ps1 $($inner -join ' ')</Command>
  </LogonCommand>
</Configuration>
"@ | Set-Content -LiteralPath $wsb -Encoding UTF8

Write-Host "沙盒配置：$wsb"
Start-Process -FilePath $sandboxExe -ArgumentList ('"' + $wsb + '"')
Write-Host "沙盒已启动，等结果（最多 $TimeoutMinutes 分钟）：$outDir"

$flag = Join-Path $outDir 'done.flag'
$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
while (-not (Test-Path -LiteralPath $flag) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 5 }
if ($WithSave) { Remove-Item -LiteralPath (Join-Path $inDir 'save') -Recurse -Force -ErrorAction SilentlyContinue }
$result = Join-Path $outDir 'result.json'
if (Test-Path -LiteralPath $result) {
    $r = Get-Content -LiteralPath $result -Raw -Encoding UTF8 | ConvertFrom-Json
    $s = $r.steps
    Write-Host ''
    Write-Host ("环境：Node 在 PATH {0} · WebView2 {1} · PowerShell {2}" -f $s.environment.nodeOnPath, $s.environment.webView2, $s.environment.powershell)
    Write-Host ("发布包：哈希 {0} · 自带 node {1}" -f $(if ($s.package.sha256Ok) { '一致' } else { '不一致' }), $s.package.bundledNode)
    Write-Host ("插件：检查退出码 {0} · 安装退出码 {1} · 插件已装 {2} · BepInEx {3}" -f $s.plugin.checkExit, $s.plugin.installExit, $s.plugin.pluginInstalled, $s.plugin.bepInEx)
    Write-Host ("启动：双击就起来 {0} · 最终起来 {1} · 版本 {2}" -f $s.start.runningAfterDoubleClick, $s.start.runningAfterUnblock, $s.start.appVersion)
    if ($s.update) { Write-Host ("更新：{0} → {1} · 成功 {2} · 经过 {3} · {4} 秒 · exe {5} · 自带 node {6} · 插件换成新包的 {7}" -f $s.update.from, $s.update.expected, $s.update.updated, ($s.update.versionsSeen -join ' → '), $s.update.seconds, $s.update.exeVersion, $s.update.bundledNode, ($s.update.pluginAfter -eq $s.update.pluginInPackage -and $s.update.pluginAfter -ne $s.update.pluginBefore)) }
    if ($s.guideSync) { Write-Host ("同步：{0} · 更新 {1} 篇 · {2} 秒 {3}" -f $s.guideSync.state, $s.guideSync.updated, $s.guideSync.seconds, $s.guideSync.error) }
    if ($s.save) { Write-Host ("存档：注册表 {0} · 缓存联接 {1} · 游戏已启动 {2}" -f $s.save.registry, $s.save.gamfsLinked, $s.save.gameStarted) }
    if ($r.fatal) { Write-Host "出错：$($r.fatal)" }
    Write-Host "完整结果：$result"
} else {
    Write-Host "超时没拿到结果，看 $outDir\inside.log 和沙盒窗口"
}
