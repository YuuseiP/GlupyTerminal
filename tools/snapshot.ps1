param(
    [ValidateSet('Build','Install','Capture','Status','Publish')][string]$Action = 'Status',
    [string]$GameDir,
    [int]$TimeoutSeconds = 90,
    [switch]$Release   # 发布包用：/define:RELEASE（去掉只给开发用的指令），输出到 captures/build/release/，不覆盖本机开发版
)
$ErrorActionPreference = 'Stop'
$store = Join-Path (Split-Path $PSScriptRoot -Parent) 'captures'
$output = Join-Path $store 'account'
$build = Join-Path $store 'build'
$reportPath = Join-Path $PSScriptRoot 'snapshot_report.py'
if ($Action -in 'Status','Publish') {
    $latest = Get-ChildItem -LiteralPath $output -Filter 'account-*.json' -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1
    if (-not $latest) { Write-Output '尚无账号快照'; return }
    $data = Get-Content -Raw -Encoding UTF8 -LiteralPath $latest.FullName | ConvertFrom-Json
    if ($data.schema -notin 2,3) { throw '未知快照版本，不作为正式数据' }
    if ($data.characters.Count -ne $data.characterCount -or $data.gear.Count -ne $data.gearCount -or
        ($data.schema -eq 3 -and $data.costumes.Count -ne $data.costumeCount)) { throw '条目数量与清单不符' }
    [string[]]$publishArgs = @()
    if ($Action -eq 'Publish') { $publishArgs += '--publish-latest' }
    if ($Action -eq 'Publish' -and $data.generator -notin '1.2.0','1.3.0','1.3.1','1.3.2','1.3.3','1.3.4','1.3.5') { throw '最新快照版本不支持配装器' }
    python -X utf8 $reportPath --check-only @publishArgs $latest.FullName
    $valid = $LASTEXITCODE -eq 0
    $reportDir = Join-Path $output $latest.BaseName
    $tables = @('角色白值.csv','装备数值.csv')
    if ($data.schema -eq 3) { $tables += '当前绑定面板.csv','潜能节点.csv','换绑对比.csv' }
    if ($data.generator -in '1.3.0','1.3.1','1.3.2','1.3.3','1.3.4','1.3.5') { $tables += '账号资源.csv' }
    $exported = @($tables | Where-Object { Test-Path -LiteralPath (Join-Path $reportDir $_) -PathType Leaf }).Count
    [pscustomobject]@{ File=$latest.FullName; Schema=$data.schema; Generator=$data.generator; CapturedAt=$data.capturedAt;
        Characters=$data.characterCount; Costumes=$data.costumeCount; Gear=$data.gearCount;
        Validation=$(if (-not $valid) { '未通过' } elseif ($data.schema -eq 3 -and -not $data.generator) { '旧版预览' } else { '通过' });
        Tables="$exported/$($tables.Count)" }
    if (-not $valid) { throw '最新原始快照未通过报表校验' }
    return
}
if ($Action -eq 'Capture') {
    [void](New-Item -ItemType Directory -Force -Path $output)
    $before = @(Get-ChildItem -LiteralPath $output -Filter 'account-*.json').Name
    [IO.File]::WriteAllText((Join-Path $output 'request.snapshot'), '')
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Seconds 1
        $new = @(Get-ChildItem -LiteralPath $output -Filter 'account-*.json' | Where-Object Name -NotIn $before)
        if ($new.Count -gt 0) {
            $latest = $new | Sort-Object Name -Descending | Select-Object -First 1
            python -X utf8 $reportPath --publish-latest $latest.FullName
            if ($LASTEXITCODE -ne 0) { throw '快照校验失败，未完成导出' }
            & $PSCommandPath -Action Status
            return
        }
    } while ([DateTime]::UtcNow -lt $deadline)
    throw '没有新快照。请确认已安装插件、重启游戏并进入账号主界面；检查 BepInEx/LogOutput.log。'
}
. (Join-Path $PSScriptRoot 'find-game.ps1')
$found = Find-BD2GameDir $GameDir
if (-not $found) { throw '找不到游戏目录：请使用 -GameDir 指定含 BrownDust II.exe 的游戏目录' }
$GameDir = $found
$managed = Join-Path $GameDir 'BrownDust II_Data\Managed'
$assembly = Join-Path $managed 'Assembly-CSharp.dll'
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) { throw "游戏目录或客户端程序集无效：$assembly" }
# 已适配的客户端：游戏更新后照 docs/planner/game-update.md 重新适配，再改这一行
$verifiedSha256 = 'A7041E00131CBB213EAD8193D9FDDFF15A5B79E7B2BCCB4C16588FC9E481C9BA'
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $assembly).Hash -ne $verifiedSha256) { throw '客户端版本未经验证，拒绝构建或安装' }
[void](New-Item -ItemType Directory -Force -Path $build)
$binary = Join-Path $build 'AccountSnapshot.dll'
if ($Release) { if ($Action -ne 'Build') { throw '-Release 只用于 Build（打发布包）' }; $binary = Join-Path $build 'release\AccountSnapshot.dll'; [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $binary)) }
$defines = @(); if ($Release) { $defines += '/define:RELEASE' }
# 插件运行时按 MVID 核对客户端（不符就停用并弹窗，tools/VersionGuard.cs）：MVID 从刚核对过哈希的这份 DLL 读出，编译进 ClientLock，不再手抄
# PowerShell 7（.NET Core）不支持 ReflectionOnlyLoadFrom，改用 System.Reflection.Metadata 只读元数据；Windows PowerShell 5 照旧
if ($PSVersionTable.PSEdition -eq 'Core') {
    $stream = [IO.File]::OpenRead($assembly)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $mvid = $md.GetGuid($md.GetModuleDefinition().Mvid).ToString()
        $pe.Dispose()
    } finally { $stream.Dispose() }
} else {
    $mvid = [Reflection.Assembly]::ReflectionOnlyLoadFrom($assembly).ManifestModule.ModuleVersionId.ToString()
}
$lockSource = Join-Path $build 'ClientLock.g.cs'
[IO.File]::WriteAllText($lockSource, "// 由 tools/snapshot.ps1 编译时生成，勿手改：插件适配的客户端版本`r`ninternal static class ClientLock`r`n{`r`n    internal const string Mvid = `"$mvid`";`r`n    internal const string Sha256 = `"$verifiedSha256`";`r`n}`r`n", [Text.UTF8Encoding]::new($false))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = @('mscorlib','System','System.Core','netstandard','UnityEngine','UnityEngine.CoreModule','Unity.InputSystem','Unity.Timeline','Newtonsoft.Json','Assembly-CSharp','Google.Protobuf') | ForEach-Object { '/reference:' + (Join-Path $managed ($_ + '.dll')) }
$refs += '/reference:' + (Join-Path $GameDir 'BepInEx\core\BepInEx.dll')
$refs += '/reference:' + (Join-Path $GameDir 'BepInEx\core\0Harmony.dll')
$refs += @('UnityEngine.IMGUIModule','UnityEngine.TextRenderingModule','UnityEngine.UI','System.Memory','TheraBytes.BetterUi.Runtime','UnityEngine.UIModule','UnityEngine.AIModule','UnityEngine.PhysicsModule') | ForEach-Object { '/reference:' + (Join-Path $managed ($_ + '.dll')) }
& $compiler /nologo /noconfig /nostdlib+ /codepage:65001 /target:library ('/out:' + $binary) @defines @refs (Join-Path $PSScriptRoot 'AccountSnapshot.cs') (Join-Path $PSScriptRoot 'GearAssistant.cs') (Join-Path $PSScriptRoot 'GearOps.cs') (Join-Path $PSScriptRoot 'GearOpen.cs') (Join-Path $PSScriptRoot 'GearVerify.cs') (Join-Path $PSScriptRoot 'AssistantUI.cs') (Join-Path $PSScriptRoot 'FishingAssistant.cs') (Join-Path $PSScriptRoot 'NetProxy.cs') (Join-Path $PSScriptRoot 'DailyRunner.cs') (Join-Path $PSScriptRoot 'DailyTasks.cs') (Join-Path $PSScriptRoot 'DailySettle.cs') (Join-Path $PSScriptRoot 'DailySettleHunt.cs') (Join-Path $PSScriptRoot 'DailySettleClaim.cs') (Join-Path $PSScriptRoot 'DailyRemain.cs') (Join-Path $PSScriptRoot 'DailyGear.cs') (Join-Path $PSScriptRoot 'DailyMyRoom.cs') (Join-Path $PSScriptRoot 'Friendship.cs') (Join-Path $PSScriptRoot 'GachaLog.cs') (Join-Path $PSScriptRoot 'SoulWager.cs') (Join-Path $PSScriptRoot 'SoulAutoCore.cs') (Join-Path $PSScriptRoot 'SoulAuto.cs') (Join-Path $PSScriptRoot 'SoulTables.cs') (Join-Path $PSScriptRoot 'VersionGuard.cs') (Join-Path $PSScriptRoot 'GearMeltGuard.cs') (Join-Path $PSScriptRoot 'DailyEventShop.cs') (Join-Path $PSScriptRoot 'DailyBattle.cs') (Join-Path $PSScriptRoot 'DailyEventPlay.cs') (Join-Path $PSScriptRoot 'DailyEvents.cs') (Join-Path $PSScriptRoot 'DailyReport.cs') (Join-Path $PSScriptRoot 'DailyCraft.cs') (Join-Path $PSScriptRoot 'TradeData.cs') (Join-Path $PSScriptRoot 'TradeGame.cs') (Join-Path $PSScriptRoot 'TradeRunner.cs') (Join-Path $PSScriptRoot 'TradeTalent.cs') (Join-Path $PSScriptRoot 'MapRun.cs') (Join-Path $PSScriptRoot 'NetLost.cs') (Join-Path $PSScriptRoot 'TradeTest.cs') (Join-Path $PSScriptRoot 'PackCache.cs') $lockSource
if ($LASTEXITCODE -ne 0) { throw '编译失败，未安装' }
if ($Action -eq 'Build') {
    # 本机开发版编译完就挂上「等游戏关闭再装」：游戏没开立刻装，开着就等关了装；同一时间只留一个在等，装的是关游戏那一刻最新的一份（发布版 -Release 不装）
    if (-not $Release) { Start-Process pwsh -WindowStyle Hidden -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'install-plugin-when-closed.ps1')) }
    Write-Output $binary; return
}
# 安装交给 install-plugin.ps1：检查 BepInEx、备份旧 DLL、只改快照目录这一项（以前这里会把整份 cfg 重写成只剩导出目录）
& (Join-Path $PSScriptRoot 'install-plugin.ps1') -GameDir $GameDir -Dll $binary
if ($LASTEXITCODE -ne 0) { throw "安装失败（install-plugin.ps1 退出码 $LASTEXITCODE）" }
