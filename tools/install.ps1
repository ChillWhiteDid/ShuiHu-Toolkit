<#
  install.ps1 - 把中间层 DLL 注册成当前用户的 CLSID_DirectDraw 处理器。

  原理：COM 查类时 HKCR 是 HKLM\Software\Classes 与 HKCU\Software\Classes 的合并视图，
        当前用户优先。所以只写 HKCU 就能覆盖系统的 ddraw.dll，且不需要管理员。
        DLL 内部按进程名白名单生效，其它程序自动转发回 system32\ddraw.dll。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\install.ps1
    powershell ... -File tools\install.ps1 -Show
    powershell ... -File tools\install.ps1 -Dll D:\Layer\bin\ShuiHuDDraw.dll -GameDir D:\ShuiHu

  说明：-Dll 缺省用「脚本所在树」的 bin\ShuiHuDDraw.dll（开发仓库 = 仓库根\bin，
        便携包 = 解压目录\bin）；-GameDir 只用于找游戏目录里的「音乐环境注册.reg」，可省略。

  注册范围：默认只写 32 位注册表视图（Wow6432Node，32 位游戏读这里）。
            64 位视图**不写**——本 DLL 是 32 位，写进 64 位视图会让 64 位程序加载失败。
            -AllViews 仅用于兼容旧行为/排查。
#>
[CmdletBinding()]
param(
    [switch]$Show,
    [switch]$AllViews,
    [string]$Dll = '',
    [string]$GameDir = ''
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
# 开发仓库里脚本在 tools\ 下 → 仓库根在上一层；便携包里脚本就在解压目录根 → 根就是脚本所在目录
$root = if ((Split-Path $scriptDir -Leaf) -ieq 'tools') { Split-Path -Parent $scriptDir } else { $scriptDir }
$dll  = if ($Dll) { [IO.Path]::GetFullPath($Dll) } else { Join-Path $root 'bin\ShuiHuDDraw.dll' }
if (-not $GameDir) {
    $GameDir = if (Test-Path -LiteralPath (Join-Path $root 'out\game')) { Join-Path $root 'out\game' } else { Join-Path $root 'game' }
}
$GameDir = [IO.Path]::GetFullPath($GameDir)
$CLSID = '{D7B70EE0-4340-11CF-B063-0020AFC2CD35}'
$keyPath = "HKCU\Software\Classes\CLSID\$CLSID\InprocServer32"
$keyRoot = "HKCU\Software\Classes\CLSID\$CLSID"
# 默认只写 32 位视图（游戏是 32 位进程，只读 Wow6432Node）。
# 64 位视图只在 -AllViews 时写（旧版兼容；写进去会让 64 位程序尝试加载 32 位 DLL 而失败）。
$keyPath32 = "HKCU\Software\Classes\Wow6432Node\CLSID\$CLSID\InprocServer32"
$keyRoot32 = "HKCU\Software\Classes\Wow6432Node\CLSID\$CLSID"
$backupDir = if (Test-Path -LiteralPath (Join-Path $root 'out')) { Join-Path $root 'out\backup' } else { Join-Path $root 'backup' }

# 统一用 cmd /c 调 reg：避免 PowerShell 把 reg.exe 的 stderr 变成异常
function RegQuery([string]$k) {
    $lines = & cmd /c "reg query `"$k`" 2>nul"
    return @{ Code = $LASTEXITCODE; Lines = @($lines) }
}

function Show-State {
    Write-Host "CLSID : $CLSID"
    Write-Host "DLL   : $dll  (exists=$(Test-Path -LiteralPath $dll))"
    $r32 = RegQuery $keyPath32
    if ($r32.Code -eq 0) {
        Write-Host "HKCU  : 已注册（Wow6432Node / 32 位视图，游戏读这个）"
        $r32.Lines | Where-Object { $_ -match 'REG_' } | ForEach-Object { Write-Host ("        " + $_.Trim()) }
    } else {
        Write-Host "HKCU  : Wow6432Node 未注册（游戏不会走中间层！）"
    }
    $r = RegQuery $keyPath
    if ($r.Code -eq 0) {
        Write-Host "HKCU  : [注意] 64 位视图也有注册（旧版本遗留）——会让 64 位程序加载 32 位 DLL 失败"
        Write-Host "        建议跑一次 uninstall.ps1 清掉，再重新 install.ps1（新版只写 32 位视图）"
    }
}

if ($Show) { Show-State; exit 0 }

if (-not (Test-Path -LiteralPath $dll)) { Write-Host "MISSING: $dll"; exit 2 }

# InMM 音乐层环境：_inmm.dll 需要 HKCU\Software\irori\_inmm.dll 才肯工作（否则游戏里没 BGM）
# 游戏目录自带 音乐环境注册.reg，缺就导入（只写 HKCU，可回退）
$regFile = Join-Path $GameDir '音乐环境注册.reg'
if ((Test-Path -LiteralPath $regFile) -and -not (Test-Path 'HKCU:\Software\irori')) {
    & cmd /c "reg import `"$regFile`" >nul 2>nul"
    if ($LASTEXITCODE -eq 0) { Write-Host "inmm: 已导入 HKCU\Software\irori（音乐环境）" }
    else { Write-Host "inmm: 导入音乐环境注册.reg 失败（不影响画面，只有 BGM 会静音）" }
} else {
    Write-Host "inmm: HKCU\Software\irori 已存在（或缺少 reg 文件），跳过"
}
if (-not (Test-Path -LiteralPath $backupDir)) { New-Item -ItemType Directory -Path $backupDir -Force | Out-Null }
$bak = Join-Path $backupDir 'hkcu-clsid-directdraw-before.reg'
if ((RegQuery $keyRoot).Code -eq 0) {
    & cmd /c "reg export `"$keyRoot`" `"$bak`" /y >nul 2>nul"
    if (Test-Path -LiteralPath $bak) { Write-Host "backup: $bak" }
}
$bak32 = Join-Path $backupDir 'hkcu-clsid-directdraw-before-wow6432.reg'
if ((RegQuery $keyRoot32).Code -eq 0) {
    & cmd /c "reg export `"$keyRoot32`" `"$bak32`" /y >nul 2>nul"
    if (Test-Path -LiteralPath $bak32) { Write-Host "backup: $bak32" }
}

# 默认只写 32 位视图（游戏是 32 位进程，读 Wow6432Node）。
# 64 位视图可选（-AllViews）；写进去会让 64 位程序尝试加载 32 位 DLL 而失败，正常不要写。
$views = @(@{ p = $keyPath32; root = $keyRoot32 })
if ($AllViews) { $views += @{ p = $keyPath; root = $keyRoot } }
foreach ($kp in $views) {
    & cmd /c "reg add `"$($kp.p)`" /ve /t REG_SZ /d `"$dll`" /f >nul 2>nul"
    if ($LASTEXITCODE -ne 0) { Write-Host ("FAILED: reg add (default) " + $kp.p); exit 3 }
    & cmd /c "reg add `"$($kp.p)`" /v ThreadingModel /t REG_SZ /d Both /f >nul 2>nul"
    if ($LASTEXITCODE -ne 0) { Write-Host ("FAILED: reg add ThreadingModel " + $kp.p); exit 3 }
}

Write-Host "installed."
Show-State
exit 0