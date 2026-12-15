# 编译「格鲁菲终端.exe」：只用 Windows 自带的 .NET Framework 4 编译器，不需要下载任何东西。
# WebView2 官方 DLL 放在 tools/app/runtime（程序运行时从那里加载，随仓库提供，许可见同目录 LICENSE-WebView2.txt），WebView2 运行时 Windows 11 自带。
# 用法：pwsh -File tools/build-app.ps1 [-Out 路径] [-PublicIcon]
#   -Out         输出路径，默认项目根目录的 格鲁菲终端.exe（终端开着时文件被占用，可先另指路径）
#   -PublicIcon  用仓库里的原创图标 tools/app/app.ico（发布包用）；不加时若有本地自备的 tools/app/app.local.ico（不进仓库）就优先用它
param(
    [string]$Out = '',
    [switch]$PublicIcon
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw '找不到 .NET Framework 4 编译器（csc.exe）' }
$runtime = Join-Path $PSScriptRoot 'app\runtime'
foreach ($dll in 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll') {
    if (-not (Test-Path (Join-Path $runtime $dll))) { throw "缺少 $runtime\$dll（来自 NuGet 包 Microsoft.Web.WebView2 1.0.3856.49）" }
}
if (-not $Out) { $Out = Join-Path $root '格鲁菲终端.exe' }
$Out = [IO.Path]::GetFullPath($Out)
[void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Out))
# /win32icon 给资源管理器和快捷方式用，/resource 给窗口和托盘按尺寸取帧
$icon = Join-Path $PSScriptRoot 'app\app.ico'
$localIcon = Join-Path $PSScriptRoot 'app\app.local.ico'
if (-not $PublicIcon -and (Test-Path $localIcon)) { $icon = $localIcon }
if (-not (Test-Path $icon)) { throw "缺少 $icon" }
$facades = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades'
$extra = @()
if (Test-Path (Join-Path $facades 'netstandard.dll')) { $extra += "/r:$facades\netstandard.dll" }
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$Out" "/win32icon:$icon" "/resource:$icon,BD2App.ico" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll `
    "/r:$runtime\Microsoft.Web.WebView2.Core.dll" "/r:$runtime\Microsoft.Web.WebView2.WinForms.dll" @extra `
    (Join-Path $PSScriptRoot 'app\BD2App.cs') (Join-Path $PSScriptRoot 'app\LocalServer.cs') (Join-Path $PSScriptRoot 'app\Feedback.cs') (Join-Path $PSScriptRoot 'app\Updater.cs') (Join-Path $PSScriptRoot 'app\SoulDecide.cs')
if ($LASTEXITCODE -ne 0) { throw "编译失败（$LASTEXITCODE）" }
Write-Host "已生成 $Out（图标 $(Split-Path -Leaf $icon)）"
