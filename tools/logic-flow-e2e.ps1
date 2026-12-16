<#
  logic-flow-e2e.ps1 - I-03 最小流程接管测试

  默认（插入现成关卡）：
    0 4 / 4 1，把 ACT2-2（槽 4）插在 N01（槽 0）与 N-ADD01（槽 1）之间。
  加 -CustomLevel（空槽新关）：
    0 2 / 2 1，槽 2 原为空槽；把 ACT5-1A 拷成 insert1.MAP/.ACT/.PAB，
    用 bin\logic-levels.txt 覆盖关卡表槽 2，再验证加载新名并回到 N-ADD01。
  加 -Expand（>76 扩表）：
    0 76 / 76 1，logic_level_max=127；同样用 ACT5-1A 拷出的 insert1，
    槽 76 指向新名，验证 76 号关卡能加载并回到 N-ADD01。

  流程：启动游戏（跳过片头）→ 新游戏进 N01 → teleport 王母到胜利区 → 走原版胜利
        → 断言 flow_next(source=0, original=1, next=插入槽号, applied=1)
        → 断言 map_load <插入关卡名>
        → 用右键（button dialog_close）翻页纯剧情关对白
        → 断言 flow_next(source=插入槽号, original=<拷贝 PAB 的 B>, next=1, applied=1)
        → 断言 map_load n-add01（原第二关）

  注意：
    - 只接管 FUN_00401500 的下一关选择；原版 PAB B 链作为回退。
    - F11 也走 FUN_00401500；测试期间不要按 F11。
    - 默认插入的 ACT2-2 与 -CustomLevel/-Expand 拷贝的 ACT5-1A 都是纯剧情关（加载后从 N1 对白开始）。
    - 纯剧情关的 PAB 对白框由右键（0xF10D）或计时器翻页；左键点击不推进。
    - -CustomLevel/-Expand 需要 logic_levels=1（-Expand 另设 logic_level_max=127）；会临时复制关卡文件并在结束时恢复/删除。
    - teleport 是仅用于测试的绕过动作；victory 仍由游戏自己的 PAB 条件触发。

  前置：已构建 bin\shuihu-hook.dll；没有 ShuiHu 进程。
  会临时设置 bin\shim.ini 的 logic/input/logic_flow（以及 -CustomLevel/-Expand 时的 logic_levels 与 logic_level_max）
  并写临时流程表/关卡表；结束时恢复原 shim.ini 和临时文件。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -CustomLevel
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -Expand
#>
[CmdletBinding()]
param(
    [int]$TimeoutSec = 240,
    [switch]$CustomLevel,
    [switch]$Expand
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
$levelsFile = Join-Path $bin 'logic-levels.txt'
$mapDir = Join-Path $root 'out\game\Map'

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
$levelsExisted = $false
$originalLevels = $null
$insertPaths = @()
$insertOriginal = @()
$insertExisted = @()
$insertSlot = 4
$insertName = 'act2-2'
$insertOrigNext = 5
$isCustom = $false
$levelMax = 76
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

    if ($Expand) {
        $isCustom = $true
        $levelMax = 127
        $insertSlot = 76
        $insertName = 'insert1'
        $insertOrigNext = 17
    } elseif ($CustomLevel) {
        $isCustom = $true
        $insertSlot = 2
        $insertName = 'insert1'
        $insertOrigNext = 17
    }
    Set-ShimKey 'logic' '1'
    Set-ShimKey 'input' '1'
    Set-ShimKey 'logic_flow' '1'
    if ($isCustom) { Set-ShimKey 'logic_levels' '1' } else { Set-ShimKey 'logic_levels' '0' }
    Set-ShimKey 'logic_level_max' ([string]$levelMax)
    $flowHeader = '# I-03: N01(0) -> ' + $insertName + '(' + $insertSlot + ') -> N-ADD01(1)'
    $flowText = $flowHeader + "`r`n0 $insertSlot`r`n$insertSlot 1`r`n"
    [IO.File]::WriteAllText($flowFile, $flowText, [Text.Encoding]::ASCII)
    if ($isCustom) {
        $levelsExisted = Test-Path -LiteralPath $levelsFile
        if ($levelsExisted) { $originalLevels = [IO.File]::ReadAllBytes($levelsFile) }
        $levelsText = '# I-03 level-table test: slot ' + $insertSlot + ' -> map\' + $insertName +
            "`r`n" + $insertSlot + ' map\' + $insertName + "`r`n"
        [IO.File]::WriteAllText($levelsFile, $levelsText, [Text.Encoding]::ASCII)
        foreach ($ext in @('MAP', 'ACT', 'PAB')) {
            $src = Join-Path $mapDir ('ACT5-1A.' + $ext)
            $dst = Join-Path $mapDir ('insert1.' + $ext)
            if (-not (Test-Path -LiteralPath $src)) { throw ('缺少源关卡文件: ' + $src) }
            $insertPaths += $dst
            $existed = Test-Path -LiteralPath $dst
            $insertExisted += $existed
            if ($existed) { $insertOriginal += [IO.File]::ReadAllBytes($dst) } else { $insertOriginal += $null }
            Copy-Item -LiteralPath $src -Destination $dst -Force
        }
    }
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
    if ($installed.i03 -notmatch 'level-table') { throw 'hook_installed 未声明 i03=level-table' }
    if ([int]$installed.flow_enabled -ne 1) { throw ('logic_flow 未启用: ' + $installed.flow_enabled) }
    if ($isCustom) {
        if ([int]$installed.level_overrides -ne 1) { throw ('level_overrides 应为 1: ' + $installed.level_overrides) }
    } else {
        if ([int]$installed.level_overrides -ne 0) { throw ('level_overrides 应为 0: ' + $installed.level_overrides) }
    }
    if ([int]$installed.level_limit -ne $levelMax) { throw ('level_limit 不符: ' + $installed.level_limit) }
    $expandedExpected = if ($Expand) { 1 } else { 0 }
    if ([int]$installed.level_expanded -ne $expandedExpected) { throw ('level_expanded 不符: ' + $installed.level_expanded) }
    Write-Host ('[PASS] hook 已安装，i03=' + $installed.i03 + '，level_overrides=' + $installed.level_overrides +
        '，level_limit=' + $installed.level_limit + '，level_expanded=' + $installed.level_expanded)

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
    $tableName = 'map\' + $insertName
    if ([int]$flow0.original_next -ne 1 -or [int]$flow0.next -ne $insertSlot -or [int]$flow0.applied -ne 1) {
        throw ('N01 flow_next 不符: ' + ($flow0 | ConvertTo-Json -Compress))
    }
    if ($flow0.next_name -ne $tableName) { throw ('N01 下一关名不符: ' + $flow0.next_name) }
    Write-Host ('[PASS] flow_next：N01(0) → ' + $insertName + '(' + $insertSlot + ')（原 B=1 被覆盖）')

    $mapInsert = Wait-LogicEvent -Name 'map_load' -AfterSeq ([int]$flow0.seq) -WaitSec 30
    if ($mapInsert.map_name -ne $tableName) { throw ('插入关卡的 map_load 不符: ' + $mapInsert.map_name) }
    Write-Host ('[PASS] map_load ' + $insertName + '（插入关卡生效）')

    # 插入关卡是纯剧情关；文本框按右键翻页（FUN_0041AE80 检查 0xF10D），
    # 这里用 dialog_close（右击文本框内）推进对白，等它按外部映射走到第二关。
    $flowInsert = $null
    $mapInsertSeq = [int]$mapInsert.seq
    $deadline = (Get-Date).AddSeconds(60)
    $nextClick = Get-Date
    do {
        foreach ($e in @(Get-LogicEvents)) {
            if ([int]$e.seq -gt $mapInsertSeq -and $e.event -eq 'flow_next' -and [int]$e.source -eq $insertSlot) {
                $flowInsert = $e
                break
            }
        }
        if ($flowInsert) { break }
        if ((Get-Date) -ge $nextClick) {
            Send-LogicCommands @('button dialog_close', 'wait 700')
            $nextClick = (Get-Date).AddMilliseconds(800)
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    if (-not $flowInsert) { throw ('等待 ' + $insertName + ' 的 flow_next 超时') }
    if ([int]$flowInsert.original_next -ne $insertOrigNext -or [int]$flowInsert.next -ne 1 -or [int]$flowInsert.applied -ne 1) {
        throw ($insertName + ' flow_next 不符: ' + ($flowInsert | ConvertTo-Json -Compress))
    }
    if ($flowInsert.next_name -ne 'map\n-add01') { throw ('下一关名不符: ' + $flowInsert.next_name) }
    Write-Host ('[PASS] flow_next：' + $insertName + '(' + $insertSlot + ') → N-ADD01(1)（原 B=' + $insertOrigNext + ' 被覆盖）')

    $map1 = Wait-LogicEvent -Name 'map_load' -AfterSeq ([int]$flowInsert.seq) -WaitSec 30 -Filter { param($e) $e.map_name -match 'n-add01' }
    Write-Host '[PASS] map_load n-add01（第二关恢复）'
    Write-Host ('[PASS] I-03 最小流程接管测试通过：N01 → ' + $insertName + ' → N-ADD01')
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
    if ($isCustom) {
        if ($levelsExisted) {
            try { [IO.File]::WriteAllBytes($levelsFile, $originalLevels) } catch { }
        } else {
            Remove-Item -LiteralPath $levelsFile -Force -ErrorAction SilentlyContinue
        }
        for ($i = 0; $i -lt $insertPaths.Count; $i++) {
            if ($insertExisted[$i]) {
                try { [IO.File]::WriteAllBytes($insertPaths[$i], $insertOriginal[$i]) } catch { }
            } else {
                Remove-Item -LiteralPath $insertPaths[$i] -Force -ErrorAction SilentlyContinue
            }
        }
    }
    if ($null -ne $originalIni) {
        try { [IO.File]::WriteAllBytes($ini, $originalIni) } catch { }
    }
}

exit $exitCode
