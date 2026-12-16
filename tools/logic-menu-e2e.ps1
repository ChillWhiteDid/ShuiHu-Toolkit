<#
  logic-menu-e2e.ps1 - 关卡菜单/店铺子菜单/系统选项端到端测试

  流程：启动游戏（跳片头）→ 第一关 → F11 两次到城镇
        → 逐店用 menu_state 断言顶部菜单/店主问候/子菜单项
        → ui_state 断言根控件名与菜单子控件 id/语义名
        → 系统选项：config_state 断言音乐/音效/敵方行動切换，存檔/載入打开存档列表
        → 退出遊戲回到标题；input_enqueue 的 hit 语义名与特殊子控件 id 断言。

  需要：已构建 bin\shuihu-hook.dll；运行前关闭游戏。
  脚本会临时设置 bin\shim.ini 的 logic/input=1，结束时按原字节恢复。
  不会选择存档槽或写入存档；存档/读档只验证窗口打开。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-menu-e2e.ps1
#>
[CmdletBinding()]
param(
    [int]$TimeoutSec = 180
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

function Get-MenuState {
    $before = Get-MaxSeq
    Send-LogicCommands @('menu')
    [void](Wait-CommandResult -Command 'menu' -AfterSeq $before -WaitSec 10)
    $ev = @(Get-LogicEvents | Where-Object { $_.event -eq 'menu_state' -and [int]$_.seq -gt $before } | Select-Object -Last 1)
    if ($null -eq $ev) { throw 'menu_state 未记录' }
    return $ev
}

function Wait-MenuState {
    param([string]$Mode, [string]$Over, [int]$WaitSec = 12)
    $deadline = (Get-Date).AddSeconds($WaitSec)
    $last = $null
    do {
        $last = Get-MenuState
        if ([int]$last.ok -eq 1 -and $last.mode -eq $Mode -and $last.over_name -eq $Over) { return $last }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw ("菜单状态未达预期: mode=$Mode over=$Over; last=" + ($last | ConvertTo-Json -Compress))
}

function Get-ConfigState {
    $before = Get-MaxSeq
    Send-LogicCommands @('config')
    [void](Wait-CommandResult -Command 'config' -AfterSeq $before -WaitSec 10)
    $ev = @(Get-LogicEvents | Where-Object { $_.event -eq 'config_state' -and [int]$_.seq -gt $before } | Select-Object -Last 1)
    if ($null -eq $ev) { throw 'config_state 未记录' }
    return $ev
}

function Get-UiState {
    $before = Get-MaxSeq
    Send-LogicCommands @('ui')
    [void](Wait-CommandResult -Command 'ui' -AfterSeq $before -WaitSec 10)
    $ev = @(Get-LogicEvents | Where-Object { $_.event -eq 'ui_state' -and [int]$_.seq -gt $before } | Select-Object -Last 1)
    if ($null -eq $ev) { throw 'ui_state 未记录' }
    return $ev
}

function Assert-UiChildNames {
    param([string]$Group, [string[]]$Names)
    $ui = Get-UiState
    $actual = @($ui.controls | Where-Object { $_.group -eq $Group } | ForEach-Object { $_.name })
    foreach ($n in $Names) {
        if ($actual -notcontains $n) {
            throw ('ui_state 的 ' + $Group + ' 缺少控件 ' + $n + '；实际: ' + ($actual -join ','))
        }
    }
}

function Test-NonZeroHex([string]$Value) {
    if ([string]::IsNullOrEmpty($Value)) { return $false }
    return ($Value -notmatch '^0x0+$')
}

function Open-ShopSubmenu {
    param([string]$TopAlias, [string]$Mode)
    Send-LogicCommands @("button $TopAlias", 'wait 1000')
    [void](Wait-MenuState -Mode $Mode -Over 'text')
    Send-LogicCommands @('button dialog_close', 'wait 800')
    [void](Wait-MenuState -Mode $Mode -Over 'none')
}

function Close-ShopSubmenu {
    param([string]$Mode, [string]$LeaveAlias)
    Send-LogicCommands @("button $LeaveAlias", 'wait 1000')
    [void](Wait-MenuState -Mode 'main' -Over 'text')
    Send-LogicCommands @('button dialog_close', 'wait 800')
    [void](Wait-MenuState -Mode 'main' -Over 'none')
}

function Test-SubmenuWindow {
    param([string]$Mode, [string]$Alias, [string]$Over, [string]$CloseCommand)
    Send-LogicCommands @("button $Alias", 'wait 1000')
    [void](Wait-MenuState -Mode $Mode -Over $Over)
    Send-LogicCommands @($CloseCommand, 'wait 900')
    [void](Wait-MenuState -Mode $Mode -Over 'none')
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
    $installedEvent = $null
    while ((Get-Date) -lt $deadline) {
        foreach ($e in @(Get-LogicEvents)) {
            if ($e.event -eq 'hook_installed') { $installed = $true; $installedEvent = $e }
            if ($e.event -eq 'install_failed') { throw ('hook 安装失败: ' + $e.reason) }
        }
        if ($installed) { break }
        Start-Sleep -Milliseconds 200
    }
    if (-not $installed) { throw 'logic 层未安装（检查 shim.ini logic=1 与 hook DLL）' }
    if ([string]$installedEvent.i01 -notmatch 'frame_poll') { throw 'logic 层未安装 frame_poll hook' }

    # 进入 N01，再 F11 两次到 n-add02（城镇）。
    $navBefore = Get-MaxSeq
    $lines = @('wait 1000', 'button title_newgame', 'wait 3000', 'button char_confirm', 'wait 15000')
    for ($i = 0; $i -lt 32; $i++) {
        $lines += 'click 320 400'
        $lines += 'wait 700'
    }
    $lines += @('wait 1000', 'state')
    Send-LogicCommands $lines
    [void](Wait-CommandResult -Command 'state' -AfterSeq $navBefore -WaitSec $TimeoutSec)
    [void](Wait-LogicEvent -Name 'map_load' -AfterSeq $navBefore -WaitSec 30 -Filter { param($e) $e.map_name -match 'n01' })
    Write-Host '[PASS] 标题→新游戏→第一关'

    foreach ($target in @('n-add01', 'n-add02')) {
        $before = Get-MaxSeq
        Send-LogicCommands @('f11', 'wait 2500')
        $r = Wait-CommandResult -Command 'f11' -AfterSeq $before -WaitSec 20
        if ([int]$r.ok -ne 1) { throw ('f11 失败: ' + $r.detail) }
        [void](Wait-LogicEvent -Name 'map_load' -AfterSeq $before -WaitSec 25 -Filter { param($e) $e.map_name -match $target })
        Start-Sleep -Milliseconds 500
    }
    [void](Wait-MenuState -Mode 'main' -Over 'none')
    Write-Host '[PASS] F11 → n-add01 → n-add02，城镇主菜单就绪'
    Assert-UiChildNames -Group 'level_main' -Names @('shop_hotel', 'shop_weapon', 'shop_blacksmith', 'shop_medicine', 'shop_pawn', 'system_options', 'level_leave')
    $ui = Get-UiState
    $rootNames = @($ui.controls | Where-Object { $_.group -eq 'root' } | ForEach-Object { $_.name })
    foreach ($n in @('scene_view', 'status_panel', 'narration_text', 'level')) {
        if ($rootNames -notcontains $n) {
            throw ('ui_state 的 root 缺少控件 ' + $n + '；实际: ' + ($rootNames -join ','))
        }
    }

    # 酒店：四个子菜单项（top → 问候 → 子菜单）。
    Open-ShopSubmenu -TopAlias 'shop_hotel' -Mode 'hotel'
    Assert-UiChildNames -Group 'level_sub' -Names @('hotel_talk', 'shop_buy', 'shop_items', 'hotel_leave')
    Test-SubmenuWindow -Mode 'hotel' -Alias 'hotel_talk' -Over 'text' -CloseCommand 'button dialog_close'
    Test-SubmenuWindow -Mode 'hotel' -Alias 'hotel_buy' -Over 'shop_buy' -CloseCommand 'rclick 320 400'
    Test-SubmenuWindow -Mode 'hotel' -Alias 'hotel_items' -Over 'items' -CloseCommand 'button dialog_close'
    Close-ShopSubmenu -Mode 'hotel' -LeaveAlias 'hotel_leave'
    Write-Host '[PASS] 酒店：shop_hotel / hotel_talk / hotel_buy / hotel_items / hotel_leave'

    # 武器店：买、物品、離開。
    Open-ShopSubmenu -TopAlias 'shop_weapon' -Mode 'weapon'
    Assert-UiChildNames -Group 'level_sub' -Names @('shop_buy', 'shop_items', 'shop_leave')
    Test-SubmenuWindow -Mode 'weapon' -Alias 'shop_buy' -Over 'shop_buy' -CloseCommand 'rclick 320 400'
    Test-SubmenuWindow -Mode 'weapon' -Alias 'shop_items' -Over 'items' -CloseCommand 'button dialog_close'
    Close-ShopSubmenu -Mode 'weapon' -LeaveAlias 'shop_leave'
    Write-Host '[PASS] 武器店：shop_weapon / shop_buy / shop_items / shop_leave'

    # 打鐵鋪：沒有「買」；有「打鐵」。
    Open-ShopSubmenu -TopAlias 'shop_blacksmith' -Mode 'blacksmith'
    Assert-UiChildNames -Group 'level_sub' -Names @('blacksmith_forge', 'shop_items', 'shop_leave')
    $before = Get-MaxSeq
    Send-LogicCommands @('button shop_buy', 'wait 800')
    $r = Wait-CommandResult -Command 'button' -AfterSeq $before -WaitSec 10
    if ([int]$r.ok -ne 0 -or $r.detail -notmatch 'no buy') {
        throw ('blacksmith 的 shop_buy 应该被拒绝: ' + $r.detail)
    }
    Test-SubmenuWindow -Mode 'blacksmith' -Alias 'blacksmith_forge' -Over 'forge' -CloseCommand 'button dialog_close'
    Test-SubmenuWindow -Mode 'blacksmith' -Alias 'shop_items' -Over 'items' -CloseCommand 'button dialog_close'
    Close-ShopSubmenu -Mode 'blacksmith' -LeaveAlias 'shop_leave'
    Write-Host '[PASS] 打鐵鋪：shop_blacksmith / blacksmith_forge / shop_items / shop_leave（shop_buy 被拒绝）'

    # 藥鋪：买、物品、離開。
    Open-ShopSubmenu -TopAlias 'shop_medicine' -Mode 'medicine'
    Assert-UiChildNames -Group 'level_sub' -Names @('shop_buy', 'shop_items', 'shop_leave')
    Test-SubmenuWindow -Mode 'medicine' -Alias 'shop_buy' -Over 'shop_buy' -CloseCommand 'rclick 320 400'
    Test-SubmenuWindow -Mode 'medicine' -Alias 'shop_items' -Over 'items' -CloseCommand 'button dialog_close'
    Close-ShopSubmenu -Mode 'medicine' -LeaveAlias 'shop_leave'
    Write-Host '[PASS] 藥鋪：shop_medicine / shop_buy / shop_items / shop_leave'

    # 當鋪：典當、买、物品、離開。
    Open-ShopSubmenu -TopAlias 'shop_pawn' -Mode 'pawn'
    Assert-UiChildNames -Group 'level_sub' -Names @('pawn_trade', 'shop_buy', 'shop_items', 'shop_leave')
    Test-SubmenuWindow -Mode 'pawn' -Alias 'pawn_trade' -Over 'pawn_trade' -CloseCommand 'button dialog_close'
    Test-SubmenuWindow -Mode 'pawn' -Alias 'shop_buy' -Over 'shop_buy' -CloseCommand 'rclick 320 400'
    Test-SubmenuWindow -Mode 'pawn' -Alias 'shop_items' -Over 'items' -CloseCommand 'button dialog_close'
    Close-ShopSubmenu -Mode 'pawn' -LeaveAlias 'shop_leave'
    Write-Host '[PASS] 當鋪：shop_pawn / pawn_trade / shop_buy / shop_items / shop_leave'

    # 系统选项：窗口状态、音乐/音效/敵方行動开关。
    Send-LogicCommands @('button system_options', 'wait 1200')
    [void](Wait-MenuState -Mode 'main' -Over 'system_options')
    $base = Get-ConfigState

    Send-LogicCommands @('button system_music', 'wait 900')
    $after = Get-ConfigState
    if ([int]$after.midi -eq [int]$base.midi) { throw ('system_music 未切换 midi: ' + ($after | ConvertTo-Json -Compress)) }
    Send-LogicCommands @('button system_music', 'wait 900')
    $restored = Get-ConfigState
    if ([int]$restored.midi -ne [int]$base.midi) { throw 'system_music 第二次点击未恢复 midi' }
    Write-Host '[PASS] 系统选项：音樂 切换 midi（0x47cb3）'

    Send-LogicCommands @('button system_sound', 'wait 900')
    $after = Get-ConfigState
    if ([int]$after.voice -eq [int]$base.voice) { throw ('system_sound 未切换 voice: ' + ($after | ConvertTo-Json -Compress)) }
    if ([int]$after.sound -ne [int]$base.sound) { throw 'system_sound 意外改动了 sound（0x47ca8 低字节）' }
    Send-LogicCommands @('button system_sound', 'wait 900')
    $restored = Get-ConfigState
    if ([int]$restored.voice -ne [int]$base.voice) { throw 'system_sound 第二次点击未恢复 voice' }
    Write-Host '[PASS] 系统选项：音效 切换 voice（0x47ca9），sound 不变'

    Send-LogicCommands @('button system_enemy_action', 'wait 900')
    $after = Get-ConfigState
    if ([int]$after.view_enemy -eq [int]$base.view_enemy) { throw ('system_enemy_action 未切换 view_enemy: ' + ($after | ConvertTo-Json -Compress)) }
    Send-LogicCommands @('button system_enemy_action', 'wait 900')
    $restored = Get-ConfigState
    if ([int]$restored.view_enemy -ne [int]$base.view_enemy) { throw 'system_enemy_action 第二次点击未恢复 view_enemy' }
    Write-Host '[PASS] 系统选项：敵方行動 切换 view_enemy（0x47d7c）'

    # 存档/读档：只验证存档列表窗口打开/关闭；save_dialog 由 root 或 system window 子控件表扫描。
    $menu = Get-MenuState
    if ((Test-NonZeroHex $menu.save_dialog) -or (Test-NonZeroHex $menu.load_dialog)) { throw '存档/读档列表在打开前已存在' }
    Send-LogicCommands @('button system_save', 'wait 1200', 'menu')
    $menu = Get-MenuState
    if (-not (Test-NonZeroHex $menu.save_dialog)) { throw 'system_save 后未检测到存档列表窗口' }
    if ($menu.over_name -ne 'system_options') { throw 'system_save 后系统选项窗口状态异常' }
    Send-LogicCommands @('button dialog_close', 'wait 1000')
    $menu = Get-MenuState
    if (Test-NonZeroHex $menu.save_dialog) { throw '关闭后存档列表窗口仍存在' }
    if ($menu.over_name -ne 'system_options') { throw '关闭存档列表后系统选项窗口已消失' }
    Write-Host '[PASS] 系统选项：存檔 打开/关闭存档列表'

    Send-LogicCommands @('button system_load', 'wait 1200', 'menu')
    $menu = Get-MenuState
    if (-not (Test-NonZeroHex $menu.load_dialog)) { throw 'system_load 后未检测到读档列表窗口' }
    if ($menu.over_name -ne 'system_options') { throw 'system_load 后系统选项窗口状态异常' }
    Send-LogicCommands @('button dialog_close', 'wait 1000')
    $menu = Get-MenuState
    if (Test-NonZeroHex $menu.load_dialog) { throw '关闭后读档列表窗口仍存在' }
    if ($menu.over_name -ne 'system_options') { throw '关闭读档列表后系统选项窗口已消失' }
    Write-Host '[PASS] 系统选项：載入 打开/关闭读档列表'

    # 退出遊戲：回到标题（level 卸载）。
    Send-LogicCommands @('button system_exit', 'wait 2500')
    $deadline = (Get-Date).AddSeconds(10)
    $title = $false
    do {
        $menu = Get-MenuState
        if ([int]$menu.ok -eq 0) { $title = $true; break }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    if (-not $title) { throw 'system_exit 后未回到标题（level 仍存在）' }
    Write-Host '[PASS] 系统选项：退出遊戲 回到标题'

    $hits = @(Get-LogicEvents | Where-Object { $_.event -eq 'input_enqueue' -and $_.hit })
    $hitNames = @($hits | ForEach-Object { [string]$_.hit } | Sort-Object -Unique)
    $expectedHits = @('shop_hotel', 'shop_weapon', 'shop_blacksmith', 'shop_medicine', 'shop_pawn', 'system_options', 'hotel_talk', 'shop_buy', 'shop_items', 'hotel_leave', 'shop_leave', 'blacksmith_forge', 'pawn_trade')
    foreach ($n in $expectedHits) {
        if ($hitNames -notcontains $n) {
            throw ('input_enqueue 缺少命中语义名 ' + $n + '；实际: ' + ($hitNames -join ','))
        }
    }
    $forgeHit = @($hits | Where-Object { $_.hit -eq 'blacksmith_forge' } | Select-Object -First 1)
    $pawnHit = @($hits | Where-Object { $_.hit -eq 'pawn_trade' } | Select-Object -First 1)
    if ($forgeHit.Count -ne 1 -or [int]$forgeHit[0].hit_id -ne 8) { throw '打鐵鋪子菜单命中 id 应为 8' }
    if ($pawnHit.Count -ne 1 -or [int]$pawnHit[0].hit_id -ne 7) { throw '當鋪子菜单命中 id 应为 7' }
    Write-Host '[PASS] 原始输入：hit 控件语义名与子控件 id（ui_state / input_enqueue）'

    Write-Host '[PASS] I-02 菜单/系统选项端到端测试通过'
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
