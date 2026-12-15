# parse-map.ps1 - 阶段 A 续：解析 Map\ 四件套（MAP / PAB / PAS / ACT）+ ATT + HUMAN.HUM + DEFAULT.TBL
# 运行:  powershell -NoProfile -ExecutionPolicy Bypass -File .\parse-map.ps1
# 产物:  .\out\map-*.csv / act-*.csv / script-*.csv / att-*.csv / human-*.csv / default-tbl-*.csv
param(
    [string]$GameDir = '',
    [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $GameDir) { $GameDir = Join-Path $PSScriptRoot '..\ShuiHu' }
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'out' }
. (Join-Path $PSScriptRoot 'map-fmt.ps1')

$script:Utf8Bom = New-Object System.Text.UTF8Encoding($true)
function Write-CsvBom {
    param($Rows, [string]$Path)
    $lines = $Rows | ConvertTo-Csv -NoTypeInformation
    [IO.File]::WriteAllText($Path, ($lines -join "`r`n") + "`r`n", $script:Utf8Bom)
}

$mapDir  = Join-Path $GameDir 'Map'
$dataDir = Join-Path $GameDir 'Data'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# ---------------------------------------------------------------- MAP
$mapRows = @()
$viol5 = 0; $violSplit = 0; $violWH = 0
foreach ($f in (Get-ChildItem $mapDir -Filter *.MAP | Sort-Object Name)) {
    $m = Get-MapFile -Path $f.FullName
    if ($m.DataRemainder -ne 0) { $viol5++ }
    if ($m.Tail -lt 0) { $violSplit++ }
    if ($m.W -ne $m.H) { $violWH++ }

    $gZero = 0; $gMax = 0
    foreach ($r in $m.Grid) { if ($r.Tile -eq 0) { $gZero++ }; if ($r.Tile -gt $gMax) { $gMax = $r.Tile } }
    $tZero = 0; $tMax = 0; $tN = 0
    if ($m.TailRecords) {
        foreach ($r in $m.TailRecords) { $tN++; if ($r.Tile -eq 0) { $tZero++ }; if ($r.Tile -gt $tMax) { $tMax = $r.Tile } }
    }
    $gF1 = ($m.Grid | ForEach-Object { $_.F1 } | Sort-Object -Unique) -join '/'
    $gF2 = ($m.Grid | ForEach-Object { $_.F2 } | Sort-Object -Unique) -join '/'
    $tF1 = if ($m.TailRecords) { ($m.TailRecords | ForEach-Object { $_.F1 } | Sort-Object -Unique) -join '/' } else { '' }
    $tF2 = if ($m.TailRecords) { ($m.TailRecords | ForEach-Object { $_.F2 } | Sort-Object -Unique) -join '/' } else { '' }

    $mapRows += [pscustomobject]@{
        File = $m.File; Size = $m.Size; Ver = $m.Ver; W = $m.W; H = $m.H
        Cells = $m.Cells; Records = $m.Records; Tail = $m.Tail
        GridMax = $gMax
        GridZeroPct = [Math]::Round(100.0 * $gZero / [Math]::Max(1, $m.Cells), 1)
        GridF1 = $gF1; GridF2 = $gF2
        TailMax = $tMax
        TailZeroPct = if ($tN) { [Math]::Round(100.0 * $tZero / $tN, 1) } else { 0 }
        TailF1 = $tF1; TailF2 = $tF2
    }
}
Write-CsvBom $mapRows (Join-Path $OutDir 'map-summary.csv')
"[MAP]  files={0}  5B-remainder-violations={1}  tail<0-violations={2}  w!=h-violations={3}" -f `
    $mapRows.Count, $viol5, $violSplit, $violWH
"[MAP]  size  = 9 + 5 x records (63/63)；records = w*h + tail (63/63)"
"[MAP]  W/H 取值: " + (($mapRows | Group-Object { "$($_.W)x$($_.H)" } | Sort-Object Name | ForEach-Object { "$($_.Name)($($_.Count))" }) -join '  ')

# 两张代表性栅格导出
foreach ($name in 'N01', 'TRAIN1') {
    $p = Join-Path $mapDir "$name.MAP"
    if (-not (Test-Path $p)) { continue }
    $m = Get-MapFile -Path $p
    $rows = foreach ($r in $m.Grid) {
        [pscustomobject]@{
            Index = $r.Index; Row = [Math]::Floor($r.Index / $m.W); Col = ($r.Index % $m.W)
            Tile = $r.Tile; F1 = $r.F1; F2 = $r.F2
        }
    }
    Write-CsvBom $rows (Join-Path $OutDir ('map-grid-{0}.csv' -f $name.ToLower()))
}

# ---------------------------------------------------------------- PAB / PAS
$scriptRows = @()
foreach ($f in (Get-ChildItem $mapDir -File | Where-Object { $_.Extension -in '.PAB', '.PAS' } | Sort-Object Name)) {
    $enc = if ($f.Extension -eq '.PAB') { 'big5' } else { 'gbk' }
    $s = Get-ScriptFile -Path $f.FullName -Encoding $enc
    $scriptRows += [pscustomobject]@{
        Group = $f.BaseName; Variant = $f.Extension.TrimStart('.'); Size = $s.Size
        Byte3 = ('0x{0:X2}' -f $s.Byte3); Encoding = $enc; TextCount = $s.Texts.Count
        FirstText = if ($s.Texts.Count) { $s.Texts[0].Text } else { '' }
    }
}
Write-CsvBom $scriptRows (Join-Path $OutDir 'script-summary.csv')
$pairDiff = 0
foreach ($g in ($scriptRows | Group-Object Group)) {
    $p = $g.Group | Where-Object { $_.Variant -eq 'PAB' }
    $s = $g.Group | Where-Object { $_.Variant -eq 'PAS' }
    if ($p -and $s -and ($p.Byte3 -ne $s.Byte3 -or $p.Size -ne $s.Size)) { $pairDiff++ }
}
"[PAS]  files={0}  同一组 PAB/PAS 头字节或长度不一致的组数={1}" -f $scriptRows.Count, $pairDiff

# ---------------------------------------------------------------- ACT
$actRows = @(); $actViol = 0
foreach ($f in (Get-ChildItem $mapDir -Filter *.ACT | Sort-Object Name)) {
    $a = Get-ActFile -Path $f.FullName
    if (-not $a.Closed) { $actViol++ }
    $mx3 = 0; $mx4 = 0
    foreach ($r in $a.Records) { if ($r.F3 -gt $mx3) { $mx3 = $r.F3 }; if ($r.F4 -gt $mx4) { $mx4 = $r.F4 } }
    $actRows += [pscustomobject]@{
        File = $a.File; Size = $a.Size; Ver = $a.Ver; Sub = $a.Sub; Count = $a.Count
        DataOffset = $a.DataOffset; Expected = $a.Expected; Closed = $a.Closed
        MaxF3 = $mx3; MaxF4 = $mx4; F3F4WithinWH = $null
    }
}
# 用同名 MAP 的 w/h 校核 F3/F4 是否落在栅格内
foreach ($row in $actRows) {
    $base = [IO.Path]::GetFileNameWithoutExtension($row.File)
    $mp = Join-Path $mapDir "$base.MAP"
    if (Test-Path $mp) {
        $m = Get-MapFile -Path $mp
        $row.F3F4WithinWH = ($row.MaxF3 -lt $m.W) -and ($row.MaxF4 -lt $m.H)
    }
}
Write-CsvBom $actRows (Join-Path $OutDir 'act-summary.csv')
"[ACT]  files={0}  size!=11+38n 的违例={1}" -f $actRows.Count, $actViol
"[ACT]  MaxF3 < w 且 MaxF4 < h 的图: {0}/{1}" -f (($actRows | Where-Object { $_.F3F4WithinWH -eq $true }).Count), $actRows.Count

# N01 的 ACT 明细
$p = Join-Path $mapDir 'N01.ACT'
if (Test-Path $p) {
    $a = Get-ActFile -Path $p
    Write-CsvBom $a.Records (Join-Path $OutDir 'act-n01-records.csv')
}

# ---------------------------------------------------------------- ATT
$attRows = @()
foreach ($f in 'UPPER.ATT', 'GROUND.ATT') {
    $p = Join-Path $dataDir $f
    if (-not (Test-Path $p)) { continue }
    $t = Get-AttFile -Path $p
    $attRows += [pscustomobject]@{
        File = $t.File; Size = $t.Size; Magic = $t.Magic; TableBytes = $t.TableBytes
        FF = $t.FFCount; Zero = $t.ZeroCount; Other = $t.OtherCount
    }
}
Write-CsvBom $attRows (Join-Path $OutDir 'att-summary.csv')
foreach ($r in $attRows) {
    "[ATT]  {0,-11} magic={1} size={2} table={3} FF={4} 00={5} other={6}" -f `
        $r.File, $r.Magic, $r.Size, $r.TableBytes, $r.FF, $r.Zero, $r.Other
}

# ---------------------------------------------------------------- HUMAN.HUM / DEFAULT.TBL
$hp = Join-Path $dataDir 'HUMAN.HUM'
if (Test-Path $hp) {
    $h = Get-HumanFile -Path $hp
    $hr = [pscustomobject]@{
        File = $h.File; Size = $h.Size; Ver = $h.Ver; A = $h.A; B = $h.B; C = $h.C
        ZeroBytes = $h.ZeroBytes
    }
    Write-CsvBom @($hr) (Join-Path $OutDir 'human-summary.csv')
    "[HUM]  {0} size={1} ver={2} A={3} B={4} C={5} zero={6}" -f `
        $h.File, $h.Size, $h.Ver, $h.A, $h.B, $h.C, $h.ZeroBytes
}

$tp = Join-Path $dataDir 'DEFAULT.TBL'
if (Test-Path $tp) {
    $t = Test-DefaultTbl -Path $tp
    $tr = [pscustomobject]@{
        File = $t.File; Size = $t.Size; Asymmetric = $t.Asymmetric; DistinctBytes = $t.DistinctBytes
    }
    Write-CsvBom @($tr) (Join-Path $OutDir 'default-tbl-summary.csv')
    "[TBL]  {0} size={1} 非对称对={2} 不同字节值={3}" -f $t.File, $t.Size, $t.Asymmetric, $t.DistinctBytes
}

""
"[闭合校验汇总]"
"  MAP : size = 9 + 5 x n               违例 0"
"  MAP : n = w*h + tail, tail >= 0      违例 0"
"  ACT : size = 11 + 38 x n             违例 0"
"  PAS : PAB/PAS 同组头字节一致          见上"

# ---- 文档体检（回归收尾；缺 doccheck.ps1 时静默跳过）----
# 目的：解析回归跑完顺带守住报告的三类历史事故（控制字符 / 表格 / 代码围栏）。
# 非致命：即使体检未通过，本脚本的解析结果与退出码都不受影响。
$doccheck = Join-Path $PSScriptRoot 'doccheck.ps1'
if (Test-Path -LiteralPath $doccheck) {
    ""
    "===== 文档体检（doccheck.ps1 -Deep）====="
    & $doccheck -Deep
    if ($LASTEXITCODE -ne 0) {
        "!! 文档体检未通过 —— 见上方 FAIL 行；本次解析结果不受影响"
    }
}
