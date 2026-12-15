# 编译决策程序，输出 soul-decide.exe（win-x64 自包含单文件，玩家机器不用装 .NET）、policy.txt、policy-info.json 和网络文件
# 用法：pwsh -ExecutionPolicy Bypass -File tools/soul/build.ps1 -Out <文件夹>
param([Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$work = Join-Path ([IO.Path]::GetTempPath()) ('soul-build-' + [guid]::NewGuid().ToString('N'))
try {
    # 中间文件放到临时目录，不留在源码旁边
    New-Item -ItemType Directory $work | Out-Null
    Copy-Item (Join-Path $PSScriptRoot '*.cs'), (Join-Path $PSScriptRoot 'soul-decide.csproj'), (Join-Path $PSScriptRoot 'runtimeconfig.template.json') $work
    & dotnet publish (Join-Path $work 'soul-decide.csproj') -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:PublishTrimmed=true `
        -o (Join-Path $work 'publish') -v quiet --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE" }
    New-Item -ItemType Directory $Out -Force | Out-Null
    Copy-Item (Join-Path $work 'publish/soul-decide.exe') $Out -Force
    Copy-Item (Join-Path $PSScriptRoot 'policy.txt'), (Join-Path $PSScriptRoot 'policy-info.json') $Out -Force
    # policy.txt 里用到的网络文件都要有，缺一个就停
    $nets = Select-String -Path (Join-Path $PSScriptRoot 'policy.txt') -Pattern '^[^#]*brain:([^@\s]+)' | ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique
    foreach ($n in $nets) { Copy-Item (Join-Path $PSScriptRoot $n) $Out -Force }
    Get-ChildItem $Out | ForEach-Object { '{0,-20} {1,8:N0} KB' -f $_.Name, ($_.Length / 1KB) }
}
finally {
    if (Test-Path $work) { Remove-Item $work -Recurse -Force }
}
