# 核对游戏插件源码里的混淆名在当前客户端 Assembly-CSharp.dll 里是否还存在。
# 用法：pwsh -File tools/check-obf-names.ps1 [-Dll 路径] [-SrcDir tools] [-Show 名字...]
# 游戏更新后先跑这个：找不到的名字都要按新客户端重新定位。
param(
  [string]$Dll = '',   # 留空 = 自动找游戏目录（tools/find-game.ps1）下的 Assembly-CSharp.dll
  [string]$SrcDir = (Split-Path -Parent $MyInvocation.MyCommand.Path),
  [string[]]$Show = @()
)
if (-not $Dll) {
  . (Join-Path $PSScriptRoot 'find-game.ps1')
  $game = Find-BD2GameDir
  if (-not $game) { throw '找不到游戏目录，请用 -Dll 指定 Assembly-CSharp.dll' }
  $Dll = Join-Path $game 'BrownDust II_Data\Managed\Assembly-CSharp.dll'
}
Add-Type -AssemblyName System.Reflection.Metadata
$cmp = [StringComparer]::Ordinal   # 混淆字符有大小写对（ὠ / Ὠ），必须区分大小写
$names = [System.Collections.Generic.Dictionary[string, System.Collections.Generic.List[string]]]::new($cmp)
function Add-Name([string]$n, [string]$what) {
  if (-not $names.ContainsKey($n)) { $names[$n] = [System.Collections.Generic.List[string]]::new() }
  $names[$n].Add($what)
}
$fs = [IO.File]::OpenRead($Dll)
try {
  $pe = [System.Reflection.PortableExecutable.PEReader]::new($fs)
  $md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
  $mvid = $md.GetGuid($md.GetModuleDefinition().Mvid)
  foreach ($th in $md.TypeDefinitions) {
    $t = $md.GetTypeDefinition($th); $tn = $md.GetString($t.Name)
    Add-Name $tn 'type'
    foreach ($h in $t.GetMethods()) { Add-Name ($md.GetString($md.GetMethodDefinition($h).Name)) "method@$tn" }
    foreach ($h in $t.GetFields()) { Add-Name ($md.GetString($md.GetFieldDefinition($h).Name)) "field@$tn" }
    foreach ($h in $t.GetProperties()) { Add-Name ($md.GetString($md.GetPropertyDefinition($h).Name)) "prop@$tn" }
    foreach ($h in $t.GetEvents()) { Add-Name ($md.GetString($md.GetEventDefinition($h).Name)) "event@$tn" }
  }
  $pe.Dispose()
} finally { $fs.Dispose() }

$hash = (Get-FileHash $Dll -Algorithm SHA256).Hash
"客户端：$Dll"
"  SHA256 $($hash.Substring(0,8))…$($hash.Substring($hash.Length-4))  MVID $mvid  不同名字 $($names.Keys.Count) 个"

$uses = [System.Collections.Generic.Dictionary[string, string]]::new($cmp)
$count = [System.Collections.Generic.Dictionary[string, int]]::new($cmp)
foreach ($h in Select-String -Path (Join-Path $SrcDir '*.cs') -Pattern '[\u1F00-\u1FFF]{6,}' -AllMatches -CaseSensitive) {
  foreach ($m in $h.Matches) {
    if (-not $uses.ContainsKey($m.Value)) { $uses[$m.Value] = "$($h.Filename):$($h.LineNumber)"; $count[$m.Value] = 0 }
    $count[$m.Value]++
  }
}
$missing = @($uses.Keys | Where-Object { -not $names.ContainsKey($_) })
"插件源码：$SrcDir\*.cs  不同混淆名 $($uses.Count) 个，找不到 $($missing.Count) 个"
$byFile = $missing | Group-Object { $uses[$_].Split(':')[0] } | Sort-Object Count -Descending
foreach ($g in $byFile) { "  $($g.Name)：$($g.Count) 个" }
if ($missing.Count -gt 0 -and $missing.Count -le 60) { foreach ($k in $missing) { "  MISSING $k  首次出现 $($uses[$k])" } }
foreach ($q in ($Show -split ',' | ForEach-Object { $_.Trim(" '`"") } | Where-Object { $_ })) { "$q -> " + $(if ($names.ContainsKey($q)) { $names[$q] -join ', ' } else { '不存在' }) }
if ($missing.Count -gt 0) { exit 1 }
