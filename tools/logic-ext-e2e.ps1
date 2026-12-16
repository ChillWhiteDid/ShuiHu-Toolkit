<#
  logic-ext-e2e.ps1 - I-01/I-02 扩展端到端测试（胜利 → 场景切换 → F11 → 城镇菜单）

  流程：启动游戏（跳过片头）→ 新游戏进第一关 → 关闭条件面板并打开/关闭指令环
        → 用 I-02 teleport 把王母放到 N01 撤离区 → 点掉胜利对白
        → 断言 victory / scene=4 / map_load n-add01
        → 用 I-02 f11 跳到 n-add01 → 再断言 map_load n-add02（城镇）
        → 用菜单别名 smoke 点击 shop_hotel，断言命令与 input_enqueue。

  注意：
    teleport 是只用于测试的绕过动作（直接写 unit+0x0A/+0x0C），
    未走地图寻路/回合/射程校验；victory 由游戏自己的 PAB 条件判定触发。

  前置：已构建 bin\shuihu-hook.dll 与 bin\ShuiHuDDraw.dll；没有 ShuiHu 进程。
  会临时设置 bin\shim.ini 的 logic/input=1，结束时按原字节恢复，
  并结束自己启动的游戏进程（不保存）。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\logic-ext-e2e.ps1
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

    # 导航：新游戏 → 建角确定 → 对白 → 停在条件面板。
    $before = Get-MaxSeq
    $lines = @('wait 1000', 'button title_newgame', 'wait 1500', 'button char_confirm', 'wait 15000')
    for ($i = 0; $i -lt 32; $i++) {
        $lines += 'click 320 400'
        $lines += 'wait 700'
    }
    $lines += @('wait 1000', 'state')
    Send-LogicCommands $lines
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec $TimeoutSec)
    Write-Host '[PASS] 标题→新游戏→建角→第一关对话流程'

    # 关闭条件面板；第一次右键若没打开指令环则再右键。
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

    # 指令环已打开；再右键一次关掉，回到可接收 PAB 条件判定的战斗界面。
    $before = Get-MaxSeq
    Send-LogicCommands @('button dialog_close', 'wait 700', 'state')
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec 20)

    # 用测试命令把王母传送到 N01 胜利区（23..25, 52..53）；由 PAB 段 6 判定。
    $before = Get-MaxSeq
    Send-LogicCommands @('teleport 1 24 52', 'wait 3000')
    $lines = @()
    for ($i = 0; $i -lt 20; $i++) {
        $lines += 'click 320 400'
        $lines += 'wait 500'
    }
    Send-LogicCommands $lines

    $victory = Wait-LogicEvent -Name 'victory' -AfterSeq $before -WaitSec 45
    if ([int]$victory.map -ne 0) { throw ('victory 的 map 不是 N01: ' + $victory.map) }
    Write-Host '[PASS] I-01 victory：传送到 (24,52) 后 PAB 条件触发胜利'

    # 胜利处理完毕后还会停在结局屏，需要再点一次左键推进；多点几次兜底。
    $sceneReady = $false
    for ($i = 0; $i -lt 6 -and -not $sceneReady; $i++) {
        Send-LogicCommands @('click 320 400', 'wait 700')
        try {
            [void](Wait-LogicEvent -Name 'scene' -AfterSeq $before -WaitSec 8 -Filter { param($e) [int]$e.scene -eq 4 })
            $sceneReady = $true
        } catch {
            if ($i -eq 5) { throw '等待 scene=4 超时' }
        }
    }
    if (-not $sceneReady) { throw '胜利结局屏未进入 scene=4' }
    Write-Host '[PASS] I-01 scene=4（胜利结局屏）'

    [void](Wait-LogicEvent -Name 'map_load' -AfterSeq $before -WaitSec 30 -Filter { param($e) $e.map_name -match 'n-add01' })
    Write-Host '[PASS] 胜利后自动加载 n-add01'

    # F11 从 n-add01 跳到 n-add02（城镇商店菜单）。
    $before = Get-MaxSeq
    Send-LogicCommands @('wait 3000', 'f11', 'wait 3000')
    $f11 = Wait-CommandResult -Command 'f11' -AfterSeq $before -WaitSec 20
    if ([int]$f11.ok -ne 1) { throw 'f11 命令未成功' }
    [void](Wait-LogicEvent -Name 'map_load' -AfterSeq $before -WaitSec 25 -Filter { param($e) $e.map_name -match 'n-add02' })
    $f11Input = Wait-LogicEvent -Name 'input_enqueue' -AfterSeq $before -WaitSec 20 -Filter { param($e) [int]$e.code -eq 0x145 }
    if ($f11Input.mgr -ne '0x00448900') { throw ('f11 input_enqueue 的 mgr 不是真实输入管理器: ' + $f11Input.mgr) }
    Write-Host '[PASS] I-02 f11：input_enqueue 0x145 + map_load n-add02'

    # 城镇菜单别名 smoke：只断言命令和输入事件；窗口外观见手动截图（doc 内记录）。
    $before = Get-MaxSeq
    Send-LogicCommands @('wait 1500', 'button shop_hotel', 'wait 1200', 'state')
    [void](Wait-CommandResult -Command 'state' -AfterSeq $before -WaitSec 20)
    $new = @(Get-LogicEvents | Where-Object { [int]$_.seq -gt $before })
    if (-not ($new | Where-Object { $_.event -eq 'command_result' -and $_.cmd -eq 'button' -and [int]$_.ok -eq 1 -and $_.detail -match 'name=shop_hotel' })) {
        throw 'shop_hotel 别名命令未成功'
    }
    if (-not ($new | Where-Object { $_.event -eq 'input_enqueue' -and [int]$_.x -eq 64 -and [int]$_.y -eq 40 -and $_.kind -eq 'left_click' })) {
        throw 'shop_hotel 别名未发出 (64,40) 左键 input_enqueue'
    }
    Write-Host '[PASS] 城镇菜单别名 smoke：shop_hotel (64,40)'

    Write-Host '[PASS] I-02/I-01 扩展端到端测试通过'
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
