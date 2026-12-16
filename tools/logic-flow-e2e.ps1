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
  加 -ExternalLevel（配合 -CustomLevel 或 -Expand）：
    不复制 ACT5-1A；要求 Map\insert1.MAP/.ACT/.PAB 已存在（例如由
    tools\logic-levelpack.ps1 生成）。其余流程与对应模式相同。
  加 -F11Test：
    到 N01 后注入 F11（input 0x145），不触发胜利；验证 flow_next 的
    trigger=f11、call_site=0x401C74，并验证流程表仍生效：
    默认流程表 0 4 命中 → applied=1、next=4、map_load act2-2。
  加 -F11Bypass（可单独使用，隐含 -F11Test）：
    先设 logic_flow_f11=0；同一 F11 步骤要求 applied=0、next=1、
    map_load n-add01（回退原 PAB B）。
  加 -LoadSave（配合 -CustomLevel 或 -Expand）：
    把 save0.sav 复制为 save1.sav，并把存档头 u16@13 和全局头 u16@21 改成插入槽号；启动到
    标题后发送 loadsave 1，要求加载出的关卡为 <插入关卡名>（经游戏自己的
    FUN_00402580 读档入口和已 patch 的关卡表）。仅断言到 map_load：存档
    正文仍来自 N01，加载后的场景不保证稳定；验证后结束并恢复 save1。

  流程：启动游戏（跳过片头）→ 新游戏进 N01 → flowset route west
        → teleport 王母到胜利区 → 走原版胜利
        → 断言 flow_next(source=0, original=1, next=插入槽号, applied=1, trigger=victory)
        → 断言 map_load <插入关卡名>
        → 用右键（button dialog_close）翻页纯剧情关对白
        → 断言 flow_next(source=插入槽号, original=<拷贝 PAB 的 B>, next=1, applied=1, trigger=victory)
        → 断言 map_load n-add01（原第二关）
        → 调试命令 bgm 142：断言 bgm_clamp（142 → 141）
        → 调试命令 branch 15：断言 N-ADD01(1) 的 original target 15 映射到 act2-2(4)、assign/assign_ok

  注意：
    - 只接管 FUN_00401500 的下一关选择；原版 PAB B 链作为回退。
    - F11 也走 FUN_00401500；除 -F11Test 外，测试期间不要按 F11。
    - bin\logic-flow.txt 用 trigger=f11/victory 与 route=east/west 条件选边；同一 source 多条规则按顺序匹配。
    - bin\logic-flow-branch.txt 以 source original_target next_target [assign] 覆盖 FUN_00401660 的分支目标；测试用 1 15 4 branch_used=1。
    - 默认插入的 ACT2-2 与 -CustomLevel/-Expand 拷贝的 ACT5-1A 都是纯剧情关（加载后从 N1 对白开始）。
    - 纯剧情关的 PAB 对白框由右键（0xF10D）或计时器翻页；左键点击不推进。
    - -CustomLevel/-Expand 需要 logic_levels=1（-Expand 另设 logic_level_max=127）；会临时复制关卡文件并在结束时恢复/删除。
    - teleport 是仅用于测试的绕过动作；victory 仍由游戏自己的 PAB 条件触发。

  前置：已构建 bin\shuihu-hook.dll；没有 ShuiHu 进程。
  会临时设置 bin\shim.ini 的 logic/input/logic_flow（-F11 测试时的 logic_flow_f11，以及 -CustomLevel/-Expand 时的 logic_levels 与 logic_level_max）
  并写临时流程表/关卡表；-LoadSave 还会写临时 save1.sav。结束时恢复原 shim.ini、save1 和临时文件。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -CustomLevel
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -Expand
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -CustomLevel -ExternalLevel
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -F11Test
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -F11Test -F11Bypass
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-flow-e2e.ps1 -Expand -LoadSave
#>
[CmdletBinding()]
param(
    [int]$TimeoutSec = 240,
    [switch]$CustomLevel,
    [switch]$Expand,
    [switch]$ExternalLevel,
    [switch]$F11Test,
    [switch]$F11Bypass,
    [switch]$LoadSave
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
$branchFile = Join-Path $bin 'logic-flow-branch.txt'
$mapDir = Join-Path $root 'out\game\Map'
$saveDir = Join-Path $root 'out\game\Save'
$loadSavePath = Join-Path $saveDir 'save1.sav'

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
$branchExisted = $false
$originalBranch = $null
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
$testStarted = Get-Date
$runF11 = [bool]$F11Test -or [bool]$F11Bypass
$loadSaveExisted = $false
$originalLoadSave = $null

try {
    $running = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue)
    for ($w = 0; $w -lt 25 -and $running.Count -gt 0; $w++) {
        Start-Sleep -Milliseconds 200
        $running = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue)
    }
    if ($running.Count -gt 0) {
        throw ('已有 ShuiHu 进程在运行 pid=' + (($running | ForEach-Object Id) -join ',') + '；请先关闭')
    }
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'shuihu-hook.dll'))) { throw '缺少 bin\shuihu-hook.dll，先运行 build\build-hook.bat' }
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'ShuiHuDDraw.dll'))) { throw '缺少 bin\ShuiHuDDraw.dll，先运行 build\build-shim.bat' }
    if (-not (Test-Path -LiteralPath $ini)) { throw ('找不到 ' + $ini) }
    if ($ExternalLevel -and -not ($CustomLevel -or $Expand)) {
        throw '-ExternalLevel 需要与 -CustomLevel 或 -Expand 一起使用'
    }
    if ($LoadSave -and -not ($CustomLevel -or $Expand)) {
        throw '-LoadSave 需要与 -CustomLevel 或 -Expand 一起使用'
    }
    if ($LoadSave -and $runF11) {
        throw '-LoadSave 不能与 -F11Test/-F11Bypass 同时使用'
    }

    $originalIni = [IO.File]::ReadAllBytes($ini)
    $flowExisted = Test-Path -LiteralPath $flowFile
    if ($flowExisted) { $originalFlow = [IO.File]::ReadAllBytes($flowFile) }
    $branchExisted = Test-Path -LiteralPath $branchFile
    if ($branchExisted) { $originalBranch = [IO.File]::ReadAllBytes($branchFile) }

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
    if ($runF11) {
        Set-ShimKey 'logic_flow_f11' $(if ($F11Bypass) { '0' } else { '1' })
    }
    if ($isCustom) { Set-ShimKey 'logic_levels' '1' } else { Set-ShimKey 'logic_levels' '0' }
    Set-ShimKey 'logic_level_max' ([string]$levelMax)
    $flowLines = New-Object System.Collections.Generic.List[string]
    $flowLines.Add('# I-03: N01(0) -> ' + $insertName + '(' + $insertSlot + ') -> N-ADD01(1)')
    $flowLines.Add('# trigger conditions for N01; route=east/west conditions for the inserted level')
    $flowLines.Add('0 2 trigger=other')
    $flowLines.Add('0 ' + $insertSlot + ' trigger=victory')
    $flowLines.Add('0 ' + $insertSlot + ' trigger=f11')
    $flowLines.Add([string]$insertSlot + ' 2 route=east')
    $flowLines.Add([string]$insertSlot + ' 1 route=west')
    $flowText = (($flowLines -join "`r`n") + "`r`n")
    [IO.File]::WriteAllText($flowFile, $flowText, [Text.Encoding]::ASCII)
    $branchText = "# I-03 branch mapping: N-ADD01(1) target 15 -> act2-2(4), assign branch_used=1`r`n1 15 4 branch_used=1`r`n"
    [IO.File]::WriteAllText($branchFile, $branchText, [Text.Encoding]::ASCII)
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
            if ($ExternalLevel) {
                if (-not $existed) {
                    throw ('-ExternalLevel 需要预先存在的关卡文件: ' + $dst)
                }
            } else {
                Copy-Item -LiteralPath $src -Destination $dst -Force
            }
        }
    }
    if ($LoadSave) {
        $save0 = Join-Path $saveDir 'save0.sav'
        if (-not (Test-Path -LiteralPath $save0)) { throw ('缺少源存档: ' + $save0) }
        $save0Bytes = [IO.File]::ReadAllBytes($save0)
        if ($save0Bytes.Length -lt 15 -or
            [Text.Encoding]::ASCII.GetString($save0Bytes, 0, 3) -ne 'GAM') {
            throw 'save0.sav 头无效'
        }
        if ([BitConverter]::ToUInt16($save0Bytes, 3) -ne 0x102) {
            throw 'save0.sav 的版本字不是 0x102'
        }
        $loadSaveExisted = Test-Path -LiteralPath $loadSavePath
        if ($loadSaveExisted) { $originalLoadSave = [IO.File]::ReadAllBytes($loadSavePath) }
        $saveBytes = [byte[]]$save0Bytes.Clone()
        $saveBytes[13] = [byte]($insertSlot -band 0xFF)
        $saveBytes[14] = [byte](($insertSlot -shr 8) -band 0xFF)
        # 21-byte file header carries the save-list level; the loader then reads
        # the 14-byte global header at offset 21, whose first u16 is the live level.
        $saveBytes[21] = [byte]($insertSlot -band 0xFF)
        $saveBytes[22] = [byte](($insertSlot -shr 8) -band 0xFF)
        [IO.File]::WriteAllBytes($loadSavePath, $saveBytes)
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
    if ($installed.i03 -notmatch 'branch') { throw 'hook_installed 未声明 i03=branch' }
    if ($installed.i03 -notmatch 'bgm-clamp') { throw 'hook_installed 未声明 i03=bgm-clamp' }
    if ([int]$installed.flow_enabled -ne 1) { throw ('logic_flow 未启用: ' + $installed.flow_enabled) }
    if ($runF11) {
        if ($null -eq $installed.flow_f11) { throw 'hook_installed 缺少 flow_f11' }
        $wantF11 = if ($F11Bypass) { 0 } else { 1 }
        if ([int]$installed.flow_f11 -ne $wantF11) { throw ('flow_f11 不符: ' + $installed.flow_f11) }
    }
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

    if ($LoadSave) {
        $loadBefore = Get-MaxSeq
        Send-LogicCommands @('loadsave 1')
        [void](Wait-LogicEvent -Name 'map_load' -AfterSeq $loadBefore -WaitSec 45 -Filter { param($e) $e.map_name -match $insertName })
        Write-Host ('[PASS] loadsave 1：存档头槽位 ' + $insertSlot + ' → 加载 ' + $insertName)
        Write-Host ('[PASS] I-03 读档入口测试通过（level_limit=' + $levelMax + '）')
        return
    }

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

    if ($runF11) {
        $f11Before = Get-MaxSeq
        Send-LogicCommands @('f11', 'wait 1000')
        $f11Result = Wait-CommandResult -Command 'f11' -AfterSeq $f11Before -WaitSec 20
        if ([int]$f11Result.ok -ne 1) { throw ('f11 命令失败: ' + ($f11Result | ConvertTo-Json -Compress)) }
        $f11Flow = Wait-LogicEvent -Name 'flow_next' -AfterSeq $f11Before -WaitSec 25
        if ($f11Flow.trigger -ne 'f11') { throw ('F11 flow_next trigger 不符: ' + ($f11Flow | ConvertTo-Json -Compress)) }
        if ([string]$f11Flow.call_site -notmatch '401C74') { throw ('F11 flow_next call_site 不符: ' + $f11Flow.call_site) }
        if ([int]$f11Flow.source -ne 0 -or [int]$f11Flow.original_next -ne 1) {
            throw ('F11 flow_next source/original 不符: ' + ($f11Flow | ConvertTo-Json -Compress))
        }
        if ($F11Bypass) {
            if ([int]$f11Flow.applied -ne 0 -or [int]$f11Flow.next -ne 1) {
                throw ('F11 bypass 应为 applied=0/next=1: ' + ($f11Flow | ConvertTo-Json -Compress))
            }
            [void](Wait-LogicEvent -Name 'map_load' -AfterSeq ([int]$f11Flow.seq) -WaitSec 30 -Filter { param($e) $e.map_name -match 'n-add01' })
            Write-Host ('[PASS] logic_flow_f11=0：F11 回退原 B（applied=0、next=1）并 map_load n-add01（call_site=' + $f11Flow.call_site + '）')
        } else {
            if ([int]$f11Flow.applied -ne 1 -or [int]$f11Flow.next -ne $insertSlot) {
                throw ('F11 流程表未生效: ' + ($f11Flow | ConvertTo-Json -Compress))
            }
            [void](Wait-LogicEvent -Name 'map_load' -AfterSeq ([int]$f11Flow.seq) -WaitSec 30 -Filter { param($e) $e.map_name -match $insertName })
            Write-Host ('[PASS] logic_flow_f11=1：F11 仍按流程表加载 ' + $insertName + '（call_site=' + $f11Flow.call_site + '）')
        }
        Write-Host '[PASS] I-03 F11 入口与策略测试通过'
        return
    }

    # 用 flowset 设置条件变量；插入关卡的下一关边以 route=west 为条件。
    $setBefore = Get-MaxSeq
    Send-LogicCommands @('flowset route west', 'wait 700')
    $setResult = Wait-CommandResult -Command 'flowset' -AfterSeq $setBefore -WaitSec 20
    if ([int]$setResult.ok -ne 1) { throw ('flowset 命令失败: ' + ($setResult | ConvertTo-Json -Compress)) }
    Write-Host '[PASS] flowset route west（条件变量）'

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
    if ($flow0.trigger -ne 'victory' -or [string]$flow0.call_site -notmatch '401CD3') {
        throw ('N01 flow_next 入口标记不符: ' + ($flow0 | ConvertTo-Json -Compress))
    }
    if ($flow0.next_name -ne $tableName) { throw ('N01 下一关名不符: ' + $flow0.next_name) }
    Write-Host ('[PASS] flow_next：N01(0) → ' + $insertName + '(' + $insertSlot + ')（原 B=1 被覆盖；trigger=victory）')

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
    if ($flowInsert.trigger -ne 'victory') {
        throw ($insertName + ' flow_next trigger 不符: ' + ($flowInsert | ConvertTo-Json -Compress))
    }
    if ($flowInsert.next_name -ne 'map\n-add01') { throw ('下一关名不符: ' + $flowInsert.next_name) }
    Write-Host ('[PASS] flow_next：' + $insertName + '(' + $insertSlot + ') → N-ADD01(1)（原 B=' + $insertOrigNext + ' 被覆盖）')

    $map1 = Wait-LogicEvent -Name 'map_load' -AfterSeq ([int]$flowInsert.seq) -WaitSec 30 -Filter { param($e) $e.map_name -match 'n-add01' }
    Write-Host '[PASS] map_load n-add01（第二关恢复）'

    $bgmBefore = Get-MaxSeq
    Send-LogicCommands @('bgm 142')
    $bgmResult = Wait-CommandResult -Command 'bgm' -AfterSeq $bgmBefore -WaitSec 20
    if ([int]$bgmResult.ok -ne 1) { throw ('bgm 命令失败: ' + ($bgmResult | ConvertTo-Json -Compress)) }
    $bgmEvent = Wait-LogicEvent -Name 'bgm_clamp' -AfterSeq $bgmBefore -WaitSec 20
    if ([int]$bgmEvent.requested -ne 142 -or [int]$bgmEvent.applied -ne 141) {
        throw ('bgm_clamp 不符: ' + ($bgmEvent | ConvertTo-Json -Compress))
    }
    Write-Host '[PASS] bgm_clamp：请求 142 → 141（越界兜底）'

    $branchBefore = Get-MaxSeq
    Send-LogicCommands @('wait 1500', 'branch 15')
    $branchResult = Wait-CommandResult -Command 'branch' -AfterSeq $branchBefore -WaitSec 20
    if ([int]$branchResult.ok -ne 1) { throw ('branch 命令失败: ' + ($branchResult | ConvertTo-Json -Compress)) }
    $flowBranch = Wait-LogicEvent -Name 'flow_branch' -AfterSeq $branchBefore -WaitSec 20
    if ([int]$flowBranch.source -ne 1 -or [int]$flowBranch.original_target -ne 15 -or
        [int]$flowBranch.next -ne 4 -or [int]$flowBranch.applied -ne 1) {
        throw ('N-ADD01 flow_branch 不符: ' + ($flowBranch | ConvertTo-Json -Compress))
    }
    if ($flowBranch.assign -ne 'branch_used=1') {
        throw ('N-ADD01 flow_branch assign 不符: ' + ($flowBranch | ConvertTo-Json -Compress))
    }
    if ([int]$flowBranch.assign_ok -ne 1) {
        throw ('N-ADD01 flow_branch assign_ok 不符: ' + ($flowBranch | ConvertTo-Json -Compress))
    }
    $mapBranch = Wait-LogicEvent -Name 'map_load' -AfterSeq ([int]$flowBranch.seq) -WaitSec 30 -Filter { param($e) $e.map_name -match 'act2-2' }
    Write-Host '[PASS] flow_branch：N-ADD01(1) 的 15 被映射到 act2-2(4)（branch 调试调用）'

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
    # 分支调试加载/读档测试可能让游戏重开或留下子进程；只清理本次测试启动的 ShuiHu，
    # 并循环等待几秒，避免新进程在单次扫描之后才出现。
    for ($i = 0; $i -lt 25; $i++) {
        $left = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue | Where-Object {
            try { $_.StartTime -ge $testStarted } catch { $false }
        })
        if ($left.Count -eq 0) { break }
        foreach ($p in $left) { try { $p.Kill() } catch { } }
        Start-Sleep -Milliseconds 200
    }
    Remove-Item -LiteralPath $cmdFile -Force -ErrorAction SilentlyContinue
    if ($flowExisted) {
        try { [IO.File]::WriteAllBytes($flowFile, $originalFlow) } catch { }
    } else {
        Remove-Item -LiteralPath $flowFile -Force -ErrorAction SilentlyContinue
    }
    if ($branchExisted) {
        try { [IO.File]::WriteAllBytes($branchFile, $originalBranch) } catch { }
    } else {
        Remove-Item -LiteralPath $branchFile -Force -ErrorAction SilentlyContinue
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
    if ($LoadSave) {
        if ($loadSaveExisted) {
            try { [IO.File]::WriteAllBytes($loadSavePath, $originalLoadSave) } catch { }
        } else {
            Remove-Item -LiteralPath $loadSavePath -Force -ErrorAction SilentlyContinue
        }
    }
    if ($null -ne $originalIni) {
        try { [IO.File]::WriteAllBytes($ini, $originalIni) } catch { }
    }
}

exit $exitCode
