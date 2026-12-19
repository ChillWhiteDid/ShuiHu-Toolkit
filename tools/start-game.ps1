<#
  start-game.ps1 - 启动游戏（自动选 exe + BGM 前置检查 + 临时接管注册）

  接管模式（默认）：
    启动前把 HKCU 的 32 位视图 CLSID_DirectDraw 指向本包的 bin\ShuiHuDDraw.dll，
    游戏退出后由隐藏的清理进程自动删除（恢复注册表原状）。
    目的：让「接管」只在游戏运行期间存在，不长期影响本机其它 32 位程序。

  -Persist：常驻模式，退出后不清理（等价于先跑 install.bat；适合想直接双击游戏 exe 的人）。

  exe 选择优先级：
    1) <游戏目录>\ShuiHu_org.exe   —— 原版（未打 InMM 音频补丁）
    2) 若没有 ShuiHu_org.exe 但有 ShuiHu.org → 复制成 ShuiHu_org.exe 再用（白名单按 exe 名生效）
    3) 否则用 <游戏目录>\ShuiHu.exe

  BGM：中间层自己播（bin\shim.ini 的 bgm=1，默认开）：
    - 优先 Music\*.cue + cue 指向的 *.bin（CD 镜像，按轨表读 CD-DA PCM）
    - 其次 Music\TrackNN.mp3（系统 MCI mpegvideo 解码）
    - 都没有 → 静音（不阻塞游戏）

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\start-game.ps1
    powershell ... -File tools\start-game.ps1 -NoStart          # 只看选择与检查结果，不启动
    powershell ... -File tools\start-game.ps1 -Persist          # 常驻注册（退出后不清理）
    powershell ... -File tools\start-game.ps1 -Exe ShuiHu.exe -Wait
    powershell ... -File tools\start-game.ps1 -GameDir D:\ShuiHu

  游戏目录（-GameDir）：缺省开发仓库用 out\game，便携包用解压目录\game。
#>
[CmdletBinding()]
param(
    [string]$Exe = '',
    [string]$GameDir = '',
    [switch]$NoStart,
    [switch]$Wait,
    [switch]$Persist,
    # 内部参数：隐藏清理进程用
    [switch]$CleanupWatch,
    [int]$GamePid = 0
)
$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$scriptPath = $MyInvocation.MyCommand.Path
# 开发仓库里脚本在 tools\ 下 → 仓库根在上一层；便携包里脚本就在解压目录根 → 根就是脚本所在目录
$root = if ((Split-Path $scriptDir -Leaf) -ieq 'tools') { Split-Path -Parent $scriptDir } else { $scriptDir }
$dll = Join-Path $root 'bin\ShuiHuDDraw.dll'
$CLSID  = '{D7B70EE0-4340-11CF-B063-0020AFC2CD35}'
# 只写 32 位视图：32 位游戏（以及所有 32 位进程）读 Wow6432Node；64 位进程保持系统 ddraw 不动
$key32  = "HKCU\Software\Classes\Wow6432Node\CLSID\$CLSID"
# 64 位视图仅用于清理旧版本 install.ps1 可能留下的残留
$key64  = "HKCU\Software\Classes\CLSID\$CLSID"
$lockFile = Join-Path $root 'bin\session.json'

# ---------------------------------------------------------------- 注册表小工具
function Reg-QueryDefault([string]$inprocKey) {
    $out = & cmd /c "reg query `"$inprocKey`" /ve 2>nul"
    if ($LASTEXITCODE -ne 0) { return $null }
    foreach ($line in @($out)) {
        if ($line -match 'REG_SZ\s+(.+)$') { return $Matches[1].Trim() }
    }
    return $null
}

function Set-ShimReg([string]$dllPath) {
    & cmd /c "reg add `"$key32\InprocServer32`" /ve /t REG_SZ /d `"$dllPath`" /f >nul 2>nul"
    if ($LASTEXITCODE -ne 0) { throw "reg add 失败（默认值）: $key32" }
    & cmd /c "reg add `"$key32\InprocServer32`" /v ThreadingModel /t REG_SZ /d Both /f >nul 2>nul"
    if ($LASTEXITCODE -ne 0) { throw "reg add 失败（ThreadingModel）: $key32" }
}

function Remove-ShimReg {
    foreach ($k in @($key32, $key64)) {
        if ($null -ne (Reg-QueryDefault "$k\InprocServer32")) {
            & cmd /c "reg delete `"$k`" /f >nul 2>nul" | Out-Null
        }
    }
}

function Restore-ShimReg([string]$prevDll) {
    # 运行前本来就有指向别处的注册（例如常驻安装/其它包装器）→ 还原；否则删除
    if ($prevDll) {
        Set-ShimReg $prevDll
        Write-Host ("  已恢复原注册: " + $prevDll)
    } else {
        Remove-ShimReg
        Write-Host '  已删除临时接管注册'
    }
}

function Read-Lock {
    if (-not (Test-Path -LiteralPath $lockFile)) { return $null }
    try { return (Get-Content -LiteralPath $lockFile -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { return $null }
}

# ---------------------------------------------------------------- 清理进程模式
if ($CleanupWatch) {
    $wlog = Join-Path $root 'bin\cleanup-watch.log'
    function WLog([string]$m) {
        try { Add-Content -LiteralPath $wlog -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $m) -Encoding UTF8 } catch { }
    }
    WLog ("start pid=$GamePid script=$scriptPath")
    $lock = Read-Lock
    # 若已经不是本次会话（用户又启动了一次），本次不清理，交给新会话
    if (-not $lock) { WLog 'no lock -> exit'; exit 0 }
    if ([int]$lock.pid -ne $GamePid) { WLog ("lock pid=" + $lock.pid + " != $GamePid -> exit"); exit 0 }
    if ($GamePid -gt 0) {
        try {
            $gp = [Diagnostics.Process]::GetProcessById($GamePid)
            WLog 'waiting for game exit'
            $gp.WaitForExit()
            WLog 'game exited'
        } catch { WLog ('GetProcessById/WaitForExit 失败: ' + $_.Exception.Message) }
    }
    Start-Sleep -Milliseconds 800          # 等游戏进程彻底退出（句柄/文件释放）
    Restore-ShimReg ([string]$lock.prev)
    Remove-Item -LiteralPath $lockFile -Force -ErrorAction SilentlyContinue
    WLog 'cleanup done'
    exit 0
}

# ---------------------------------------------------------------- 游戏目录 / exe
if (-not $GameDir) {
    $GameDir = if (Test-Path -LiteralPath (Join-Path $root 'out\game')) { Join-Path $root 'out\game' } else { Join-Path $root 'game' }
}
$game = [IO.Path]::GetFullPath($GameDir)
$ini  = Join-Path $root 'bin\shim.ini'

if (-not (Test-Path -LiteralPath $game)) { Write-Host ("[FAIL] 游戏副本不存在: " + $game); exit 2 }

if (-not $Exe) {
    $org   = Join-Path $game 'ShuiHu_org.exe'
    $orig  = Join-Path $game 'ShuiHu.org'
    $plain = Join-Path $game 'ShuiHu.exe'
    if (Test-Path -LiteralPath $org) {
        $Exe = 'ShuiHu_org.exe'
    } elseif (Test-Path -LiteralPath $orig) {
        Copy-Item -LiteralPath $orig -Destination $org -Force
        $Exe = 'ShuiHu_org.exe'
        Write-Host '  (没有 ShuiHu_org.exe，已从 ShuiHu.org 复制一份)'
    } elseif (Test-Path -LiteralPath $plain) {
        $Exe = 'ShuiHu.exe'
    } else {
        Write-Host ('[FAIL] 目录里没有 ShuiHu_org.exe / ShuiHu.org / ShuiHu.exe: ' + $game); exit 2
    }
}
$exePath = Join-Path $game $Exe
if (-not (Test-Path -LiteralPath $exePath)) { Write-Host ('[FAIL] 找不到: ' + $exePath); exit 2 }

# ---------------------------------------------------------------- InMM 补丁判断
function Test-ImportsInmm([string]$path) {
    try {
        $b = [IO.File]::ReadAllBytes($path)
        $ascii = [Text.Encoding]::ASCII.GetString($b)
        return ($ascii.IndexOf('_INMM.dll', [StringComparison]::OrdinalIgnoreCase) -ge 0)
    } catch { return $false }
}
$isPatched = Test-ImportsInmm $exePath

# ---------------------------------------------------------------- BGM 检查
$inmmOn = $false
$bgmOn  = $true
if (Test-Path -LiteralPath $ini) {
    $txt = [IO.File]::ReadAllText($ini, [Text.Encoding]::Unicode)
    $m = [regex]::Match($txt, '(?m)^inmm=(\d)'); if ($m.Success) { $inmmOn = ($m.Groups[1].Value -ne '0') }
    $m = [regex]::Match($txt, '(?m)^bgm=(\d)');  if ($m.Success) { $bgmOn  = ($m.Groups[1].Value -ne '0') }
}
$musicDir = Join-Path $game 'Music'
$mp3s = @(Get-ChildItem -LiteralPath $musicDir -Filter '*.mp3' -ErrorAction SilentlyContinue)
$cdBin = $null; $cdCue = $null
foreach ($c in @(Get-ChildItem -LiteralPath $musicDir -Filter '*.cue' -ErrorAction SilentlyContinue)) {
    $ct = [IO.File]::ReadAllText($c.FullName, [Text.Encoding]::Default)
    $m = [regex]::Match($ct, '(?i)FILE\s+"([^"]+)"')
    if ($m.Success) {
        $cand = Join-Path $musicDir $m.Groups[1].Value
        if (Test-Path -LiteralPath $cand) { $cdCue = $c.Name; $cdBin = (Split-Path $cand -Leaf); break }
    }
}

Write-Host ''
Write-Host ('exe          : ' + $exePath)
Write-Host ('类型         : ' + $(if ($isPatched) { 'InMM 补丁版（导入 _INMM.dll）' } else { '原版（导入 WINMM.dll）' }))
Write-Host ('shim.ini     : bgm=' + [int]$bgmOn + '  inmm=' + [int]$inmmOn + $(if ($bgmOn) { '（bgm=1 时由中间层播，InMM 补丁会被跳过）' } else { '' }))
Write-Host ('BGM 音源     : ' + $(if ($cdBin) { 'CD 镜像 ' + $cdBin + ' + ' + $cdCue } else { '无（Music\ 里没有 *.cue + 对应 *.bin）' }))
Write-Host ('Music\*.mp3  : {0} 首' -f $mp3s.Count)
$bgm = '无'
if (-not $bgmOn) { $bgm = '无（shim.ini bgm=0）' }
elseif ($cdBin) { $bgm = '有：从 CD 镜像播 CD 音轨（优先）' }
elseif ($mp3s.Count -gt 0) { $bgm = '有：播 Music\TrackNN.mp3' }
else { $bgm = '无：Music\ 里既没有 CD 镜像（*.cue+*.bin）也没有 TrackNN.mp3，自行放入即可' }
Write-Host ('预计 BGM     : ' + $bgm)
Write-Host ''

if ($NoStart) { Write-Host '（-NoStart：不启动，也不注册）'; exit 0 }

# ---------------------------------------------------------------- 清理上次残留
$staleLock = Read-Lock
if ($staleLock) {
    $alive = $false
    try { $null = Get-Process -Id ([int]$staleLock.pid) -ErrorAction Stop; $alive = $true } catch { $alive = $false }
    if ($alive) {
        Write-Host ("[WARN] 已有一局在运行 (pid=" + $staleLock.pid + ")，本次不清理它的注册，继续启动新的一局")
    } else {
        Write-Host '上次会话未正常收尾：清理残留的临时接管注册'
        Restore-ShimReg ([string]$staleLock.prev)
        Remove-Item -LiteralPath $lockFile -Force -ErrorAction SilentlyContinue
    }
}

if (-not (Test-Path -LiteralPath $dll)) { Write-Host ("[FAIL] DLL 不存在: " + $dll); exit 2 }

# ---------------------------------------------------------------- 写入接管注册
$prevDll = Reg-QueryDefault "$key32\InprocServer32"
try {
    Set-ShimReg $dll
} catch {
    Write-Host ('[FAIL] ' + $_.Exception.Message)
    exit 3
}
Write-Host ('接管         : 已注册（仅 32 位视图） -> ' + $dll)
if (-not $Persist) { Write-Host '               （游戏退出后自动删除）' }
else { Write-Host '               （-Persist 常驻模式：退出后保留）' }
Write-Host ''

# ---------------------------------------------------------------- 启动游戏
Get-Process -Name 'ShuiHu*','_inmmserv' -ErrorAction SilentlyContinue |
    Where-Object { $_.ProcessName -ne 'ShuiHuEdit' } |
    ForEach-Object { try { $_.Kill() } catch { } }
Start-Sleep -Milliseconds 300
# 启动游戏：用 Start-Process（走 ShellExecute，不继承本脚本的 stdout/控制台句柄）。
# 若用 Process.Start / Start-Process -RedirectStandardOutput，子进程会继承外层管道，
# 导致 `powershell -File start-game.ps1 | Out-String` 之类的调用挂到游戏退出。
$gamePid = 0
try {
    $gp = Start-Process -FilePath $exePath -WorkingDirectory $game -PassThru
    $gamePid = [int]$gp.Id
} catch {
    Write-Host ('[FAIL] 启动失败: ' + $_.Exception.Message)
    Restore-ShimReg $prevDll
    exit 4
}
Write-Host ('已启动 pid=' + $gamePid)

if ($Wait) {
    try { (Get-Process -Id $gamePid -ErrorAction Stop).WaitForExit() } catch { }
    if (-not $Persist) { Restore-ShimReg $prevDll }
    exit 0
}

if ($Persist) { exit 0 }

# ---------------------------------------------------------------- 常驻隐藏清理进程
$lock = [ordered]@{ pid = $gamePid; prev = $prevDll; dll = $dll; started = (Get-Date).ToString('s') }
$lock | ConvertTo-Json -Compress | Set-Content -LiteralPath $lockFile -Encoding UTF8

$psExe = Join-Path $PSHOME 'powershell.exe'
# 用 Start-Process（ShellExecute，不继承句柄）启动隐藏的清理进程：
# 游戏退出后由它删除临时接管注册。
$spawned = $false
try {
    Start-Process -FilePath $psExe -WindowStyle Hidden -PassThru `
        -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "{0}" -CleanupWatch -GamePid {1}' -f $scriptPath, $gamePid) | Out-Null
    $spawned = $true
} catch {
    Write-Host ('[WARN] 启动清理进程失败（游戏退出后请运行 uninstall.bat 清理）: ' + $_.Exception.Message)
}
if ($spawned) { Write-Host '游戏退出后会自动清理临时接管注册。' }
exit 0
