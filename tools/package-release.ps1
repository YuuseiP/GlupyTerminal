# 打发布包：dist/GlupyTerminal-win-x64.zip（zip 里顶层是 GlupyTerminal\ 文件夹）
# 内容 = 仓库里会提交的文件（git ls-files：已跟踪 + 未被忽略的新文件）+ 用原创图标编译的 格鲁菲终端.exe + plugin\AccountSnapshot.dll
# 用法：pwsh -File tools/package-release.ps1 [-SkipPluginBuild]
#   -SkipPluginBuild  不重新编译插件，直接用 captures/build/AccountSnapshot.dll（默认会用 tools/snapshot.ps1 重新编译，需要已安装且已适配的游戏客户端）
param([switch]$SkipPluginBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$version = [regex]::Match((Get-Content -Raw -Encoding UTF8 'tools/app/BD2App.cs'), 'AppVersion = "([^"]+)"').Groups[1].Value
if (-not $version) { throw '读不到 tools/app/BD2App.cs 里的 AppVersion' }
$dist = Join-Path $root 'dist'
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

# 2. 终端 exe（原创图标）
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'build-app.ps1') -Out (Join-Path $app '格鲁菲终端.exe') -PublicIcon
if ($LASTEXITCODE -ne 0) { throw '编译终端失败' }

# 3. 插件
if (-not $SkipPluginBuild) {
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'snapshot.ps1') -Action Build
    if ($LASTEXITCODE -ne 0) { throw '编译插件失败' }
}
$plugin = Join-Path $root 'captures\build\AccountSnapshot.dll'
if (-not (Test-Path $plugin)) { throw "缺少 $plugin" }
[void](New-Item -ItemType Directory -Force -Path (Join-Path $app 'plugin'))
Copy-Item -LiteralPath $plugin -Destination (Join-Path $app 'plugin\AccountSnapshot.dll')

# 4. 便携 node：runtime\node\node.exe（终端同步攻略库 / 刷新立绘用，玩家不必自己装 Node.js）
#    取 nodejs.org 最新 LTS 的 win-x64 zip，按官方 SHASUMS256.txt 校验，缓存在 dist\cache\
$cache = Join-Path $dist 'cache'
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

# 5. 压缩（非 ASCII 文件名带 UTF-8 标记）
if (Test-Path $zip) { Remove-Item -Force $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash
[IO.File]::WriteAllText($zip + '.sha256', "$hash  GlupyTerminal-win-x64.zip`n", [Text.UTF8Encoding]::new($false))
$pluginHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $plugin).Hash
Write-Host ("版本 $version · 文件 " + ($files.Count + 2) + " 个 · " + [Math]::Round((Get-Item $zip).Length / 1MB, 2) + " MB")
Write-Host "发布包：$zip"
Write-Host "SHA-256：$hash"
Write-Host "插件 SHA-256：$pluginHash"
