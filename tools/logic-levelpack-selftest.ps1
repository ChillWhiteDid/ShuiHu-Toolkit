<#
  logic-levelpack-selftest.ps1 - 离线回归 tools\logic-levelpack.ps1

  在 out\tmp 下建立临时游戏目录，读取 out\game\Map\ACT5-1A.* 作为模板，
  验证：关卡文件复制、PAB 头 A/B/C 改写、映射文件生成、-DryRun、
  覆盖冲突拒绝、-Force/.bak、level_max 77 以上提示与错误槽位拒绝。
  结束清理临时目录；不修改 out\game 与 bin。
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = if ((Split-Path $scriptDir -Leaf) -ieq 'tools') { Split-Path -Parent $scriptDir } else { $scriptDir }
$tool = Join-Path $scriptDir 'logic-levelpack.ps1'
$srcMap = Join-Path $root 'out\game\Map'
$tmp = Join-Path $root ('out\tmp\levelpack-selftest-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$failed = $false

function Assert {
    param($Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Invoke-Pack {
    param([string]$Manifest, [string]$GameDir, [string]$BinDir, [string[]]$Extra = @())
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $tool,
        '-Manifest', $Manifest, '-GameDir', $GameDir, '-BinDir', $BinDir) + $Extra
    $out = & powershell @arguments 2>&1
    $code = $LASTEXITCODE
    $text = (($out | ForEach-Object { [string]$_ }) -join "`n")
    return [pscustomobject]@{ Code = $code; Output = $text }
}

function Assert-BytesEqual {
    param([string]$Left, [string]$Right, [string]$What)
    $a = [IO.File]::ReadAllBytes($Left)
    $b = [IO.File]::ReadAllBytes($Right)
    Assert ($a.Length -eq $b.Length) ("$What 长度不同: $($a.Length) != $($b.Length)")
    for ($i = 0; $i -lt $a.Length; $i++) {
        if ($a[$i] -ne $b[$i]) { throw ("$What 第 $i 字节不同") }
    }
}

function Copy-Template {
    param([string]$DestMap)
    foreach ($ext in @('MAP', 'ACT', 'PAB')) {
        Copy-Item -LiteralPath (Join-Path $srcMap ('ACT5-1A.' + $ext)) -Destination (Join-Path $DestMap ('ACT5-1A.' + $ext))
    }
}

try {
    if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) { throw ("找不到工具: $tool") }
    foreach ($ext in @('MAP', 'ACT', 'PAB')) {
        if (-not (Test-Path -LiteralPath (Join-Path $srcMap ('ACT5-1A.' + $ext)) -PathType Leaf)) {
            throw ("模板缺失: " + (Join-Path $srcMap ('ACT5-1A.' + $ext)))
        }
    }
    New-Item -ItemType Directory -Path (Join-Path $tmp 'one\game\Map') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $tmp 'one\bin') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $tmp 'two\game\Map') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $tmp 'two\bin') -Force | Out-Null
    Copy-Template (Join-Path $tmp 'one\game\Map')
    Copy-Template (Join-Path $tmp 'two\game\Map')

    $m1 = [ordered]@{
        name = 'lp-selftest-1'
        level_max = 76
        levels = @([ordered]@{ slot = 2; name = 'insert1'; from = 'ACT5-1A' })
        flow = @(
            [ordered]@{ from = 0; to = 2 },
            [ordered]@{ from = 0; to = 4; condition = 'trigger=f11' },
            [ordered]@{ from = 2; to = 1; condition = 'route=west' }
        )
        branches = @([ordered]@{ from = 1; original = 15; to = 4; assign = 'branch_used=1' })
    }
    $man1 = Join-Path $tmp 'one\manifest.json'
    [IO.File]::WriteAllText($man1, ($m1 | ConvertTo-Json -Depth 8), $utf8NoBom)

    $r = Invoke-Pack $man1 (Join-Path $tmp 'one\game') (Join-Path $tmp 'one\bin')
    Assert ($r.Code -eq 0) ("第一次转换失败: " + $r.Output)
    foreach ($ext in @('MAP', 'ACT', 'PAB')) {
        Assert-BytesEqual (Join-Path $srcMap ('ACT5-1A.' + $ext)) (Join-Path $tmp ('one\game\Map\insert1.' + $ext)) ("复制差异 .$ext")
    }
    $levels = [IO.File]::ReadAllText((Join-Path $tmp 'one\bin\logic-levels.txt'))
    $flow = [IO.File]::ReadAllText((Join-Path $tmp 'one\bin\logic-flow.txt'))
    $br = [IO.File]::ReadAllText((Join-Path $tmp 'one\bin\logic-flow-branch.txt'))
    Assert ($levels -match '2 map\\insert1') 'logic-levels.txt 缺少槽 2 映射'
    Assert ($flow -match '0 2' -and $flow -match '0 4 trigger=f11' -and $flow -match '2 1 route=west') 'logic-flow.txt 缺少流程边/条件'
    Assert ($flow.IndexOf('0 2') -lt $flow.IndexOf('0 4 trigger=f11')) 'flow 规则没有保持 manifest 顺序'
    Assert ($br -match '1 15 4 branch_used=1') 'logic-flow-branch.txt 缺少分支边/赋值'
    Write-Host '[PASS] 关卡文件复制与三类映射文件生成'

    $r = Invoke-Pack $man1 (Join-Path $tmp 'one\game') (Join-Path $tmp 'one\bin')
    Assert ($r.Code -ne 0) '已有目标但未加 -Force 时应拒绝覆盖'
    Assert ($r.Output -match '已存在') '覆盖冲突消息缺失'
    $r = Invoke-Pack $man1 (Join-Path $tmp 'one\game') (Join-Path $tmp 'one\bin') -Extra @('-Force')
    Assert ($r.Code -eq 0) ("-Force 重跑失败: " + $r.Output)
    foreach ($rel in @('insert1.MAP.bak', 'insert1.ACT.bak', 'insert1.PAB.bak')) {
        Assert (Test-Path -LiteralPath (Join-Path $tmp ('one\game\Map\' + $rel))) ("缺少备份: $rel")
    }
    foreach ($rel in @('logic-levels.txt.bak', 'logic-flow.txt.bak', 'logic-flow-branch.txt.bak')) {
        Assert (Test-Path -LiteralPath (Join-Path $tmp ('one\bin\' + $rel))) ("缺少备份: $rel")
    }
    Write-Host '[PASS] 覆盖冲突拒绝与 -Force/.bak'

    $m2 = [ordered]@{
        name = 'lp-selftest-2'
        level_max = 127
        levels = @([ordered]@{ slot = 76; name = 'insert76'; from = 'ACT5-1A'; a = 2; b = 42; c = 7 })
    }
    $man2 = Join-Path $tmp 'two\manifest.json'
    [IO.File]::WriteAllText($man2, ($m2 | ConvertTo-Json -Depth 8), $utf8NoBom)

    $r = Invoke-Pack $man2 (Join-Path $tmp 'two\game') (Join-Path $tmp 'two\bin') -Extra @('-DryRun')
    Assert ($r.Code -eq 0) ("-DryRun 失败: " + $r.Output)
    Assert ($r.Output -match 'DRY-RUN') '-DryRun 未输出计划'
    Assert (-not (Test-Path -LiteralPath (Join-Path $tmp 'two\game\Map\insert76.PAB'))) '-DryRun 写出了 PAB'
    Assert (-not (Test-Path -LiteralPath (Join-Path $tmp 'two\bin\logic-levels.txt'))) '-DryRun 写出了映射文件'
    Write-Host '[PASS] -DryRun 不写文件'

    $r = Invoke-Pack $man2 (Join-Path $tmp 'two\game') (Join-Path $tmp 'two\bin')
    Assert ($r.Code -eq 0) ("槽 76 转换失败: " + $r.Output)
    $pabSrc = [IO.File]::ReadAllBytes((Join-Path $srcMap 'ACT5-1A.PAB'))
    $pabOut = [IO.File]::ReadAllBytes((Join-Path $tmp 'two\game\Map\insert76.PAB'))
    Assert ([BitConverter]::ToUInt16($pabOut, 9) -eq 2) 'PAB A 未改写为 2'
    Assert ([BitConverter]::ToUInt16($pabOut, 11) -eq 42) 'PAB B 未改写为 42'
    Assert ([BitConverter]::ToUInt16($pabOut, 13) -eq 7) 'PAB C 未改写为 7'
    for ($i = 15; $i -lt $pabSrc.Length; $i++) {
        if ($pabSrc[$i] -ne $pabOut[$i]) { throw ("PAB 正文第 $i 字节被改动") }
    }
    Assert ($r.Output -match 'logic_level_max=127') 'level_max=127 提示缺失'
    Assert ([IO.File]::ReadAllText((Join-Path $tmp 'two\bin\logic-levels.txt')) -match '76 map\\insert76') '槽 76 映射缺失'
    Assert (-not (Test-Path -LiteralPath (Join-Path $tmp 'two\bin\logic-flow.txt'))) '未声明 flow 却生成了 logic-flow.txt'
    Write-Host '[PASS] PAB 头改写、扩表提示与空节不生成'

    $bad = [ordered]@{
        name = 'lp-selftest-bad'
        level_max = 76
        levels = @([ordered]@{ slot = 76; name = 'insertbad'; from = 'ACT5-1A' })
    }
    $manBad = Join-Path $tmp 'two\bad.json'
    [IO.File]::WriteAllText($manBad, ($bad | ConvertTo-Json -Depth 8), $utf8NoBom)
    $r = Invoke-Pack $manBad (Join-Path $tmp 'two\game') (Join-Path $tmp 'two\bin')
    Assert ($r.Code -ne 0) 'level_max=76 引用槽 76 应失败'
    Assert ($r.Output -match '不足以覆盖') '槽位超限消息缺失'
    Write-Host '[PASS] 槽位越界拒绝'
    Write-Host '[PASS] logic-levelpack selftest'
} catch {
    $failed = $true
    Write-Host ('[FAIL] ' + $_.Exception.Message)
} finally {
    if (Test-Path -LiteralPath $tmp) {
        $full = [IO.Path]::GetFullPath($tmp)
        $prefix = [IO.Path]::GetFullPath((Join-Path $root 'out\tmp\levelpack-selftest-'))
        if ($full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            Write-Host ('[INFO] 清理临时目录: ' + $full)
            Remove-Item -LiteralPath $full -Recurse -Force
        } else {
            Write-Host ('[WARN] 非预期临时路径，跳过清理: ' + $full)
        }
    }
}
if ($failed) { exit 1 }
