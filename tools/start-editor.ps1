<#
  start-editor.ps1 - 启动存档编辑器（ShuiHuEdit.exe）

  做三件事：
    1) 定位编辑器 exe：便携包用 <根>\editor\ShuiHuEdit.exe；开发仓库用
       <根>\editor\src\ShuiHuEdit.App\bin\Release\net48\ShuiHuEdit.exe
    2) 检查 .NET Framework 4.8（Win10 1903+ / Win11 自带；缺失时给安装提示）
    3) 启动，并把游戏目录通过 --game 传进去（编辑器会记住上次目录）

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\start-editor.ps1
    ... -File tools\start-editor.ps1 -NoStart          # 只检查，不启动
    ... -File tools\start-editor.ps1 -GameDir D:\ShuiHu
    ... -File tools\start-editor.ps1 -Exe <自定义 exe 路径>

  游戏目录（-GameDir）缺省：便携包用 <根>\game；开发仓库用 <根>\out\game。
#>
[CmdletBinding()]
param(
    [string]$GameDir = '',
    [string]$Exe = '',
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'

# 脚本在 tools\ 则根 = 上一层；否则（直接放在包根）根 = 脚本目录
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = if ((Split-Path -Leaf $scriptDir) -ieq 'tools') { Split-Path -Parent $scriptDir } else { $scriptDir }

function Info([string]$m) { Write-Host ("[editor] " + $m) }
function Warn([string]$m) { Write-Host ("[WARN] " + $m) -ForegroundColor Yellow }
function Fail([string]$m) { Write-Host ("[FAIL] " + $m) -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- 1) exe
$candidates = @()
if ($Exe) { $candidates += $Exe }
$candidates += @(
    (Join-Path $root 'editor\ShuiHuEdit.exe'),
    (Join-Path $root 'editor\src\ShuiHuEdit.App\bin\Release\net48\ShuiHuEdit.exe')
)
$exePath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $exePath) {
    Fail ("找不到 ShuiHuEdit.exe。开发仓库请先跑 build\build-editor.bat；便携包请确认 editor\ShuiHuEdit.exe 存在。`n        已查找：`n        " + ($candidates -join "`n        "))
}
$exePath = (Resolve-Path -LiteralPath $exePath).Path
Info ("exe    : " + $exePath)

# 便携包布局：exe 同级应有 ShuiHuEdit.Core.dll
$coreDll = Join-Path (Split-Path -Parent $exePath) 'ShuiHuEdit.Core.dll'
if (-not (Test-Path -LiteralPath $coreDll)) {
    Warn ("缺少 ShuiHuEdit.Core.dll（应与 exe 同目录）：" + $coreDll)
}

# ---------------------------------------------------------------- 2) .NET Framework 4.8
$need = 528040  # 4.8 的 Release 值（528040 = 4.8，528049 = 4.8.1）
$release = 0
try {
    $k = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction Stop
    if ($k.Release) { $release = [int]$k.Release }
} catch { }
if ($release -lt $need) {
    Warn ("未检测到 .NET Framework 4.8（当前 Release=" + $release + "）。Win10 1903+ / Win11 自带；" +
          "旧系统请装：https://dotnet.microsoft.com/download/dotnet-framework/net48")
} else {
    Info ("clr    : .NET Framework 4.8+（Release " + $release + "）")
}

# ---------------------------------------------------------------- 3) 游戏目录
if (-not $GameDir) {
    $pkgGame = Join-Path $root 'game'
    $devGame = Join-Path $root 'out\game'
    if (Test-Path -LiteralPath $pkgGame) { $GameDir = $pkgGame }
    elseif (Test-Path -LiteralPath $devGame) { $GameDir = $devGame }
}
if ($GameDir) {
    if (-not (Test-Path -LiteralPath $GameDir)) { Warn ("游戏目录不存在：" + $GameDir) }
    else {
        $GameDir = (Resolve-Path -LiteralPath $GameDir).Path
        Info ("gamedir: " + $GameDir)
    }
} else {
    Info 'gamedir: （未指定；启动后在工具条里选游戏目录）'
}

# ---------------------------------------------------------------- 4) 启动
$argList = @()
if ($GameDir -and (Test-Path -LiteralPath $GameDir)) { $argList += @('--game', $GameDir) }

if ($NoStart) {
    Info '（-NoStart：不启动）'
    exit 0
}

Info '启动编辑器…'
# 用 `cmd /c start` 而不是 Start-Process：后者在本机某些「非交互/重定向」上下文里会阻塞
# （实测：从被捕获输出的宿主进程里调 Start-Process 会卡在创建进程，且不报错）。
# `start` 走 ShellExecute，立即返回，编辑器独立于本控制台生命周期。
$cmdLine = 'start "" "' + $exePath + '"'
if ($argList.Count -gt 0) {
    $quoted = @()
    foreach ($a in $argList) { $quoted += ('"' + $a + '"') }
    $cmdLine = $cmdLine + ' ' + ($quoted -join ' ')
}
$null = & cmd.exe /c $cmdLine
if ($LASTEXITCODE -ne 0) {
    Warn ("启动命令返回 " + $LASTEXITCODE + "（编辑器可能仍已启动，请检查窗口）")
}
Info '已启动（编辑器窗口应该已出现）'
exit 0