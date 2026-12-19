<#
  logic-skill-e2e.ps1 - I-04 技能覆盖 / 自定义形状 / 新资源原型测试

  流程：启动游戏（跳过片头）→ 新游戏进 N01 → 关闭条件面板/打开指令环
        → 关闭指令环 → 把王進移到 (6,9) → 施放技能 1 打目标 4。
  测试在 bin\logic-skills.txt 覆盖 class=1 / skill index=1：
        action=2, width=2；段 0 在 frame=5、倍率 10、特效 12；
        段 1 在 frame=12、倍率 20、特效 4。
  通过 skill_override 事件检查段 0/1/2 依次出现且 effects 为 12/4/39，
  并检查 unit_skill 与 hp_apply。
  加 -Shape 时追加 5 格自定义 cell（目标中心及东向延伸 2 格等），检查
  skill_shape 事件及两个目标格（x=6 与 x=8, y=10）的伤害；不加时检查原始逐段特效生成。
  加 -Resources 时先备份 MAN.LIB/EFFECT.LIB，追加一个 MAN 动作组和新 EFFECT 编号，
  用新动作组 action、新特效 fx 和 5 格自定义形状执行施放，结束后恢复原 LIB 并校验哈希。
  加 -EffectPack -StageFx 时在技能行追加 fx2=<EffectPack 新特效号>、fx3=39，
  验证阶段 1 覆盖实际播放拓展特效，并验证阶段 2 接回 39 后完成最终结算。
  加 -EffectPack -StageFxBoth 时 fx2=fx3=<EffectPack 新特效号>，验证阶段 1 与阶段 2
  都实际播放拓展特效（阶段 2 仍需当前格有合法目标）并完成最终结算。

  前置：已构建 bin\ShuiHuDDraw.dll 与 bin\shuihu-hook.dll；当前没有 ShuiHu 进程。
  会临时改写 bin\shim.ini 的 logic/input/logic_skills，写 bin\logic-skills.txt，
  结束时按原字节恢复 shim.ini 与技能文件，并结束自己启动的游戏进程。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1 -Shape
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-skill-e2e.ps1 -Resources
    powershell -NoProfile -ExecutionPolicy Bypass -File tools/logic-skill-e2e.ps1 -EffectPack -StageFx
    powershell -NoProfile -ExecutionPolicy Bypass -File tools/logic-skill-e2e.ps1 -EffectPack -StageFxBoth
#>
[CmdletBinding()]
param(
    [int]$TimeoutSec = 150,
    [switch]$Shape,
    [switch]$Resources,
    [switch]$EffectPack,
    [switch]$StageFx,
    [switch]$StageFxBoth,
    [int]$ExtensionEffectId = 61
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
$effectLib = Join-Path $root 'out\game\Data\EFFECT.LIB'
$manLib = Join-Path $root 'out\game\Data\MAN.LIB'
$packer = Join-Path $root 'tools\man-effect-pack.ps1'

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
$resourceDir = $null
$resourceSwapped = $false
$effectHash = $null
$manHash = $null
$newEffectId = 0
$newActionIndex = 0

try {
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'shuihu-hook.dll'))) { throw '缺少 bin\shuihu-hook.dll，先运行 build\build-hook.bat' }
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'ShuiHuDDraw.dll'))) { throw '缺少 bin\ShuiHuDDraw.dll，先运行 build\build-shim.bat' }
    if (-not (Test-Path -LiteralPath $ini)) { throw ('找不到 ' + $ini) }
    $running = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessName -ne 'ShuiHuEdit' })
    for ($w = 0; $w -lt 25 -and $running.Count -gt 0; $w++) {
        Start-Sleep -Milliseconds 200
        $running = @(Get-Process -Name 'ShuiHu*' -ErrorAction SilentlyContinue |
            Where-Object { $_.ProcessName -ne 'ShuiHuEdit' })
    }
    if ($running.Count -gt 0) {
        throw ('已有 ShuiHu 进程在运行 pid=' + (($running | ForEach-Object Id) -join ',') + '；请先关闭')
    }

    if ($StageFx -and -not $EffectPack) {
        throw '-StageFx 需要同时指定 -EffectPack（阶段 1 使用拓展特效，请提供可用的拓展特效编号）'
    }
    if ($StageFxBoth -and -not $EffectPack) {
        throw '-StageFxBoth 需要同时指定 -EffectPack（阶段 1/2 均使用拓展特效，请提供可用的拓展特效编号）'
    }
    $useShape = ($Shape -or $Resources -or $EffectPack -or $StageFx -or $StageFxBoth)
    if ($EffectPack) {
        $packFile = Join-Path $bin 'effects-ext\pack.txt'
        if (-not (Test-Path -LiteralPath $packFile)) {
            throw ('缺少扩展特效包: ' + $packFile)
        }
        $packText = [IO.File]::ReadAllText($packFile, [Text.Encoding]::UTF8)
        if ($packText -notmatch ('(?m)^\s*effect\s+' + $ExtensionEffectId.ToString() + '\s+')) {
            throw ('扩展特效包没有 effect ' + $ExtensionEffectId)
        }
        $extensionHit = 1
        foreach ($line in ($packText -split "`r?`n")) {
            if ($line -match ('^\s*effect\s+' + $ExtensionEffectId.ToString() + '\s+')) {
                if ($line -match '\bhit=(-?\d+)\b') { $extensionHit = [int]$Matches[1] }
                break
            }
        }
        if (-not (Test-Path -LiteralPath $effectLib) -or -not (Test-Path -LiteralPath $manLib)) {
            throw '缺少 out\game\Data\EFFECT.LIB 或 MAN.LIB'
        }
        $effectHash = (Get-FileHash -LiteralPath $effectLib -Algorithm SHA256).Hash
        $manHash = (Get-FileHash -LiteralPath $manLib -Algorithm SHA256).Hash
    }
    if ($Resources) {
        if (-not (Test-Path -LiteralPath $packer)) { throw ('缺少资源打包工具: ' + $packer) }
        if (-not (Test-Path -LiteralPath $effectLib) -or -not (Test-Path -LiteralPath $manLib)) {
            throw '缺少 out\game\Data\EFFECT.LIB 或 MAN.LIB'
        }
        $resourceDir = Join-Path ([IO.Path]::GetTempPath()) ('shuihu-resource-e2e-' + [Guid]::NewGuid().ToString('N'))
        if (Test-Path -LiteralPath $resourceDir) { throw ('临时目录已存在: ' + $resourceDir) }
        New-Item -ItemType Directory -Path $resourceDir -Force | Out-Null
        Write-Host ('[INFO] 资源测试备份目录: ' + $resourceDir)
        $effectHash = (Get-FileHash -LiteralPath $effectLib -Algorithm SHA256).Hash
        $manHash = (Get-FileHash -LiteralPath $manLib -Algorithm SHA256).Hash
        $effectBackup = Join-Path $resourceDir 'EFFECT.ORIG.LIB'
        $manBackup = Join-Path $resourceDir 'MAN.ORIG.LIB'
        $effectNew = Join-Path $resourceDir 'EFFECT.NEW.LIB'
        $manNew = Join-Path $resourceDir 'MAN.NEW.LIB'
        Copy-Item -LiteralPath $effectLib -Destination $effectBackup -Force
        Copy-Item -LiteralPath $manLib -Destination $manBackup -Force
        if ((Get-FileHash -LiteralPath $effectBackup -Algorithm SHA256).Hash -ne $effectHash -or
            (Get-FileHash -LiteralPath $manBackup -Algorithm SHA256).Hash -ne $manHash) {
            throw '资源备份哈希校验失败'
        }
        $resourceSwapped = $true
        $effectOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $packer `
            -Mode Effect -InputPath $effectLib -OutputPath $effectNew -Frames 5 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw ('EFFECT 打包失败(exit=' + $LASTEXITCODE + '): ' + (($effectOut | Out-String).Trim()))
        }
        $manOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $packer `
            -Mode Man -InputPath $manLib -OutputPath $manNew -Class 1 -ActionCode 0 -SourceGroup 3 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw ('MAN 打包失败(exit=' + $LASTEXITCODE + '): ' + (($manOut | Out-String).Trim()))
        }
        $effectLine = @($effectOut | Where-Object { $_ -match '^new_effect_id=\d+$' })
        $manLine = @($manOut | Where-Object { $_ -match '^new_action_index=\d+$' })
        if ($effectLine.Count -lt 1 -or $manLine.Count -lt 1) {
            throw ('无法解析资源打包结果: EFFECT=' + (($effectOut | Out-String).Trim()) +
                   ' MAN=' + (($manOut | Out-String).Trim()))
        }
        $newEffectId = [int]([regex]::Match([string]$effectLine[0], 'new_effect_id=(\d+)').Groups[1].Value)
        $newActionIndex = [int]([regex]::Match([string]$manLine[0], 'new_action_index=(\d+)').Groups[1].Value)
        if (-not (Test-Path -LiteralPath $effectNew) -or -not (Test-Path -LiteralPath $manNew)) {
            throw '资源打包未生成输出文件'
        }
        Copy-Item -LiteralPath $effectNew -Destination $effectLib -Force
        Copy-Item -LiteralPath $manNew -Destination $manLib -Force
        Write-Host ('[INFO] 已加载新资源: EFFECT id=' + $newEffectId + '，MAN action=' + $newActionIndex)
    }

    $originalIni = [IO.File]::ReadAllBytes($ini)
    $skillExisted = Test-Path -LiteralPath $skillFile
    if ($skillExisted) { $originalSkill = [IO.File]::ReadAllBytes($skillFile) }
    Set-ShimKey 'logic' '1'
    Set-ShimKey 'input' '1'
    Set-ShimKey 'logic_skills' '1'
    $expectedAction = 2
    $fx0 = 12
    $mult1 = 20
    if ($Resources) {
        $expectedAction = $newActionIndex
        $fx0 = $newEffectId
        $mult1 = 0
    } elseif ($EffectPack) {
        $expectedAction = 2
        $fx0 = $ExtensionEffectId
        $mult1 = 0
    }
    $stageText = ''
    $stage2Fx = 39
    if ($StageFxBoth) { $stage2Fx = $ExtensionEffectId }
    if ($StageFx -or $StageFxBoth) { $stageText = " fx2=$ExtensionEffectId fx3=$stage2Fx" }
    $skillText = "# I-04: class=1 skill=1, action=$expectedAction width=2, two timing fx`r`n" +
        "skill 1 1 action=$expectedAction width=2$stageText`r`n" +
        "seg 1 1 0 frame=5 mult=10 dir=0 fx=$fx0`r`n" +
        "seg 1 1 1 frame=12 mult=$mult1 dir=0 fx=4`r`n"
    if ($useShape) {
        $skillText += "shape 1 1 0 0`r`n" +
            "shape 1 1 1 0`r`n" +
            "shape 1 1 2 0`r`n" +
            "shape 1 1 0 1`r`n" +
            "shape 1 1 0 -1`r`n"
    }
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
    $hwnd = Wait-GameTitle -ProcessId $gamePid -LogPath $shimLog -AfterIntroWaitSec 16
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
    if ($installed.i04 -notmatch 'skill-override' -or $installed.i04 -notmatch 'effect-tick') {
        throw ('hook_installed 未声明 i04 完整能力: ' + $installed.i04)
    }
    $skillFileEvents = @(Get-LogicEvents | Where-Object { $_.event -eq 'skill_file' })
    $expectShapes = 0
    if ($useShape) { $expectShapes = 1 }
    if ($skillFileEvents.Count -ne 1 -or [int]$skillFileEvents[0].opened -ne 1 -or
        [int]$skillFileEvents[0].defs -ne 1 -or [int]$skillFileEvents[0].errors -ne 0 -or
        [int]$skillFileEvents[0].shapes -ne $expectShapes) {
        throw ('skill_file 事件不符: ' + ($skillFileEvents | ConvertTo-Json -Compress))
    }
    if ($EffectPack) {
        $extEvents = @(Get-LogicEvents | Where-Object { $_.event -eq 'effect_ext' })
        if ($extEvents.Count -ne 1 -or [int]$extEvents[0].opened -ne 1 -or
            [int]$extEvents[0].effects -lt 1 -or [int]$extEvents[0].frames -lt 1 -or
            [int]$extEvents[0].merged -ne 1 -or [int]$extEvents[0].patched -ne 1) {
            throw ('effect_ext 事件不符: ' + ($extEvents | ConvertTo-Json -Compress))
        }
        if ([int]$extEvents[0].sounds -gt 0 -and [int]$extEvents[0].sound_patch -ne 1) {
            throw ('effect_ext 音效 hook 未安装: ' + ($extEvents[0] | ConvertTo-Json -Compress))
        }
    }
    Write-Host '[PASS] hook_installed.i04=skill-override+effect-tick，技能文件解析 defs=1/errors=0'

    # 新游戏 → 建角 → 第一关对话；与 logic-e2e.ps1 相同的导航。
    $before = Get-MaxSeq
    $lines = @('wait 4000', 'button title_newgame', 'wait 2500', 'button char_confirm', 'wait 18000')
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
    $allWaitMs = 8000
    $settleWaitMs = 1000
    if ($StageFx -or $StageFxBoth) { $allWaitMs = 15000; $settleWaitMs = 5000 }
    $lines = @('button dialog_close', 'wait 700',
               'select 0', 'wait 300',
               'move 0 6 9', 'waitidle 0 5000', 'unit 0',
               'select 0', 'wait 200',
               'skill 0 1 4', 'waitidle 0 5000', ('waitidle all ' + $allWaitMs),
               ('wait ' + $settleWaitMs), 'unit 4', 'unit 0', 'state')
    Send-LogicCommands $lines
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec $TimeoutSec)
    $all = @(Get-LogicEvents)
    $new = @($all | Where-Object { [int]$_.seq -gt $before })

    if ($EffectPack) {
        if ((Get-FileHash -LiteralPath $effectLib -Algorithm SHA256).Hash -ne $effectHash -or
            (Get-FileHash -LiteralPath $manLib -Algorithm SHA256).Hash -ne $manHash) {
            throw '扩展特效测试期间原版 EFFECT.LIB/MAN.LIB 被改写'
        }
    }

    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'skill' -and [int]$_.ok -eq 1 })) {
        throw 'skill 命令未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'unit_skill' -and $_.actor.name -eq '王進' -and [int]$_.skill_index -eq 1 -and $_.target.name -eq '士兵' })) {
        throw 'I-01 未记录王進使用技能 1 指向士兵的 unit_skill'
    }

    $ovAll = @($all | Where-Object { $_.event -eq 'skill_override' -and [int]$_.class_id -eq 1 -and [int]$_.skill -eq 1 })
    $expected = @(
        @{ Segment = 0; Effect = $fx0 },
        @{ Segment = 1; Effect = 4 },
        @{ Segment = 2; Effect = 39 }
    )
    foreach ($want in $expected) {
        $hit = $ovAll | Where-Object {
            [int]$_.segment -eq $want.Segment -and [int]$_.effect -eq $want.Effect -and
            [int]$_.action -eq $expectedAction -and [int]$_.width -eq 2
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
    if ($StageFx -or $StageFxBoth) {
        $stageOverrides = @($new | Where-Object {
            $_.event -eq 'skill_override' -and [int]$_.class_id -eq 1 -and [int]$_.skill -eq 1
        })
        foreach ($want in $expected) {
            $stageHit = $stageOverrides | Where-Object {
                [int]$_.segment -eq $want.Segment -and [int]$_.effect -eq $want.Effect -and
                [int]$_.effect2 -eq $ExtensionEffectId -and [int]$_.effect3 -eq $stage2Fx
            }
            if (-not $stageHit) {
                throw ('阶段 1/2 覆盖未逐段生效（segment=' + $want.Segment + '）: ' +
                    (($new | Where-Object { $_.event -eq 'skill_override' }) | ConvertTo-Json -Compress))
            }
        }
    }
    if ($useShape) {
        $shapeNew = @($new | Where-Object { $_.event -eq 'skill_shape' -and [int]$_.class_id -eq 1 -and [int]$_.skill -eq 1 })
        $sh0 = $shapeNew | Where-Object { [int]$_.segment -eq 0 -and [int]$_.effect -eq $fx0 -and [int]$_.mult -eq 10 -and [int]$_.cells -eq 5 -and [int]$_.spawned -eq 5 }
        $sh1 = $null
        if ($mult1 -ne 0) {
            $sh1 = $shapeNew | Where-Object { [int]$_.segment -eq 1 -and [int]$_.effect -eq 4 -and [int]$_.mult -eq $mult1 -and [int]$_.cells -eq 5 -and [int]$_.spawned -eq 5 }
        }
        if (-not $sh0 -or ($mult1 -ne 0 -and -not $sh1)) {
            throw ('缺少两段自定义形状生成: ' + ($shapeNew | ConvertTo-Json -Compress))
        }
    } else {
        $fxNew = @($new | Where-Object { $_.event -eq 'skill_effect' -and [int]$_.class_id -eq 1 -and [int]$_.skill -eq 1 })
        $fxEvent0 = $fxNew | Where-Object { [int]$_.segment -eq 0 -and [int]$_.effect -eq 12 -and [int]$_.mult -eq 10 }
        $fxEvent1 = $fxNew | Where-Object { [int]$_.segment -eq 1 -and [int]$_.effect -eq 4 -and [int]$_.mult -eq 20 }
        if (-not $fxEvent0 -or -not $fxEvent1) {
            throw ('缺少两段特效生成: ' + ($fxNew | ConvertTo-Json -Compress))
        }
    }
    if (-not ($new | Where-Object { $_.event -eq 'hp_apply' -and [int]$_.team -eq 2 -and [int]$_.damage -gt 0 })) {
        throw '技能未造成 hp_apply 伤害'
    }
    if ($useShape) {
        $hpNear = @($new | Where-Object { $_.event -eq 'hp_apply' -and [int]$_.team -eq 2 -and [int]$_.x -eq 6 -and [int]$_.y -eq 10 -and [int]$_.damage -gt 0 })
        $hpEast = @($new | Where-Object { $_.event -eq 'hp_apply' -and [int]$_.team -eq 2 -and [int]$_.x -eq 8 -and [int]$_.y -eq 10 -and [int]$_.damage -gt 0 })
        if (-not $hpNear -or -not $hpEast) {
            throw ('形状未同时命中中心与东侧敌人: ' + (($new | Where-Object { $_.event -eq 'hp_apply' }) | ConvertTo-Json -Compress))
        }
    }
    if ($EffectPack) {
        $soundEvents = @($new | Where-Object { $_.event -eq 'effect_ext_sound' -and [int]$_.effect -eq $ExtensionEffectId })
        if ($soundEvents.Count -lt 1 -or -not ($soundEvents | Where-Object { [int]$_.ok -eq 1 })) {
            throw ('扩展特效音效未成功播放: ' + ($soundEvents | ConvertTo-Json -Compress))
        }
        $hitEvents = @($new | Where-Object { $_.event -eq 'effect_ext_hit' -and [int]$_.effect -eq $ExtensionEffectId })
        if (-not ($hitEvents | Where-Object { [int]$_.hit -eq $extensionHit })) {
            throw ('扩展特效命中时序未使用 pack 的 hit=' + $extensionHit + ': ' +
                ($hitEvents | ConvertTo-Json -Compress))
        }
        if ($StageFx -or $StageFxBoth) {
            $stage1Hits = @($new | Where-Object {
                $_.event -eq 'effect_ext_hit' -and [int]$_.effect -eq $ExtensionEffectId -and [int]$_.stage -eq 1
            })
            if ($stage1Hits.Count -lt 1) {
                throw ('阶段 1 未实际播放拓展特效 ' + $ExtensionEffectId + ': ' +
                    (($new | Where-Object { $_.event -eq 'effect_ext_hit' }) | ConvertTo-Json -Compress))
            }
            if ($StageFxBoth) {
                $stage2Hits = @($new | Where-Object {
                    $_.event -eq 'effect_ext_hit' -and [int]$_.effect -eq $ExtensionEffectId -and
                    [int]$_.stage -eq 2 -and [int]$_.hit -eq $extensionHit
                })
                if ($stage2Hits.Count -lt 1) {
                    throw ('阶段 2 未实际播放拓展特效 ' + $ExtensionEffectId + '（需阶段 1 命中且当前格有合法目标）: ' +
                        (($new | Where-Object { $_.event -eq 'effect_ext_hit' }) | ConvertTo-Json -Compress))
                }
            }
            if (-not ($new | Where-Object {
                    $_.event -eq 'hp_apply' -and [int]$_.team -eq 2 -and [int]$_.damage -gt 0
                })) {
                throw '阶段 1/2 链没有走到阶段 2 最终结算（没有 hp_apply）'
            }
        }
    }
    Write-Host ('[PASS] skill_override：class=1 skill=1，走段 0→1→2，effect ' + $fx0 + '/4/39，action=' + $expectedAction + '，width=2')
    if ($useShape) {
        if ($mult1 -ne 0) {
            Write-Host ('[PASS] skill_shape：段 0/1 各生成 5 格自定义 cell（effect ' + $fx0 + '/4，mult 10/' + $mult1 + '）')
        } else {
            Write-Host ('[PASS] skill_shape：段 0 生成 5 格自定义 cell（effect ' + $fx0 + '，mult 10）')
        }
        Write-Host '[PASS] 自定义形状命中中心 (6,10) 与东侧延伸格 (8,10) 两个敌人'
    } else {
        Write-Host '[PASS] skill_effect：段 0 生成 effect=12/mult=10，段 1 生成 effect=4/mult=20'
    }
    Write-Host '[PASS] 自定义技能：unit_skill 命中士兵，产生 hp_apply 伤害'
    if ($Resources) {
        Write-Host ('[PASS] 新资源：MAN 动作组 action=' + $newActionIndex + ' 与新 EFFECT id=' + $newEffectId + ' 实际驱动施放并造成伤害')
        Write-Host '[PASS] I-04 新资源（MAN/EFFECT 追加）测试通过'
    } elseif ($EffectPack) {
        Write-Host ('[PASS] 扩展特效包：effect=' + $ExtensionEffectId + ' 来自 bin\effects-ext 运行时合并，原版 EFFECT.LIB/MAN.LIB 哈希未变')
        if ($StageFx) {
            Write-Host ('[PASS] 阶段 1/2 覆盖：fx2=' + $ExtensionEffectId + '、fx3=39；阶段 1 实际播放拓展特效并完成阶段 2 最终结算')
        }
        if ($StageFxBoth) {
            Write-Host ('[PASS] 阶段 1/2 均使用拓展特效：fx2=fx3=' + $ExtensionEffectId +
                '；阶段 1、阶段 2 都实际命中并完成最终结算')
        }
    } elseif ($useShape) {
        Write-Host '[PASS] I-04 自定义形状原型测试通过'
    } else {
        Write-Host '[PASS] I-04 技能记录覆盖原型测试通过'
    }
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
    if ($resourceDir -and (Test-Path -LiteralPath $resourceDir)) {
        if ($resourceSwapped) {
            $effectBackup = Join-Path $resourceDir 'EFFECT.ORIG.LIB'
            $manBackup = Join-Path $resourceDir 'MAN.ORIG.LIB'
            $restoreOk = $true
            try {
                Copy-Item -LiteralPath $effectBackup -Destination $effectLib -Force
                Copy-Item -LiteralPath $manBackup -Destination $manLib -Force
                if ((Get-FileHash -LiteralPath $effectLib -Algorithm SHA256).Hash -ne $effectHash -or
                    (Get-FileHash -LiteralPath $manLib -Algorithm SHA256).Hash -ne $manHash) {
                    $restoreOk = $false
                }
            } catch {
                $restoreOk = $false
                Write-Host ('[FAIL] 资源恢复异常: ' + $_.Exception.Message)
            }
            if ($restoreOk) {
                Write-Host '[INFO] MAN.LIB/EFFECT.LIB 已恢复并校验哈希'
                Remove-Item -LiteralPath $resourceDir -Recurse -Force -ErrorAction SilentlyContinue
            } else {
                Write-Host ('[FAIL] MAN.LIB/EFFECT.LIB 恢复校验失败；备份保留在: ' + $resourceDir)
                $exitCode = 1
            }
        } else {
            Remove-Item -LiteralPath $resourceDir -Recurse -Force -ErrorAction SilentlyContinue
        }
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
