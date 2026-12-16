<#
  logic-flow-e2e.ps1 - I-03 最小流程接管测试（在关卡 1 与关卡 2 之间插入关卡）

  流程：启动游戏（跳过片头）→ 新游戏进 N01（槽 0）
        → 临时启用 logic_flow=1 并写 bin\logic-flow.txt：
              0 4   (N01 → ACT2-2)
              4 1   (ACT2-2 → N-ADD01)
        → teleport 王母到 N01 撤离区 → 走原版胜利流程
        → 断言 flow_next(source=0, original=1, next=4, applied=1)
        → 断言 map_load act2-2（插入的关卡）
        → 用右键（button dialog_close）翻页 ACT2-2 对白/结局屏
        → 断言 flow_next(source=4, original=5, next=1, applied=1)
        → 断言 map_load n-add01（原第二关）

  注意：
    - 只接管 FUN_00401500 的下一关选择；原版 PAB B 链作为回退。
    - F11 也走 FUN_00401500；测试期间不要按 F11。
    - ACT2-2 是现成的纯剧情关（1 段、N1=64），加载后从 N1 对白开始，故用它验证插入。
    - 纯剧情关的 PAB 对白框由右键（0xF10D）或计时器翻页；左键点击不推进。
    - teleport 是仅用于测试的绕过动作；victory 仍由游戏自己的 PAB 条件触发。

  前置：已构建 bin\shuihu-hook.dll；没有 ShuiHu 进程。
  会临时设置 bin\shim.ini 的 logic/input/logic_flow=1，并写入临时流程表；
  结束时恢复原 shim.ini 和原流程表（原本不存在则删除），并结束自己启动的游戏。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1
#>
[CmdletBinding()]
param(
    [int]$TimeoutSec = 240
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $scriptDir
$bin = Join-Path $root 'bin'
$ini = Join-Path $bin 'shim.ini'
$cmdFile = Join-Path $bin 'logic-commands.txt'
$logFile = Join-Path $bin 'logic.jsonl'
$shimLog = Join-Path $bin 'shim.log'
$sessionFile = Join-Path $bin 'session.json'
$flowFile = Join-Path $bin 'logic-flow.txt'

function Get-LogicEvents {
    if (-not (Test-Path -LiteralPath $logFile)) { return @() }
    for ($try = 0; $try -lt 20; $try++) {
        $stream = $null
        $reader = $null
        try {
            $stream = [IO.File]::Open($logFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
            $reader = New-Object System.IO.StreamReader -ArgumentList $stream
            $text = $reader.ReadToEnd()
            $out = @()
            foreach ($line in ($text -split "`r?`n")) {
                if ($line -match '^\s*\{') {
                    try { $out += ($line | ConvertFrom-Json) } catch { }
                }
            }
            return $out
        } catch {
            Start-Sleep -Milliseconds 100
        } finally {
            if ($reader) { try { $reader.Dispose() } catch { } }
            if ($stream) { try { $stream.Dispose() } catch { } }
        }
    }
    return @()
}

function Get-MaxSeq {
    $events = @(Get-LogicEvents)
    if ($events.Count -eq 0) { return 0 }
    return [int](($events | Measure-Object -Property seq -Maximum).Maximum)
}

function Write-LogicCommandLine([string]$Line) {
    $bytes = [Text.Encoding]::ASCII.GetBytes($Line + "`r`n")
    for ($try = 0; $try -lt 50; $try++) {
        $stream = $null
        try {
            $stream = [IO.File]::Open($cmdFile, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
            $stream.Write($bytes, 0, $bytes.Length)
            return
        } catch {
            Start-Sleep -Milliseconds 50
        } finally {
            if ($stream) { try { $stream.Dispose() } catch { } }
        }
    }
    throw ('无法写入命令文件: ' + $Line)
}

function Send-LogicCommands([string[]]$Lines) {
    foreach ($line in $Lines) {
        Write-LogicCommandLine $line
    }
}

function Wait-CommandResult {
    param(
        [string]$Command,
        [int]$AfterSeq,
        [int]$WaitSec = 30
    )
    $deadline = (Get-Date).AddSeconds($WaitSec)
    do {
        foreach ($e in @(Get-LogicEvents)) {
            if ($e.event -eq 'command_result' -and $e.cmd -eq $Command -and [int]$e.seq -gt $AfterSeq) {
                return $e
            }
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw "等待 command_result '$Command' 超时"
}

function Wait-LogicEvent {
    param(
        [string]$Name,
        [int]$AfterSeq,
        [int]$WaitSec = 30,
        [scriptblock]$Filter = $null
    )
    $deadline = (Get-Date).AddSeconds($WaitSec)
    do {
        foreach ($e in @(Get-LogicEvents)) {
            if ([int]$e.seq -le $AfterSeq -or $e.event -ne $Name) { continue }
            if ($null -ne $Filter -and -not (& $Filter $e)) { continue }
            return $e
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw "等待事件 '$Name' 超时"
}

function Set-ShimKey([string]$key, [string]$value) {
    $text = [IO.File]::ReadAllText($ini, [Text.Encoding]::UTF8)
    if ($text -match ('(?m)^' + [regex]::Escape($key) + '=')) {
        $text = [regex]::Replace($text, ('(?m)^' + [regex]::Escape($key) + '=.*$'), ($key + '=' + $value))
    } else {
        $text += ("`r`n" + $key + '=' + $value + "`r`n")
    }
    [IO.File]::WriteAllText($ini, $text, (New-Object System.Text.UTF8Encoding $true))
}

$originalIni = $null
$flowExisted = $false
$originalFlow = $null
$gamePid = 0
$exitCode = 0

try {
    $running = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        throw ('已有 ShuiHu 进程在运行 pid=' + (($running | ForEach-Object Id) -join ',') + '；请先关闭')
    }
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'shuihu-hook.dll'))) { throw '缺少 bin\shuihu-hook.dll，先运行 build\build-hook.bat' }
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'ShuiHuDDraw.dll'))) { throw '缺少 bin\ShuiHuDDraw.dll，先运行 build\build-shim.bat' }
    if (-not (Test-Path -LiteralPath $ini)) { throw ('找不到 ' + $ini) }

    $originalIni = [IO.File]::ReadAllBytes($ini)
    $flowExisted = Test-Path -LiteralPath $flowFile
    if ($flowExisted) { $originalFlow = [IO.File]::ReadAllBytes($flowFile) }

    Set-ShimKey 'logic' '1'
    Set-ShimKey 'input' '1'
    Set-ShimKey 'logic_flow' '1'
    [IO.File]::WriteAllText($flowFile, "# I-03 prototype: N01(0) -> ACT2-2(4) -> N-ADD01(1)`r`n0 4`r`n4 1`r`n", [Text.Encoding]::ASCII)
    Remove-Item -LiteralPath $cmdFile -Force -ErrorAction SilentlyContinue

    $startOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\start-game.ps1') 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw ('start-game.ps1 失败 (exit=' + $LASTEXITCODE + '): ' + (($startOut | Out-String).Trim()))
    }
    for ($i = 0; $i -lt 50 -and $gamePid -eq 0; $i++) {
        Start-Sleep -Milliseconds 200
        if (Test-Path -LiteralPath $sessionFile) {
            try { $gamePid = [int]((Get-Content -LiteralPath $sessionFile -Raw -Encoding UTF8 | ConvertFrom-Json).pid) } catch { }
        }
    }
    if ($gamePid -eq 0) { throw 'start-game.ps1 未产生可解析的 session.json pid' }
    Write-Host ('[INFO] 游戏已启动 pid=' + $gamePid)

    . (Join-Path $root 'tools\intro-skip.ps1')
    $hwnd = Wait-GameTitle -ProcessId $gamePid -LogPath $shimLog
    if ($hwnd -eq [IntPtr]::Zero) { throw '未等到游戏窗口' }

    $deadline = (Get-Date).AddSeconds(20)
    $installed = $null
    while ((Get-Date) -lt $deadline) {
        foreach ($e in @(Get-LogicEvents)) {
            if ($e.event -eq 'hook_installed') { $installed = $e }
            if ($e.event -eq 'install_failed') { throw ('hook 安装失败: ' + $e.reason) }
        }
        if ($installed) { break }
        Start-Sleep -Milliseconds 200
    }
    if (-not $installed) { throw 'logic 层未安装（检查 shim.ini logic=1 与 hook DLL）' }
    if ($installed.i03 -notmatch 'flow-next') { throw 'hook_installed 未声明 i03=flow-next' }
    if ([int]$installed.flow_enabled -ne 1) { throw ('logic_flow 未启用: ' + $installed.flow_enabled) }
    Write-Host '[PASS] hook 已安装，i03=flow-next，flow_enabled=1'

    # 标题 → 新游戏 → 建角确定 → 对白/条件面板。
    $before = Get-MaxSeq
    $lines = @('wait 1000', 'button title_newgame', 'wait 1500', 'button char_confirm', 'wait 15000')
    for ($i = 0; $i -lt 32; $i++) {
        $lines += 'click 320 400'
        $lines += 'wait 700'
    }
    $lines += @('wait 1000', 'state')
    Send-LogicCommands $lines
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec $TimeoutSec)
    Write-Host '[PASS] 标题→新游戏→建角→第一关（N01）'

    # 关闭条件面板并打开指令环（等待战斗对象就绪），再右键关掉指令环。
    $ringReady = $false
    for ($attempt = 0; $attempt -lt 3 -and -not $ringReady; $attempt++) {
        $before = Get-MaxSeq
        if ($attempt -eq 0) {
            Send-LogicCommands @('button dialog_close', 'wait 700', 'waitring 1200')
        } else {
            Send-LogicCommands @('rclick 320 300', 'wait 700', 'waitring 1500')
        }
        $r = Wait-CommandResult -Command 'waitring' -AfterSeq $before -WaitSec 20
        if ([int]$r.ok -eq 1) { $ringReady = $true }
    }
    if (-not $ringReady) { throw '指令环未打开（条件面板/对白可能未结束）' }
    Write-Host '[PASS] 条件面板关闭并打开指令环（战斗对象就绪）'

    $before = Get-MaxSeq
    Send-LogicCommands @('button dialog_close', 'wait 700', 'state')
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec 20)
    [void](Wait-LogicEvent -Name 'battle_state' -AfterSeq $before -WaitSec 15 -Filter { param($e) [int]$e.ok -eq 1 })

    # 把王母传送到 N01 胜利区，走游戏自己的 PAB 胜利流程。
    $victoryBefore = Get-MaxSeq
    Send-LogicCommands @('teleport 1 24 52', 'wait 3000')
    $lines = @()
    for ($i = 0; $i -lt 20; $i++) {
        $lines += 'click 320 400'
        $lines += 'wait 500'
    }
    Send-LogicCommands $lines

    $victory = Wait-LogicEvent -Name 'victory' -AfterSeq $victoryBefore -WaitSec 45
    if ([int]$victory.map -ne 0) { throw ('victory 的 map 不是 N01: ' + $victory.map) }
    Write-Host '[PASS] N01 原版胜利条件触发'

    $sceneEv = $null
    for ($i = 0; $i -lt 6 -and -not $sceneEv; $i++) {
        Send-LogicCommands @('click 320 400', 'wait 700')
        try {
            $sceneEv = Wait-LogicEvent -Name 'scene' -AfterSeq $victoryBefore -WaitSec 8 -Filter { param($e) [int]$e.scene -eq 4 }
        } catch {
            if ($i -eq 5) { throw '等待 scene=4 超时' }
        }
    }
    if (-not $sceneEv) { throw '胜利结局屏未进入 scene=4' }
    Write-Host '[PASS] N01 胜利结局屏 scene=4'

    $flow0 = Wait-LogicEvent -Name 'flow_next' -AfterSeq ([int]$sceneEv.seq) -WaitSec 30 -Filter { param($e) [int]$e.source -eq 0 }
    if ([int]$flow0.original_next -ne 1 -or [int]$flow0.next -ne 4 -or [int]$flow0.applied -ne 1) {
        throw ('N01 flow_next 不符: ' + ($flow0 | ConvertTo-Json -Compress))
    }
    Write-Host '[PASS] flow_next：N01(0) → ACT2-2(4)（原 B=1 被覆盖）'

    $map4 = Wait-LogicEvent -Name 'map_load' -AfterSeq ([int]$flow0.seq) -WaitSec 30 -Filter { param($e) $e.map_name -match 'act2-2' }
    Write-Host '[PASS] map_load act2-2（插入关卡生效）'

    # ACT2-2 是剧情关；文本框按右键翻页（FUN_0041AE80 检查 0xF10D），
    # 这里用 dialog_close（右击文本框内）推进对白，等它按外部映射走到第二关。
    $flow4 = $null
    $map4Seq = [int]$map4.seq
    $deadline = (Get-Date).AddSeconds(60)
    $nextClick = Get-Date
    do {
        foreach ($e in @(Get-LogicEvents)) {
            if ([int]$e.seq -gt $map4Seq -and $e.event -eq 'flow_next' -and [int]$e.source -eq 4) {
                $flow4 = $e
                break
            }
        }
        if ($flow4) { break }
        if ((Get-Date) -ge $nextClick) {
            Send-LogicCommands @('button dialog_close', 'wait 700')
            $nextClick = (Get-Date).AddMilliseconds(800)
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    if (-not $flow4) { throw '等待 ACT2-2 的 flow_next 超时' }
    if ([int]$flow4.original_next -ne 5 -or [int]$flow4.next -ne 1 -or [int]$flow4.applied -ne 1) {
        throw ('ACT2-2 flow_next 不符: ' + ($flow4 | ConvertTo-Json -Compress))
    }
    Write-Host '[PASS] flow_next：ACT2-2(4) → N-ADD01(1)（原 B=5 被覆盖）'

    $map1 = Wait-LogicEvent -Name 'map_load' -AfterSeq ([int]$flow4.seq) -WaitSec 30 -Filter { param($e) $e.map_name -match 'n-add01' }
    Write-Host '[PASS] map_load n-add01（第二关恢复）'
    Write-Host '[PASS] I-03 最小流程接管测试通过：N01 → ACT2-2 → N-ADD01'
}
catch {
    $exitCode = 1
    Write-Host ('[FAIL] ' + $_.Exception.Message)
    Write-Host ('[STACK] ' + $_.ScriptStackTrace)
    Write-Host ('[INFO] 详细日志: ' + $logFile)
}
finally {
    if ($gamePid -gt 0) {
        $gp = Get-Process -Id $gamePid -ErrorAction SilentlyContinue
        if ($gp -and $gp.ProcessName -like 'ShuiHu*') {
            try { $gp.Kill() } catch { }
        }
        for ($i = 0; $i -lt 50; $i++) {
            if (-not (Test-Path -LiteralPath $sessionFile)) { break }
            Start-Sleep -Milliseconds 200
        }
    }
    Remove-Item -LiteralPath $cmdFile -Force -ErrorAction SilentlyContinue
    if ($flowExisted) {
        try { [IO.File]::WriteAllBytes($flowFile, $originalFlow) } catch { }
    } else {
        Remove-Item -LiteralPath $flowFile -Force -ErrorAction SilentlyContinue
    }
    if ($null -ne $originalIni) {
        try { [IO.File]::WriteAllBytes($ini, $originalIni) } catch { }
    }
}

exit $exitCode
