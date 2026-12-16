<#
  logic-levelpack.ps1 - I-03 level-pack manifest -> game level files + logic mappings

  支持的最小自定义关卡包格式（JSON）：
    {
      "name": "demo-pack",
      "level_max": 76,
      "levels": [
        { "slot": 2, "name": "insert1", "from": "ACT5-1A", "a": 0, "b": 17, "c": 0 }
      ],
      "flow": [
        { "from": 0, "to": 2 }, { "from": 2, "to": 1 }
      ],
      "branches": [
        { "from": 1, "original": 15, "to": 4 }
      ]
    }

  levels[]：把已有 MAP/ACT/PAB 复制成新关卡，并按需改写 PAB 头 A/B/C；
            可用 map/act/pab 三个字段分别指定模板，否则用 from。
  flow[]：写入 bin\logic-flow.txt（正常下一关）；可选 condition（key=value）。
  branches[]：写入 bin\logic-flow-branch.txt（原版分支目标改写）；可选 assign（key=value）。

  只复制/改写关卡数据与映射文件，不改 shim.ini；输出末尾会给出应设置的
  shim.ini 键。目标文件已存在时必须加 -Force（会先写 .bak 备份）。
  -DryRun 只校验并列出计划，不写文件。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Manifest,
    [string]$GameDir = '',
    [string]$BinDir = '',
    [switch]$Force,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = if ((Split-Path $scriptDir -Leaf) -ieq 'tools') { Split-Path -Parent $scriptDir } else { $scriptDir }
if (-not $GameDir) { $GameDir = Join-Path $root 'out\game' }
if (-not $BinDir) { $BinDir = Join-Path $root 'bin' }

function Get-PropValue {
    param($Obj, [string]$Name)
    if ($null -eq $Obj) { return $null }
    foreach ($p in $Obj.PSObject.Properties) {
        if ($p.Name -ieq $Name) { return $p.Value }
    }
    return $null
}

function Has-Prop {
    param($Obj, [string]$Name)
    if ($null -eq $Obj) { return $false }
    foreach ($p in $Obj.PSObject.Properties) {
        if ($p.Name -ieq $Name) { return $true }
    }
    return $false
}

function Get-IntProp {
    param($Obj, [string]$Name, [string]$Context)
    $v = Get-PropValue $Obj $Name
    if ($null -eq $v) { throw ("$Context 缺少 $Name") }
    $n = 0
    if (-not [int]::TryParse([string]$v, [ref]$n)) { throw ("$Context.$Name 不是整数: $v") }
    return $n
}

function Get-OptionalIntProp {
    param($Obj, [string]$Name, [string]$Context)
    if (-not (Has-Prop $Obj $Name)) { return $null }
    return Get-IntProp $Obj $Name $Context
}

function Test-BaseName {
    param([string]$Name)
    if ([string]::IsNullOrWhiteSpace($Name)) { return $false }
    return ($Name -cmatch '^[A-Za-z0-9_-]+$')
}

function Test-KvToken {
    param([string]$Token)
    if ([string]::IsNullOrWhiteSpace($Token)) { return $false }
    if ($Token -match '[\s#;]') { return $false }
    $eq = $Token.IndexOf('=')
    if ($eq -le 0 -or $eq -ge ($Token.Length - 1)) { return $false }
    $key = $Token.Substring(0, $eq)
    return ($key -cmatch '^[A-Za-z0-9_.-]+$')
}

function Set-U16 {
    param([byte[]]$Bytes, [int]$Offset, [int]$Value)
    $Bytes[$Offset] = [byte]($Value -band 0xFF)
    $Bytes[$Offset + 1] = [byte](($Value -shr 8) -band 0xFF)
}

function Get-Sha256Hex {
    param([byte[]]$Bytes)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return ([BitConverter]::ToString($sha.ComputeHash($Bytes)) -replace '-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

try {
    if (-not (Test-Path -LiteralPath $Manifest -PathType Leaf)) { throw ("找不到 manifest: $Manifest") }
    $manifestPath = (Resolve-Path -LiteralPath $Manifest).Path
    $GameDir = [IO.Path]::GetFullPath($GameDir)
    $BinDir = [IO.Path]::GetFullPath($BinDir)
    $mapDir = Join-Path $GameDir 'Map'
    if (-not (Test-Path -LiteralPath $mapDir -PathType Container)) { throw ("找不到游戏 Map 目录: $mapDir") }
    if (-not (Test-Path -LiteralPath $BinDir -PathType Container)) { throw ("找不到 bin 目录: $BinDir") }

    $json = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -eq $json) { throw 'manifest 为空' }
    $packName = [string](Get-PropValue $json 'name')
    if ([string]::IsNullOrWhiteSpace($packName)) {
        $packName = [IO.Path]::GetFileNameWithoutExtension($manifestPath)
    }
    $packNameSafe = ($packName -replace '[\r\n]', ' ')

    $hasLevels = Has-Prop $json 'levels'
    $hasFlow = Has-Prop $json 'flow'
    $hasBranches = Has-Prop $json 'branches'
    if (-not $hasLevels -and -not $hasFlow -and -not $hasBranches) {
        throw 'manifest 至少需要 levels / flow / branches 之一'
    }

    $levelsData = New-Object System.Collections.Generic.List[object]
    $seenSlots = @{}
    $seenNames = @{}
    if ($hasLevels) {
        foreach ($entry in @(Get-PropValue $json 'levels')) {
            if ($null -eq $entry) { throw 'levels[] 有空元素' }
            $slot = Get-IntProp $entry 'slot' 'levels[]'
            $name = [string](Get-PropValue $entry 'name')
            $from = [string](Get-PropValue $entry 'from')
            $mapTmpl = [string](Get-PropValue $entry 'map')
            $actTmpl = [string](Get-PropValue $entry 'act')
            $pabTmpl = [string](Get-PropValue $entry 'pab')
            if (-not $mapTmpl) { $mapTmpl = $from }
            if (-not $actTmpl) { $actTmpl = $from }
            if (-not $pabTmpl) { $pabTmpl = $from }
            if (-not (Test-BaseName $name)) { throw ("levels[] 非法 name（仅允许字母数字下划线连字符）: $name") }
            if (-not (Test-BaseName $mapTmpl)) { throw ("levels[] 非法地图模板: $mapTmpl") }
            if (-not (Test-BaseName $actTmpl)) { throw ("levels[] 非法 ACT 模板: $actTmpl") }
            if (-not (Test-BaseName $pabTmpl)) { throw ("levels[] 非法 PAB 模板: $pabTmpl") }
            if ($seenSlots.ContainsKey($slot)) { throw ("levels[] slot 重复: $slot") }
            $nameKey = $name.ToLowerInvariant()
            if ($seenNames.ContainsKey($nameKey)) { throw ("levels[] name 重复: $name") }
            $seenSlots[$slot] = $true
            $seenNames[$nameKey] = $true
            $a = Get-OptionalIntProp $entry 'a' 'levels[]'
            $b = Get-OptionalIntProp $entry 'b' 'levels[]'
            $c = Get-OptionalIntProp $entry 'c' 'levels[]'
            foreach ($pair in @(@('a', $a), @('b', $b), @('c', $c))) {
                if ($null -ne $pair[1] -and ($pair[1] -lt 0 -or $pair[1] -gt 65535)) {
                    throw ("levels[].$($pair[0]) 超出 0..65535: $($pair[1])")
                }
            }
            $levelsData.Add([pscustomobject]@{
                Slot = $slot; Name = $name
                MapTemplate = $mapTmpl; ActTemplate = $actTmpl; PabTemplate = $pabTmpl
                A = $a; B = $b; C = $c
            })
        }
    }

    $flowData = New-Object System.Collections.Generic.List[object]
    if ($hasFlow) {
        foreach ($entry in @(Get-PropValue $json 'flow')) {
            if ($null -eq $entry) { throw 'flow[] 有空元素' }
            $from = Get-IntProp $entry 'from' 'flow[]'
            $to = Get-IntProp $entry 'to' 'flow[]'
            $condition = ''
            if (Has-Prop $entry 'condition') {
                $condition = [string](Get-PropValue $entry 'condition')
                if (-not (Test-KvToken $condition)) { throw ("flow[].condition 格式应为 key=value（无空白）: $condition") }
            }
            $flowData.Add([pscustomobject]@{ From = $from; To = $to; Condition = $condition })
        }
    }

    $branchData = New-Object System.Collections.Generic.List[object]
    $seenBranchKey = @{}
    if ($hasBranches) {
        foreach ($entry in @(Get-PropValue $json 'branches')) {
            if ($null -eq $entry) { throw 'branches[] 有空元素' }
            $from = Get-IntProp $entry 'from' 'branches[]'
            $original = Get-IntProp $entry 'original' 'branches[]'
            $to = Get-IntProp $entry 'to' 'branches[]'
            $key = "$from/$original"
            if ($seenBranchKey.ContainsKey($key)) { throw ("branches[] 重复的 (from,original): $from/$original") }
            $seenBranchKey[$key] = $true
            $assign = ''
            if (Has-Prop $entry 'assign') {
                $assign = [string](Get-PropValue $entry 'assign')
                if (-not (Test-KvToken $assign)) { throw ("branches[].assign 格式应为 key=value（无空白）: $assign") }
            }
            $branchData.Add([pscustomobject]@{ From = $from; Original = $original; To = $to; Assign = $assign })
        }
    }

    $refs = New-Object System.Collections.Generic.List[int]
    foreach ($l in $levelsData) { $refs.Add([int]$l.Slot) }
    foreach ($f in $flowData) { $refs.Add([int]$f.From); $refs.Add([int]$f.To) }
    foreach ($b in $branchData) { $refs.Add([int]$b.From); $refs.Add([int]$b.Original); $refs.Add([int]$b.To) }
    $maxRef = -1
    if ($refs.Count -gt 0) { $maxRef = ($refs | Measure-Object -Maximum).Maximum }

    if (Has-Prop $json 'level_max') {
        $levelMax = Get-IntProp $json 'level_max' 'manifest'
        if ($levelMax -lt 76 -or $levelMax -gt 127) {
            throw ("level_max 只允许 76..127: $levelMax")
        }
        if ($maxRef -ge $levelMax) {
            throw ("level_max=$levelMax 不足以覆盖引用到的槽 $maxRef")
        }
    } else {
        $levelMax = [Math]::Max(76, $maxRef + 1)
        if ($levelMax -gt 127) { throw ("引用槽 $maxRef 超过 127 槽上限") }
    }

    foreach ($r in $refs) {
        if ($r -lt 0 -or $r -ge $levelMax) { throw ("槽引用超出 0..($levelMax-1): $r") }
    }

    $ops = New-Object System.Collections.Generic.List[object]
    $sourcePaths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $targetPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

    foreach ($l in ($levelsData | Sort-Object Slot)) {
        $mapSrc = Join-Path $mapDir ($l.MapTemplate + '.MAP')
        $actSrc = Join-Path $mapDir ($l.ActTemplate + '.ACT')
        $pabSrc = Join-Path $mapDir ($l.PabTemplate + '.PAB')
        foreach ($src in @($mapSrc, $actSrc, $pabSrc)) {
            if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw ("模板文件不存在: $src") }
            [void]$sourcePaths.Add([IO.Path]::GetFullPath($src))
        }
        $mapDst = Join-Path $mapDir ($l.Name + '.MAP')
        $actDst = Join-Path $mapDir ($l.Name + '.ACT')
        $pabDst = Join-Path $mapDir ($l.Name + '.PAB')

        $mapBytes = [IO.File]::ReadAllBytes($mapSrc)
        $actBytes = [IO.File]::ReadAllBytes($actSrc)
        $pabBytes = [IO.File]::ReadAllBytes($pabSrc)
        if ($pabBytes.Length -lt 15) { throw ("PAB 头不足 15 字节: $pabSrc") }
        if ([Text.Encoding]::ASCII.GetString($pabBytes, 0, 3) -ne 'PAS') { throw ("PAB 魔数不是 PAS: $pabSrc") }
        $dataLen = [BitConverter]::ToUInt32($pabBytes, 3)
        if ($dataLen -ne ($pabBytes.Length - 15)) { throw ("PAB 数据区长度不符: $pabSrc") }
        $a = [BitConverter]::ToUInt16($pabBytes, 9)
        $b = [BitConverter]::ToUInt16($pabBytes, 11)
        $c = [BitConverter]::ToUInt16($pabBytes, 13)
        if ($null -ne $l.A) { $a = [uint16]$l.A }
        if ($null -ne $l.B) { $b = [uint16]$l.B }
        if ($null -ne $l.C) { $c = [uint16]$l.C }
        if ($null -ne $l.A) { Set-U16 $pabBytes 9 $a }
        if ($null -ne $l.B) { Set-U16 $pabBytes 11 $b }
        if ($null -ne $l.C) { Set-U16 $pabBytes 13 $c }

        $ops.Add([pscustomobject]@{ Target = $mapDst; Bytes = $mapBytes; Label = ("slot $($l.Slot) map\$($l.Name).MAP") })
        $ops.Add([pscustomobject]@{ Target = $actDst; Bytes = $actBytes; Label = ("slot $($l.Slot) map\$($l.Name).ACT") })
        $ops.Add([pscustomobject]@{ Target = $pabDst; Bytes = $pabBytes; Label = ("slot $($l.Slot) map\$($l.Name).PAB A=$a B=$b C=$c") })
    }

    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    if ($hasLevels) {
        $lines = New-Object System.Collections.Generic.List[string]
        $lines.Add("# I-03 level table from levelpack: $packNameSafe")
        $lines.Add('# slot table_name')
        foreach ($l in ($levelsData | Sort-Object Slot)) {
            $lines.Add(("{0} map\{1}" -f $l.Slot, $l.Name))
        }
        $bytes = $utf8NoBom.GetBytes(($lines -join "`r`n") + "`r`n")
        $ops.Add([pscustomobject]@{ Target = (Join-Path $BinDir 'logic-levels.txt'); Bytes = $bytes; Label = 'bin\logic-levels.txt' })
    }
    if ($hasFlow) {
        $lines = New-Object System.Collections.Generic.List[string]
        $lines.Add("# I-03 flow from levelpack: $packNameSafe")
        $lines.Add('# from to [condition]')
        foreach ($f in $flowData) {
            if ($f.Condition) {
                $lines.Add(("{0} {1} {2}" -f $f.From, $f.To, $f.Condition))
            } else {
                $lines.Add(("{0} {1}" -f $f.From, $f.To))
            }
        }
        $bytes = $utf8NoBom.GetBytes(($lines -join "`r`n") + "`r`n")
        $ops.Add([pscustomobject]@{ Target = (Join-Path $BinDir 'logic-flow.txt'); Bytes = $bytes; Label = 'bin\logic-flow.txt' })
    }
    if ($hasBranches) {
        $lines = New-Object System.Collections.Generic.List[string]
        $lines.Add("# I-03 branch map from levelpack: $packNameSafe")
        $lines.Add('# source original_target next_target [assign]')
        foreach ($b in ($branchData | Sort-Object From, Original)) {
            if ($b.Assign) {
                $lines.Add(("{0} {1} {2} {3}" -f $b.From, $b.Original, $b.To, $b.Assign))
            } else {
                $lines.Add(("{0} {1} {2}" -f $b.From, $b.Original, $b.To))
            }
        }
        $bytes = $utf8NoBom.GetBytes(($lines -join "`r`n") + "`r`n")
        $ops.Add([pscustomobject]@{ Target = (Join-Path $BinDir 'logic-flow-branch.txt'); Bytes = $bytes; Label = 'bin\logic-flow-branch.txt' })
    }

    $conflicts = New-Object System.Collections.Generic.List[string]
    foreach ($op in $ops) {
        $full = [IO.Path]::GetFullPath($op.Target)
        if (-not $targetPaths.Add($full)) { throw ("输出路径重复: $full") }
        if ($sourcePaths.Contains($full)) { throw ("输出会覆盖本包使用的模板文件: $full") }
        if (Test-Path -LiteralPath $full) { $conflicts.Add($full) }
    }
    if ($conflicts.Count -gt 0 -and -not $Force -and -not $DryRun) {
        throw ("以下目标已存在（加 -Force 覆盖并生成 .bak 备份）:`n" + ($conflicts -join "`n"))
    }

    Write-Host ("[INFO] levelpack='" + $packName + "' level_max=" + $levelMax + " levels=" + $levelsData.Count + " flow=" + $flowData.Count + " branches=" + $branchData.Count)
    foreach ($l in ($levelsData | Sort-Object Slot)) {
        Write-Host ("  slot {0} -> map\{1}  (A={2} B={3} C={4})" -f $l.Slot, $l.Name,
            ($(if ($null -ne $l.A) { $l.A } else { 'copy' })),
            ($(if ($null -ne $l.B) { $l.B } else { 'copy' })),
            ($(if ($null -ne $l.C) { $l.C } else { 'copy' })))
    }
    if ($conflicts.Count -gt 0) {
        foreach ($c in $conflicts) { Write-Host ("  [OVERWRITE] " + $c) }
    }

    if ($DryRun) {
        Write-Host ("[DRY-RUN] 计划写入 " + $ops.Count + " 个文件（未写入）")
    } else {
        foreach ($op in $ops) {
            if (Test-Path -LiteralPath $op.Target) {
                [IO.File]::Copy($op.Target, ($op.Target + '.bak'), $true)
            }
        }
        foreach ($op in $ops) {
            [IO.File]::WriteAllBytes($op.Target, $op.Bytes)
        }
        foreach ($op in $ops) {
            $after = [IO.File]::ReadAllBytes($op.Target)
            if ($after.Length -ne $op.Bytes.Length -or
                (Get-Sha256Hex $after) -ne (Get-Sha256Hex $op.Bytes)) {
                throw ("写入校验失败: " + $op.Target)
            }
        }
        Write-Host ("[PASS] 写入 " + $ops.Count + " 个文件，并逐字节校验通过")
    }

    $hint = @('logic=1')
    if ($hasLevels -or $levelMax -gt 76) { $hint += 'logic_levels=1' }
    if ($hasFlow -or $hasBranches) { $hint += 'logic_flow=1' }
    if ($levelMax -gt 76) { $hint += ('logic_level_max=' + $levelMax) }
    Write-Host ("[HINT] bin\shim.ini: " + ($hint -join ' ') + '；改文件后需重启游戏')
} catch {
    Write-Host ('[FAIL] ' + $_.Exception.Message)
    exit 1
}
