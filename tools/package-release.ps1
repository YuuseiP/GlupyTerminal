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

# 4. 压缩（非 ASCII 文件名带 UTF-8 标记）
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
