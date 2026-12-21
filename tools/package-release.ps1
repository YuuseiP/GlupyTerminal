# 打发布包：dist/GlupyTerminal-win-x64.zip（zip 里顶层是 GlupyTerminal\ 文件夹）
# 内容 = 仓库里会提交的文件（git ls-files：已跟踪 + 未被忽略的新文件）+ 用原创图标编译的 格鲁菲终端.exe + plugin\AccountSnapshot.dll
#      + runtime\node\（便携 Node.js）+ runtime\bepinex\（BepInEx 5.4.22 原版 zip 和许可证，终端启动时自动装进游戏）
#      + runtime\soul\（魂之盘自动打的决策程序，由 tools/soul 编译，自包含 .NET 运行时；它要的游戏数据表不在包里，由插件从玩家自己的游戏导出）
# 压缩前用 tools/package-check.ps1 自查，包里有不该有的东西就停下，不出 zip。
# 用法：pwsh -File tools/package-release.ps1 [-SkipPluginBuild] [-Dist 文件夹]
#   -SkipPluginBuild  不重新编译插件，直接用 captures/build/release/AccountSnapshot.dll（上一次发布版编译的产物；默认会用 tools/snapshot.ps1 -Release 重新编译，需要已安装且已适配的游戏客户端）
# 跑商入口：源码里开着（本机调试），发布包关闭——ui/app.js 在 stage 副本里改成 TRADE_ENABLED = false，插件用 -Release（/define:RELEASE）编译
#   -Dist             输出到别的文件夹（试打包用），默认项目里的 dist\；下载缓存仍用 dist\cache\
param([switch]$SkipPluginBuild, [string]$Dist = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$version = [regex]::Match((Get-Content -Raw -Encoding UTF8 'tools/app/BD2App.cs'), 'AppVersion = "([^"]+)"').Groups[1].Value
if (-not $version) { throw '读不到 tools/app/BD2App.cs 里的 AppVersion' }
$cache = Join-Path $root 'dist\cache'
$dist = if ($Dist) { [IO.Path]::GetFullPath($Dist) } else { Join-Path $root 'dist' }
$stage = Join-Path $dist 'stage'
$app = Join-Path $stage 'GlupyTerminal'
$zip = Join-Path $dist 'GlupyTerminal-win-x64.zip'
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
[void](New-Item -ItemType Directory -Force -Path $app)

# 1. 仓库文件
$files = @(git -c core.quotepath=false ls-files --cached --others --exclude-standard) | Sort-Object -Unique | Where-Object { Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf }
if ($LASTEXITCODE -ne 0 -or $files.Count -eq 0) { throw 'git ls-files 失败' }
foreach ($f in $files) {
    $to = Join-Path $app $f
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to))
    Copy-Item -LiteralPath (Join-Path $root $f) -Destination $to
}
# 发布版隐藏跑商入口（只改 stage 副本，不动源码）
$stageApp = Join-Path $app 'ui\app.js'
$appText = [IO.File]::ReadAllText($stageApp)
$on = 'const TRADE_ENABLED = true;'
if (([regex]::Matches($appText, [regex]::Escape($on))).Count -ne 1) { throw "ui/app.js 里找不到唯一的「$on」，无法在发布包里关闭跑商入口" }
[IO.File]::WriteAllText($stageApp, $appText.Replace($on, 'const TRADE_ENABLED = false;'), [Text.UTF8Encoding]::new($false))

# 2. 终端 exe（原创图标）
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'build-app.ps1') -Out (Join-Path $app '格鲁菲终端.exe') -PublicIcon
if ($LASTEXITCODE -ne 0) { throw '编译终端失败' }

# 3. 插件
if (-not $SkipPluginBuild) {
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'snapshot.ps1') -Action Build -Release
    if ($LASTEXITCODE -ne 0) { throw '编译插件失败' }
}
$plugin = Join-Path $root 'captures\build\release\AccountSnapshot.dll'
if (-not (Test-Path $plugin)) { throw "缺少 $plugin" }
[void](New-Item -ItemType Directory -Force -Path (Join-Path $app 'plugin'))
Copy-Item -LiteralPath $plugin -Destination (Join-Path $app 'plugin\AccountSnapshot.dll')

# 4. 便携 node：runtime\node\node.exe（终端同步攻略库 / 刷新立绘用，玩家不必自己装 Node.js）
#    取 nodejs.org 最新 LTS 的 win-x64 zip，按官方 SHASUMS256.txt 校验，缓存在 dist\cache\
[void](New-Item -ItemType Directory -Force -Path $cache)
$nodeIndex = Invoke-RestMethod 'https://nodejs.org/dist/index.json'   # 整个数组是一个对象，先存变量再管道才会逐项展开
$lts = ($nodeIndex | Where-Object { $_.lts } | Select-Object -First 1).version
if (-not $lts) { throw '读不到 Node.js LTS 版本' }
$nodeZipName = "node-$lts-win-x64.zip"
$nodeZip = Join-Path $cache $nodeZipName
$sums = (Invoke-WebRequest "https://nodejs.org/dist/$lts/SHASUMS256.txt").Content
$want = ([regex]::Match($sums, '(?m)^([0-9a-f]{64})\s+' + [regex]::Escape($nodeZipName) + '$')).Groups[1].Value
if (-not $want) { throw "SHASUMS256.txt 里没有 $nodeZipName" }
if (-not (Test-Path $nodeZip) -or (Get-FileHash -Algorithm SHA256 $nodeZip).Hash -ne $want.ToUpper()) {
    Invoke-WebRequest "https://nodejs.org/dist/$lts/$nodeZipName" -OutFile $nodeZip
    if ((Get-FileHash -Algorithm SHA256 $nodeZip).Hash -ne $want.ToUpper()) { throw "$nodeZipName 校验失败" }
}
$nodeDir = Join-Path $app 'runtime\node'
[void](New-Item -ItemType Directory -Force -Path $nodeDir)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$za = [IO.Compression.ZipFile]::OpenRead($nodeZip)
try {
    foreach ($e in $za.Entries) {
        if ($e.Name -in 'node.exe', 'LICENSE') { [IO.Compression.ZipFileExtensions]::ExtractToFile($e, (Join-Path $nodeDir $e.Name), $true) }
    }
} finally { $za.Dispose() }
if (-not (Test-Path (Join-Path $nodeDir 'node.exe'))) { throw "$nodeZipName 里没有 node.exe" }
Write-Host "便携 Node.js $lts"

# 5. BepInEx 5.4.22 x64 原版 zip：终端启动时游戏里缺 BepInEx 就装这一份（tools/app/Updater.cs 的 BepInExRel / BepInExSize / BepInExSha 要和这里一致）
#    连同两份许可证（BepInEx = MIT，包里的 winhttp.dll = Unity Doorstop 3.4 = CC0），缓存在 dist\cache\
$bepName = 'BepInEx_x64_5.4.22.0.zip'
$bepSize = 622553
$bepSha = '4C149960673F0A387BA7C016C837096AB3A41309D9140F88590BB507C59EDA3F'
$bepZip = Join-Path $cache $bepName
if (-not (Test-Path $bepZip) -or (Get-FileHash -Algorithm SHA256 $bepZip).Hash -ne $bepSha) {
    Invoke-WebRequest "https://github.com/BepInEx/BepInEx/releases/download/v5.4.22/$bepName" -OutFile $bepZip
}
if ((Get-Item $bepZip).Length -ne $bepSize -or (Get-FileHash -Algorithm SHA256 $bepZip).Hash -ne $bepSha) { throw "$bepName 大小或 SHA-256 不对" }
$bepDir = Join-Path $app 'runtime\bepinex'
[void](New-Item -ItemType Directory -Force -Path $bepDir)
Copy-Item -LiteralPath $bepZip -Destination (Join-Path $bepDir $bepName)
foreach ($lic in @(
        @{ Name = 'LICENSE.BepInEx.txt'; Url = 'https://raw.githubusercontent.com/BepInEx/BepInEx/v5.4.22/LICENSE'; Must = 'MIT License' },
        @{ Name = 'LICENSE.UnityDoorstop.txt'; Url = 'https://raw.githubusercontent.com/NeighTools/UnityDoorstop/v3.4.0.0/LICENSE'; Must = 'CC0 1.0 Universal' })) {
    $cached = Join-Path $cache $lic.Name
    if (-not (Test-Path $cached)) { Invoke-WebRequest $lic.Url -OutFile $cached }
    if (-not (Get-Content -Raw $cached).StartsWith($lic.Must)) { Remove-Item $cached; throw "$($lic.Name) 内容不对" }
    Copy-Item -LiteralPath $cached -Destination (Join-Path $bepDir $lic.Name)
}
Write-Host "BepInEx 5.4.22（$bepSha）"

# 6. 魂之盘决策程序：runtime\soul\soul-decide.exe + 打法文件（需要 .NET SDK），附上 .NET 运行时自己的许可证（和它编译时用的是同一个包）
$soulDir = Join-Path $app 'runtime\soul'
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'soul\build.ps1') -Out $soulDir
if ($LASTEXITCODE -ne 0) { throw '编译魂之盘决策程序失败' }
$packs = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$tfm = [regex]::Match((Get-Content -Raw (Join-Path $PSScriptRoot 'soul\soul-decide.csproj')), '<TargetFramework>net(\d+\.\d+)</TargetFramework>').Groups[1].Value
$pack = Get-ChildItem -Directory (Join-Path $packs 'microsoft.netcore.app.runtime.win-x64') -ErrorAction SilentlyContinue | Where-Object { $tfm -and $_.Name.StartsWith("$tfm.") } | Sort-Object { [version]($_.Name -replace '-.*$') } | Select-Object -Last 1
if (-not $pack) { throw "找不到 .NET $tfm 运行时包的许可证（$packs）" }
Copy-Item -LiteralPath (Join-Path $pack.FullName 'LICENSE.TXT') -Destination (Join-Path $soulDir 'LICENSE.dotnet.txt')
Copy-Item -LiteralPath (Join-Path $pack.FullName 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $soulDir 'THIRD-PARTY-NOTICES.dotnet.txt')
# 不带参数时只打印用法、退出码 2：能走到这一步，说明自包含的程序在这台电脑上起得来
& (Join-Path $soulDir 'soul-decide.exe') 2>&1 | Out-Null
if ($LASTEXITCODE -ne 2) { throw "soul-decide.exe 起不来（退出码 $LASTEXITCODE）" }
Write-Host "魂之盘决策程序（.NET $($pack.Name)）"

# 7. 自查：不该有的东西有一个就停
& (Join-Path $PSScriptRoot 'package-check.ps1') $app

# 8. 压缩（非 ASCII 文件名带 UTF-8 标记）
if (Test-Path $zip) { Remove-Item -Force $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash
[IO.File]::WriteAllText($zip + '.sha256', "$hash  GlupyTerminal-win-x64.zip`n", [Text.UTF8Encoding]::new($false))
$pluginHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $plugin).Hash
Write-Host ("版本 $version · 文件 " + @(Get-ChildItem -LiteralPath $app -Recurse -File).Count + " 个 · " + [Math]::Round((Get-Item $zip).Length / 1MB, 2) + " MB")
Write-Host "发布包：$zip"
Write-Host "SHA-256：$hash"
Write-Host "插件 SHA-256：$pluginHash"
