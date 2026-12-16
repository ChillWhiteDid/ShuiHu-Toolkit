<#
  logic-e2e.ps1 - I-02/I-01 逻辑层端到端冒烟测试

  流程：启动游戏（跳过片头）→ 标题建角进第一关 → 关闭条件面板 → 打开指令环
        → 指令环点击「物品管理 / 人物資料」→ 直接发移动/技能/道具命令并断言日志。
  同时断言 I-01 的 map_load / battle_start / unit_move / unit_skill / mp_heal / input_enqueue 事件。

  前置：已构建 bin\ShuiHuDDraw.dll 与 bin\shuihu-hook.dll；当前没有 ShuiHu 进程。
  会临时把 bin\shim.ini 的 logic/input 置 1，脚本结束时按原字节恢复 shim.ini，
  并结束自己启动的游戏进程（不保存、不改存档）。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-e2e.ps1
#>
[CmdletBinding()]
param(
    [int]$TimeoutSec = 120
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
    Set-ShimKey 'logic' '1'
    Set-ShimKey 'input' '1'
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
    $installed = $false
    while ((Get-Date) -lt $deadline) {
        foreach ($e in @(Get-LogicEvents)) {
            if ($e.event -eq 'hook_installed') { $installed = $true }
            if ($e.event -eq 'install_failed') { throw ('hook 安装失败: ' + $e.reason) }
        }
        if ($installed) { break }
        Start-Sleep -Milliseconds 200
    }
    if (-not $installed) { throw 'logic 层未安装（检查 shim.ini logic=1 与 hook DLL）' }

    # 导航：新游戏 → 建角确定 → 对话（多点到条件面板）→ 停在该面板。
    $before = Get-MaxSeq
    # 读盘/进关偶尔超过 6.5s；给 15s 固定余量，再点 32 页对白。
    $lines = @('wait 1000', 'button title_newgame', 'wait 1500', 'button char_confirm', 'wait 15000')
    for ($i = 0; $i -lt 32; $i++) {
        $lines += 'click 320 400'
        $lines += 'wait 700'
    }
    $lines += @('wait 1000', 'state')
    Send-LogicCommands $lines
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec $TimeoutSec)
    Write-Host '[PASS] 标题→新游戏→建角→第一关对话流程'

    # 第一次右键关闭条件面板；若指令环没有随之打开，再右键一次。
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
    Write-Host '[PASS] 条件面板关闭并打开指令环'

    # 物品管理（id=4）：应打开子窗口，waitring 应因 subwindow 阻塞而失败；关闭后恢复。
    $before = Get-MaxSeq
    Send-LogicCommands @('ring items', 'wait 500', 'ring move', 'wait 300', 'waitring 1500')
    $r = Wait-CommandResult -Command 'waitring' -AfterSeq $before -WaitSec 20
    if ([int]$r.ok -ne 0) { throw 'ring items 后 waitring 仍成功，物品管理子窗口疑似未打开' }
    if ($r.detail -notmatch 'ring subwindow open') { throw ('ring items 后超时原因不是子窗口: ' + $r.detail) }
    $new = @(Get-LogicEvents | Where-Object { [int]$_.seq -gt $before })
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'ring' -and $_.detail -match 'name=items id=4' -and [int]$_.ok -eq 1 })) {
        throw 'ring items 命令未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'ring' -and [int]$_.ok -eq 0 -and $_.detail -match 'ring subwindow open' })) {
        throw '子窗口打开时 ring move 未被拒绝'
    }
    $before = Get-MaxSeq
    Send-LogicCommands @('button dialog_close', 'wait 700', 'waitring 3000')
    $r = Wait-CommandResult -Command 'waitring' -AfterSeq $before -WaitSec 20
    if ([int]$r.ok -ne 1) { throw ('物品管理关闭后指令环未恢复: ' + $r.detail) }
    Write-Host '[PASS] 指令环「物品管理」→ 子窗口 → 关闭恢复'

    # 人物资料（id=5）：同理。
    $before = Get-MaxSeq
    Send-LogicCommands @('ring status', 'wait 500', 'ring move', 'wait 300', 'waitring 1500')
    $r = Wait-CommandResult -Command 'waitring' -AfterSeq $before -WaitSec 20
    if ([int]$r.ok -ne 0) { throw 'ring status 后 waitring 仍成功，人物资料窗口疑似未打开' }
    if ($r.detail -notmatch 'ring subwindow open') { throw ('ring status 后超时原因不是子窗口: ' + $r.detail) }
    $new = @(Get-LogicEvents | Where-Object { [int]$_.seq -gt $before })
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'ring' -and $_.detail -match 'name=status id=5' -and [int]$_.ok -eq 1 })) {
        throw 'ring status 命令未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'ring' -and [int]$_.ok -eq 0 -and $_.detail -match 'ring subwindow open' })) {
        throw '子窗口打开时 ring move 未被拒绝'
    }
    $before = Get-MaxSeq
    Send-LogicCommands @('button dialog_close', 'wait 700', 'waitring 3000')
    $r = Wait-CommandResult -Command 'waitring' -AfterSeq $before -WaitSec 20
    if ([int]$r.ok -ne 1) { throw ('人物资料关闭后指令环未恢复: ' + $r.detail) }
    Write-Host '[PASS] 指令环「人物資料」→ 人物窗口 → 关闭恢复'

    # 关闭主指令环；直接动作命令：移动到 (6,9)，技能 1 打目标 4。
    $before = Get-MaxSeq
    $lines = @('button dialog_close', 'wait 700',
               'select 0', 'wait 300',
               'move 4 6 10', 'wait 200',
               'attack 0 4', 'wait 200',
               'move 0 6 49', 'wait 200',
               'move 0 6 9', 'waitidle 0 5000', 'unit 0',
               'select 0', 'wait 200',
               'item 0 1 0', 'wait 200',
               'skill 0 1 4', 'waitidle 0 5000', 'waitidle all 5000', 'unit 4',
               'useitem 0 0 180', 'wait 1200', 'unit 0', 'state')
    Send-LogicCommands $lines
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec $TimeoutSec)
    $new = @(Get-LogicEvents | Where-Object { [int]$_.seq -gt $before })

    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'move' -and [int]$_.ok -eq 1 })) {
        throw 'move 命令未成功'
    }
    $badMoves = @($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'move' -and [int]$_.ok -eq 0 })
    if ($badMoves.Count -ne 2) {
        throw ('预期 2 条 move 被拒，实际 ' + $badMoves.Count)
    }
    if (-not ($badMoves | Where-Object { $_.detail -match 'not active unit' })) {
        throw '非行动单位的 move 未被拒绝'
    }
    if (-not ($badMoves | Where-Object { $_.detail -match 'move out of range' })) {
        throw '超程 move 未被拒绝'
    }
    $badAttack = @($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'attack' -and [int]$_.ok -eq 0 })
    if ($badAttack.Count -ne 1 -or $badAttack[0].detail -notmatch 'target out of range') {
        throw ('预期 1 条超程 attack 被拒，实际: ' + ($badAttack | ForEach-Object { $_.detail }))
    }
    $badItem = @($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'item' -and [int]$_.ok -eq 0 })
    if ($badItem.Count -ne 1 -or $badItem[0].detail -notmatch 'target out of range') {
        throw ('预期 1 条超程 item 被拒，实际: ' + ($badItem | ForEach-Object { $_.detail }))
    }
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'select' -and [int]$_.ok -eq 1 })) {
        throw 'select 0 命令未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'unit' -and [int]$_.idx -eq 0 -and [int]$_.x -eq 6 -and [int]$_.y -eq 9 })) {
        throw 'unit 0 未落在 (6,9)'
    }
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'skill' -and [int]$_.ok -eq 1 })) {
        throw 'skill 命令未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'waitidle' -and [int]$_.ok -eq 1 })) {
        throw 'waitidle 未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'hp_apply' -and [int]$_.team -eq 2 -and [int]$_.damage -eq 187 -and [int]$_.hp_after -eq 0 })) {
        throw '目标 4 未发生 187 伤害 / HP 归零'
    }
    if (-not ($new | Where-Object { $_.event -eq 'unit_move' -and $_.actor.name -eq '王進' -and [int]$_.to_x -eq 6 -and [int]$_.to_y -eq 9 })) {
        throw 'I-01 未记录直接移动到 (6,9) 的 unit_move'
    }
    if (-not ($new | Where-Object { $_.event -eq 'unit_skill' -and $_.actor.name -eq '王進' -and [int]$_.skill_index -eq 1 -and $_.target.name -eq '士兵' })) {
        throw 'I-01 未记录王進使用技能 1 指向士兵的 unit_skill'
    }
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'useitem' -and [int]$_.ok -eq 1 })) {
        throw 'useitem 命令未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'mp_heal' -and $_.name -eq '王進' -and [int]$_.applied -gt 0 -and [int]$_.mp_after -eq [int]$_.mp_max })) {
        throw 'I-01 未记录王進经 useitem 180 恢复气力的 mp_heal'
    }
    if (-not ($new | Where-Object { $_.event -eq 'unit' -and [int]$_.idx -eq 0 -and $null -ne $_.mp -and [int]$_.mp -eq [int]$_.mp_max })) {
        throw 'I-01 unit 事件未带正确的 mp/mp_max'
    }
    $all = @(Get-LogicEvents)
    if (-not ($all | Where-Object { $_.event -eq 'map_load' -and $_.map_name -match 'n01' })) {
        throw 'I-01 未记录 N01 的 map_load'
    }
    if (-not ($all | Where-Object { $_.event -eq 'battle_start' })) {
        throw 'I-01 未记录 battle_start'
    }
    if (-not ($all | Where-Object { $_.event -eq 'input_enqueue' -and $_.kind -eq 'left_click' -and [int]$_.x -eq 320 -and [int]$_.y -eq 400 })) {
        throw 'I-01 未记录原始左键 input_enqueue (320,400)'
    }
    Write-Host '[PASS] 直接动作：移动 (6,9)、技能 1 对目标 4 造成 187 伤害、waitidle 收尾'
    Write-Host '[PASS] I-01 事件：mp_heal（useitem 180）、unit.mp 字段、map_load、battle_start、unit_move、unit_skill、input_enqueue'

    Write-Host '[PASS] I-02 逻辑层端到端测试通过'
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
    if ($null -ne $originalIni) {
        try { [IO.File]::WriteAllBytes($ini, $originalIni) } catch { }
    }
}

exit $exitCode
