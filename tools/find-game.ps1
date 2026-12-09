# 找 BD2 游戏目录（含 BrownDust II.exe 的文件夹），给 install-plugin.ps1 等脚本 dot-source 用。
# Windows PowerShell 5.1 / PowerShell 7 都能用；文件存成带 BOM 的 UTF-8，PowerShell 5.1 读中文才不乱码。
# 查找顺序：-GameDir 参数 → 正在运行的游戏进程 → 官方启动器注册表 → 各盘的默认安装位置。

function Test-BD2GameDir([string]$Dir) {
    if (-not $Dir) { return $false }
    return (Test-Path -LiteralPath (Join-Path $Dir 'BrownDust II.exe') -PathType Leaf)
}

function Find-BD2GameDir([string]$Hint = '') {
    if ($Hint) {
        if (Test-BD2GameDir $Hint) { return (Resolve-Path -LiteralPath $Hint).Path }
        return $null
    }
    # 1. 游戏正在运行：取进程路径
    foreach ($p in @(Get-Process -Name 'BrownDust II' -ErrorAction SilentlyContinue)) {
        try {
            $d = Split-Path -Parent $p.Path
            if (Test-BD2GameDir $d) { return $d }
        } catch { }
    }
    # 2. 官方启动器装游戏时写的注册表：HKCU\SOFTWARE\Neowiz\BrownDust2Starter\<游戏编号>\path
    foreach ($k in @(Get-ChildItem 'HKCU:\SOFTWARE\Neowiz\BrownDust2Starter' -ErrorAction SilentlyContinue)) {
        $d = (Get-ItemProperty -LiteralPath $k.PSPath -ErrorAction SilentlyContinue).path
        if (Test-BD2GameDir $d) { return $d }
    }
    # 3. 各盘的默认安装位置
    foreach ($drv in @(Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue)) {
        foreach ($rel in 'Neowiz\Browndust2\BrownDust2_10000002', 'Program Files\Neowiz\Browndust2\BrownDust2_10000002') {
            $d = Join-Path $drv.Root $rel
            if (Test-BD2GameDir $d) { return $d }
        }
    }
    return $null
}
