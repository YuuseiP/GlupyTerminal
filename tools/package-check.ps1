# 发布包自查：包里不该有的东西一个都不能有，该有的一个都不能少。打包脚本压缩前会调用；也可以单独查一个解压好的文件夹。
# 用法：pwsh -File tools/package-check.ps1 <文件夹>
# 不该有：本机数据（captures、账号快照、对局记录）、游戏数据表、研究用的文件夹（fast、core、tables、learn 等）、
#         决策程序里的游戏混淆名（说明混进了不属于本项目的代码）、这台电脑的用户目录和仓库路径、密钥文件
param([Parameter(Mandatory)][string]$Dir)
$ErrorActionPreference = 'Stop'
$full = (Resolve-Path -LiteralPath $Dir).Path.TrimEnd('\')
$problems = [Collections.Generic.List[string]]::new()
$badFolder = 'captures', 'fast', 'core', 'tables', 'game-tables', 'learn', 'results', 'extract', 'autotest', 'samples', 'obj', 'bin', 'docs', '.git', '.agents', '.claude', '.agentdocs.git'
$badFile = '^(own.*\.txt|ib.*\.json|bd2db\.json|names\.json|.*\.(b64|jsonl|db|pdb|log|env|pem|key|pfx))$'
$root = Split-Path -Parent $PSScriptRoot
$latin = [Text.Encoding]::Latin1
# 同一段路径在文件里可能是 UTF-8 或 UTF-16，分隔符可能是 \ 、\\ 或 /
$paths = foreach ($p in @($env:USERPROFILE, $root) | Where-Object { $_ }) {
    foreach ($t in $p, $p.Replace('\', '\\'), $p.Replace('\', '/')) { $latin.GetString([Text.Encoding]::UTF8.GetBytes($t)); $latin.GetString([Text.Encoding]::Unicode.GetBytes($t)) }
}
# 混淆名：连续的希腊扩展字符。源码和程序里的标识符都是 UTF-8；不查 UTF-16，.NET 运行时里的数值表会误报
$obf = [regex]::new('(?:\xe1[\xbc-\xbf][\x80-\xbf]){8,}')
$files = @(Get-ChildItem -LiteralPath $full -Recurse -File -Force)
foreach ($f in $files) {
    $rel = $f.FullName.Substring($full.Length + 1)
    $parts = $rel.Split('\')
    $hit = @($parts | Select-Object -SkipLast 1 | Where-Object { $_ -in $badFolder })
    if ($hit.Count) { $problems.Add("不该有的文件夹 $($hit[0])：$rel") }
    if ($f.Name -match $badFile) { $problems.Add("不该有的文件：$rel") }
    if ($rel -like 'runtime\node\*' -or $rel -like 'runtime\bepinex\*') { continue }   # 官方原版，打包时已核对哈希
    $text = $latin.GetString([IO.File]::ReadAllBytes($f.FullName))
    foreach ($p in $paths) { if ($text.IndexOf($p, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $problems.Add("写着这台电脑的路径：$rel"); break } }
    if (($rel -like 'tools\soul\*' -or $rel -like 'runtime\soul\*') -and $obf.IsMatch($text)) { $problems.Add("决策程序里有游戏混淆名：$rel") }
}
foreach ($need in '格鲁菲终端.exe', 'plugin\AccountSnapshot.dll', 'ui\index.html', 'ui\logo.png', 'runtime\node\node.exe', 'runtime\bepinex\BepInEx_x64_5.4.22.0.zip',
    'runtime\soul\soul-decide.exe', 'runtime\soul\policy.txt', 'runtime\soul\policy-info.json', 'runtime\soul\LICENSE.dotnet.txt', 'runtime\soul\THIRD-PARTY-NOTICES.dotnet.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $full $need))) { $problems.Add("缺 $need") }
}
if ($problems.Count) { throw "发布包自查没过（$($problems.Count) 处）：`n" + ($problems -join "`n") }
Write-Host "发布包自查通过：$($files.Count) 个文件"
