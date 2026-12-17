<#
  logic-skill-e2e.ps1 - I-04 自定义技能记录覆盖最小原型测试

  流程：启动游戏（跳过片头）→ 新游戏进 N01 → 关闭条件面板/打开指令环
        → 关闭指令环 → 把王進移到 (6,9) → 施放技能 1 打目标 4。
  测试在 bin\logic-skills.txt 覆盖 class=1 / skill index=1：
        action=2, width=2；段 0 在 frame=5、倍率 10、特效 12；
        段 1 在 frame=12、倍率 20、特效 4。
  通过 skill_override 事件检查段 0/1/2 依次出现且 effects 为 12/4/39，
  并检查 unit_skill 与 hp_apply。

  前置：已构建 bin\ShuiHuDDraw.dll 与 bin\shuihu-hook.dll；当前没有 ShuiHu 进程。
  会临时改写 bin\shim.ini 的 logic/input/logic_skills，写 bin\logic-skills.txt，
  结束时按原字节恢复 shim.ini 与技能文件，并结束自己启动的游戏进程。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1
#>
[CmdletBinding()]
param(
    [int]$TimeoutSec = 150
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
$skillFile = Join-Path $bin 'logic-skills.txt'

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
    foreach ($line in $Lines) { Write-LogicCommandLine $line }
}

function Wait-CommandResult {
    param([string]$Command, [int]$AfterSeq, [int]$WaitSec = 30)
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
$skillExisted = $false
$originalSkill = $null
$testStarted = Get-Date

try {
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'shuihu-hook.dll'))) { throw '缺少 bin\shuihu-hook.dll，先运行 build\build-hook.bat' }
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'ShuiHuDDraw.dll'))) { throw '缺少 bin\ShuiHuDDraw.dll，先运行 build\build-shim.bat' }
    if (-not (Test-Path -LiteralPath $ini)) { throw ('找不到 ' + $ini) }
    $running = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue)
    for ($w = 0; $w -lt 25 -and $running.Count -gt 0; $w++) {
        Start-Sleep -Milliseconds 200
        $running = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue)
    }
    if ($running.Count -gt 0) {
        throw ('已有 ShuiHu 进程在运行 pid=' + (($running | ForEach-Object Id) -join ',') + '；请先关闭')
    }

    $originalIni = [IO.File]::ReadAllBytes($ini)
    $skillExisted = Test-Path -LiteralPath $skillFile
    if ($skillExisted) { $originalSkill = [IO.File]::ReadAllBytes($skillFile) }
    Set-ShimKey 'logic' '1'
    Set-ShimKey 'input' '1'
    Set-ShimKey 'logic_skills' '1'
    $skillText = "# I-04: class=1 skill=1, action=2 width=2, two timing fx`r`n" +
        "skill 1 1 action=2 width=2`r`n" +
        "seg 1 1 0 frame=5 mult=10 dir=0 fx=12`r`n" +
        "seg 1 1 1 frame=12 mult=20 dir=0 fx=4`r`n"
    [IO.File]::WriteAllText($skillFile, $skillText, [Text.Encoding]::ASCII)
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
        if ($null -ne $installed) { break }
        Start-Sleep -Milliseconds 200
    }
    if ($null -eq $installed) { throw 'logic 层未安装（检查 shim.ini logic=1 与 hook DLL）' }
    if ([int]$installed.skill_enabled -ne 1) { throw ('skill_enabled 应为 1: ' + $installed.skill_enabled) }
    if ([int]$installed.skill_defs -ne 1) { throw ('skill_defs 应为 1: ' + $installed.skill_defs) }
    if ($installed.i04 -notmatch 'skill-override') { throw ('hook_installed 未声明 i04: ' + $installed.i04) }
    $skillFileEvents = @(Get-LogicEvents | Where-Object { $_.event -eq 'skill_file' })
    if ($skillFileEvents.Count -ne 1 -or [int]$skillFileEvents[0].opened -ne 1 -or
        [int]$skillFileEvents[0].defs -ne 1 -or [int]$skillFileEvents[0].errors -ne 0) {
        throw ('skill_file 事件不符: ' + ($skillFileEvents | ConvertTo-Json -Compress))
    }
    Write-Host '[PASS] hook_installed.i04=skill-override，技能文件解析 defs=1/errors=0'

    # 新游戏 → 建角 → 第一关对话；与 logic-e2e.ps1 相同的导航。
    $before = Get-MaxSeq
    $lines = @('wait 2000', 'button title_newgame', 'wait 2500', 'button char_confirm', 'wait 18000')
    for ($i = 0; $i -lt 32; $i++) {
        $lines += 'click 320 400'
        $lines += 'wait 700'
    }
    $lines += @('wait 1000', 'state')
    Send-LogicCommands $lines
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec $TimeoutSec)
    Write-Host '[PASS] 标题→新游戏→建角→第一关（N01）'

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

    # 关环、选王進、移到 (6,9)，施放技能 1 打目标 4。
    $before = Get-MaxSeq
    $lines = @('button dialog_close', 'wait 700',
               'select 0', 'wait 300',
               'move 0 6 9', 'waitidle 0 5000', 'unit 0',
               'select 0', 'wait 200',
               'skill 0 1 4', 'waitidle 0 5000', 'waitidle all 8000',
               'wait 1000', 'unit 4', 'unit 0', 'state')
    Send-LogicCommands $lines
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec $TimeoutSec)
    $all = @(Get-LogicEvents)
    $new = @($all | Where-Object { [int]$_.seq -gt $before })

    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'skill' -and [int]$_.ok -eq 1 })) {
        throw 'skill 命令未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'unit_skill' -and $_.actor.name -eq '王進' -and [int]$_.skill_index -eq 1 -and $_.target.name -eq '士兵' })) {
        throw 'I-01 未记录王進使用技能 1 指向士兵的 unit_skill'
    }

    $ovAll = @($all | Where-Object { $_.event -eq 'skill_override' -and [int]$_.class_id -eq 1 -and [int]$_.skill -eq 1 })
    $expected = @(
        @{ Segment = 0; Effect = 12 },
        @{ Segment = 1; Effect = 4 },
        @{ Segment = 2; Effect = 39 }
    )
    foreach ($want in $expected) {
        $hit = $ovAll | Where-Object {
            [int]$_.segment -eq $want.Segment -and [int]$_.effect -eq $want.Effect -and
            [int]$_.action -eq 2 -and [int]$_.width -eq 2
        }
        if (-not $hit) {
            throw ('缺少 skill_override segment=' + $want.Segment + ' effect=' + $want.Effect +
                   '；实际: ' + ($ovAll | ConvertTo-Json -Compress))
        }
    }
    $seg1New = $new | Where-Object { $_.event -eq 'skill_override' -and [int]$_.class_id -eq 1 -and [int]$_.skill -eq 1 -and [int]$_.segment -eq 1 }
    $seg2New = $new | Where-Object { $_.event -eq 'skill_override' -and [int]$_.class_id -eq 1 -and [int]$_.skill -eq 1 -and [int]$_.segment -eq 2 }
    if (-not $seg1New -or -not $seg2New) {
        throw ('施放后的段推进不完整: ' + (($new | Where-Object { $_.event -eq 'skill_override' }) | ConvertTo-Json -Compress))
    }
    $fxNew = @($new | Where-Object { $_.event -eq 'skill_effect' -and [int]$_.class_id -eq 1 -and [int]$_.skill -eq 1 })
    $fx0 = $fxNew | Where-Object { [int]$_.segment -eq 0 -and [int]$_.effect -eq 12 -and [int]$_.mult -eq 10 }
    $fx1 = $fxNew | Where-Object { [int]$_.segment -eq 1 -and [int]$_.effect -eq 4 -and [int]$_.mult -eq 20 }
    if (-not $fx0 -or -not $fx1) {
        throw ('缺少两段特效生成: ' + ($fxNew | ConvertTo-Json -Compress))
    }
    if (-not ($new | Where-Object { $_.event -eq 'hp_apply' -and [int]$_.team -eq 2 -and [int]$_.damage -gt 0 })) {
        throw '技能未造成 hp_apply 伤害'
    }
    Write-Host '[PASS] skill_override：class=1 skill=1，走段 0→1→2，effect 12/4/39，action=2，width=2'
    Write-Host '[PASS] skill_effect：段 0 生成 effect=12/mult=10，段 1 生成 effect=4/mult=20'
    Write-Host '[PASS] 自定义技能：unit_skill 命中士兵，产生 hp_apply 伤害'
    Write-Host '[PASS] I-04 技能记录覆盖最小原型测试通过'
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
    for ($i = 0; $i -lt 25; $i++) {
        $left = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue | Where-Object {
            try { $_.StartTime -ge $testStarted } catch { $false }
        })
        if ($left.Count -eq 0) { break }
        foreach ($p in $left) { try { $p.Kill() } catch { } }
        Start-Sleep -Milliseconds 200
    }
    Remove-Item -LiteralPath $cmdFile -Force -ErrorAction SilentlyContinue
    if ($skillExisted) {
        try { [IO.File]::WriteAllBytes($skillFile, $originalSkill) } catch { }
    } else {
        Remove-Item -LiteralPath $skillFile -Force -ErrorAction SilentlyContinue
    }
    if ($null -ne $originalIni) {
        try { [IO.File]::WriteAllBytes($ini, $originalIni) } catch { }
    }
}

exit $exitCode
