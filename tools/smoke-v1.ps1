<#
  smoke-v1.ps1 - V1 冒烟验收：中间层是否让原版跑起来（不崩溃、出窗口、出帧、无新崩溃事件）

  判据（全部通过才 PASS）：
    1. shim 已注册（HKCU CLSID 指向 bin\ShuiHuDDraw.dll）
    2. 游戏进程在观测窗口内没有退出
    3. 窗口存在且客户区 = 640*scale x 480*scale
    4. shim.log 里有 "clsid=DirectDraw ... -> shim" 和 "present: frame="
    5. 运行时段内 Application Error 没有出现该 exe 的新记录
    6. （可选，-ExpectDump）dump 目录里有帧文件且画面非空白

  片头（默认跳过）：
    脚本用**真实鼠标右键**跳 FLC/AVI（游戏自己把 WM_RBUTTONDOWN 转 0xF10D，不经过中间层注入），
    跑到标题约 18-19s；观测 Sec 默认 45。
    跳片头模式下：`rich frame` 改用窗口非黑占比、`avi filled` 标 SKIP（要验 AVI 铺满用 -FullIntro）。
    ⚠ 不要用 bin\shim.ini 的 skip_intro=1（注入式快进，实测打断 AVI 后卡在资源加载）。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\smoke-v1.ps1                      # 默认：跳片头，Sec=45，14/14
    powershell ... -File tools\smoke-v1.ps1 -Sec 30 -ExpectDump                                 # 指定观测秒数
    powershell ... -File tools\smoke-v1.ps1 -FullIntro -ExpectDump                              # 自然片头，Sec=160，15/15
    powershell ... -File tools\smoke-v1.ps1 -Exe ShuiHu.exe                                     # 指定 exe

  前提：bin\shim.ini 里 dump=1（-ExpectDump 时）；已用 tools\install.ps1 做常驻注册
        （或本脚本不注册 —— 临时模式请用 start-game.ps1，本脚本直接启游戏需要注册表已就位）。
#>
[CmdletBinding()]
param(
    [string]$Exe = '',
    [int]   $Sec = 0,          # 0 = 自动：跳过片头 45s / -FullIntro 150s
    [switch]$ExpectDump,
    [switch]$FullIntro         # 不跳过片头（自然播放 113s AVI）
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$game = Join-Path $root 'out\game'
# exe 选择（用户要求）：优先 ShuiHu_org.exe（原版）；没有就由 ShuiHu.org 复制；再没有用 ShuiHu.exe
if (-not $Exe) {
    $orgP  = Join-Path $game 'ShuiHu_org.exe'
    $origP = Join-Path $game 'ShuiHu.org'
    $plainP = Join-Path $game 'ShuiHu.exe'
    if (Test-Path -LiteralPath $orgP) { $Exe = 'ShuiHu_org.exe' }
    elseif (Test-Path -LiteralPath $origP) { Copy-Item -LiteralPath $origP -Destination $orgP -Force; $Exe = 'ShuiHu_org.exe' }
    elseif (Test-Path -LiteralPath $plainP) { $Exe = 'ShuiHu.exe' }
    else { throw ('找不到 ShuiHu_org.exe / ShuiHu.org / ShuiHu.exe: ' + $game) }
}
$exe  = Join-Path $game $Exe
$dll  = Join-Path $root 'bin\ShuiHuDDraw.dll'
$log  = Join-Path $root 'bin\shim.log'
$dumpDir = Join-Path $root 'bin\dump'
$CLSID = '{D7B70EE0-4340-11CF-B063-0020AFC2CD35}'
$iniPath = Join-Path $root 'bin\shim.ini'

# ---- 片头跳过（默认）：真实右键跳过 FLC/AVI，见 tools\intro-skip.ps1 ----
. (Join-Path $root 'tools\intro-skip.ps1')

$results = New-Object System.Collections.Generic.List[object]
function Check([string]$name, [bool]$ok, [string]$detail) {
    $results.Add([pscustomobject]@{ Name = $name; Ok = $ok; Detail = $detail })
    $flag = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Host ("[{0}] {1}  {2}" -f $flag, $name, $detail)
}

# 1) 注册检查（用注册表提供程序，避免 reg.exe 的退出码/编码问题）
$regPath = "HKCU:\Software\Classes\Wow6432Node\CLSID\$CLSID\InprocServer32"
$regOk = $false
$regVal = ''
try {
    if (Test-Path -LiteralPath $regPath) {
        $regVal = [string](Get-ItemProperty -LiteralPath $regPath).'(default)'
        $regOk = ($regVal.Trim() -eq $dll)
    }
} catch { $regOk = $false }
Check 'shim registered (HKCU Wow6432Node)' $regOk $(if ($regOk) { 'points to bin\ShuiHuDDraw.dll' } else { "value='$regVal'" })

Check 'dll exists' (Test-Path -LiteralPath $dll) $dll
Check 'game copy exists' (Test-Path -LiteralPath $exe) $exe

# 2) 清日志并准备 dump 目录
if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force }
$dumpBefore = @()
if (Test-Path -LiteralPath $dumpDir) { $dumpBefore = @(Get-ChildItem -LiteralPath $dumpDir -Filter '*.bmp' | Select-Object -ExpandProperty Name) }

# 3) 运行：先把片头跳过（默认）到标题，再观测 Sec 秒（默认 42）
if ($Sec -le 0) { $Sec = if ($FullIntro) { 160 } else { 42 } }
$t0 = Get-Date
$psi = New-Object Diagnostics.ProcessStartInfo
$psi.FileName = $exe; $psi.WorkingDirectory = $game; $psi.UseShellExecute = $false
$p = [Diagnostics.Process]::Start($psi)
Write-Host ("run: {0} pid={1} (FullIntro={2}) ..." -f $Exe, $p.Id, [bool]$FullIntro)
$hwnd = Wait-GameTitle -ProcessId $p.Id -LogPath $log -FullIntro:$FullIntro
$screenNonBlack = Get-ScreenNonBlack -Hwnd $hwnd
Write-Host ("title: hwnd=0x{0:X} at {1:N1}s, screenNonBlack={2:P1}" -f [int64]$hwnd, ((Get-Date) - $t0).TotalSeconds, $screenNonBlack)

# 到标题后再观测 Sec 秒（收集帧/日志/崩溃事件）
while (((Get-Date) - $t0).TotalSeconds -lt $Sec) {
    Start-Sleep -Milliseconds 250
    if ($p.HasExited) { break }
}
$alive = -not $p.HasExited
$exitCode = $null
if ($p.HasExited) { $exitCode = $p.ExitCode }
if ($alive) { try { $p.Kill() } catch { } ; Start-Sleep -Milliseconds 500 }

Check ("alive after {0}s" -f $Sec) $alive $(if ($alive) { 'yes' } else { ('exited code=0x{0:X8}' -f $exitCode) })
Check 'main window found' ($hwnd -ne [IntPtr]::Zero) $(if ($hwnd -ne [IntPtr]::Zero) { ('hwnd=0x{0:X}' -f [int64]$hwnd) } else { 'no window' })

# 4) 日志检查
$logText = ''
if (Test-Path -LiteralPath $log) { $logText = Get-Content -LiteralPath $log -Raw -Encoding Default }
$shimmed = $logText -match 'clsid=DirectDraw.*-> shim'
Check 'shim intercepted CLSID_DirectDraw' $shimmed $(if ($shimmed) { 'yes' } else { 'no log line' })

# V2：窗口客户区应为 640*scale x 480*scale
$scale = 1
if (Test-Path -LiteralPath $iniPath) {
    $mS = Select-String -LiteralPath $iniPath -Pattern '^\s*scale\s*=\s*(\d+)'
    if ($mS) { $scale = [int]$mS.Matches[0].Groups[1].Value }
}
$expectClient = '{0}x{1}' -f (640 * $scale), (480 * $scale)
$clientLine = ($logText -split "`r?`n" | Where-Object { $_ -match 'window: border window ready|window: after client=' } | Select-Object -Last 1)
$dpiLine = ($logText -split "`r?`n" | Where-Object { $_ -match 'dpi: ' } | Select-Object -Last 1)
Check ("window client = {0} (scale={1})" -f $expectClient, $scale) ([bool]($clientLine -and $clientLine -match [regex]::Escape("client=$expectClient"))) $clientLine
Check 'dpi aware enabled' ([bool]$dpiLine) $dpiLine

# 窗口模式：border=1（默认）时必须是普通可拖动窗口（WS_CAPTION / WS_THICKFRAME）
$border = 1
if (Test-Path -LiteralPath $iniPath) {
    $mB = Select-String -LiteralPath $iniPath -Pattern '^\s*border\s*=\s*(\d+)'
    if ($mB) { $border = [int]$mB.Matches[0].Groups[1].Value }
}
if ($border -eq 1) {
    $modeLine = ($logText -split "`r?`n" | Where-Object { $_ -match 'window: border mode client=' } | Select-Object -Last 1)
    $styleOk = $false
    $styleVal = 0
    if ($modeLine -and $modeLine -match 'style=0x([0-9A-Fa-f]+)') {
        $styleVal = [Convert]::ToInt64($Matches[1], 16)
        # WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_SYSMENU = 0x00080000
        $styleOk = (($styleVal -band 0x00C00000) -eq 0x00C00000) -and (($styleVal -band 0x00040000) -ne 0)
    }
    Check 'normal draggable window (caption+frame)' $styleOk $(if ($modeLine) { $modeLine } else { 'no border-mode log line' })
}
$presented = $logText -match 'present: frame='
$frameNo = 0
if ($logText -match 'present: frame=(\d+)') { $frameNo = [int]$Matches[1] }
Check 'frames presented' $presented $(if ($presented) { "first frame=$frameNo" } else { 'no present' })

# 5) 崩溃事件
$crash = $null
try {
    $crash = Get-WinEvent -FilterHashtable @{LogName='Application'; ProviderName='Application Error'; StartTime=$t0} -ErrorAction Stop |
             Where-Object { $_.Message -match [regex]::Escape($Exe) } | Select-Object -First 1
} catch { }
Check 'no crash event during run' ($null -eq $crash) $(if ($crash) { ($crash.Message -split "`r?`n")[3] } else { 'none' })

# 6) dump
if ($ExpectDump) {
    # 按修改时间判断「本次运行新写的帧」（帧号跨运行会重复，不能按文件名比）
    $dumpAfter = @()
    if (Test-Path -LiteralPath $dumpDir) {
        $dumpAfter = @(Get-ChildItem -LiteralPath $dumpDir -Filter '*.bmp' | Where-Object { $_.LastWriteTime -ge $t0 })
    }
    Check 'frame dumps produced (this run)' ($dumpAfter.Count -gt 0) ("count={0}" -f $dumpAfter.Count)

    # 标题画面判据：本次写的帧里，某帧像素数据非零字节数 > 50000（黑屏/清屏帧接近 0）
    $rich = 0; $richName = ''
    foreach ($f in $dumpAfter) {
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        $nz = 0
        for ($i = 54; $i -lt $bytes.Length; $i++) { if ($bytes[$i] -ne 0) { $nz++ } }
        if ($nz -gt $rich) { $rich = $nz; $richName = $f.Name }
    }
    if ($FullIntro) {
        Check 'rich frame rendered (title/level, not blank)' ($rich -gt 50000) ("maxNonZeroBytes={0} in {1}" -f $rich, $richName)
    } else {
        # 跳过片头时帧导出只覆盖早期帧；改用 PrintWindow 抓窗口，非黑占比 > 20% 即认为已渲染出画面
        Check 'title screen rendered (non-black)' ($screenNonBlack -gt 0.20) ("screenNonBlack={0:P1}" -f $screenNonBlack)
    }
}

# 兼容补丁是否生效（GRP/ATT 表尾越界修复）
$patched = [bool]($logText -match 'patch: grp table-end write fixed')
Check 'compat patch applied (grp table-end)' $patched $(if ($patched) { 'yes' } else { 'no patch line' })

# 片头 AVI 是否被放大铺满（avi_fill=1 时；150s 观测窗口内必然经过片头）
$aviFill = 1
if (Test-Path -LiteralPath $iniPath) {
    $mA = Select-String -LiteralPath $iniPath -Pattern '^\s*avi_fill\s*=\s*(\d+)'
    if ($mA) { $aviFill = [int]$mA.Matches[0].Groups[1].Value }
}
if ($aviFill -ne 1) {
    Write-Host '[SKIP] avi filled window (avi_fill=0)'
} elseif (-not $FullIntro) {
    Write-Host '[SKIP] avi filled window (片头被跳过；要验证 AVI 铺满请用 -FullIntro)'
} else {
    $aviLine = ($logText -split "`r?`n" | Where-Object { $_ -match 'avi: \d+x\d+ frame -> filled' } | Select-Object -Last 1)
    Check 'avi filled window (DrawDibDraw 320x240)' ([bool]$aviLine) $(if ($aviLine) { $aviLine } else { 'no avi fill log line' })
}

# 汇总
$fail = @($results | Where-Object { -not $_.Ok })
Write-Host ''
Write-Host ("smoke-v1: {0}/{1} PASS" -f ($results.Count - $fail.Count), $results.Count)
if ($fail.Count -gt 0) {
    Write-Host ('FAILED: ' + (($fail | ForEach-Object { $_.Name }) -join ', '))
    exit 1
}
Write-Host 'PASS'
exit 0