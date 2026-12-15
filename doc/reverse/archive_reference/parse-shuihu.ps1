# parse-shuihu.ps1 — 阶段 A 驱动：解析 Data\ 下的 GOODS / GRP / LIB / PIC，导出 CSV 并做闭合校验
# 运行:  powershell -NoProfile -ExecutionPolicy Bypass -File .\parse-shuihu.ps1
param(
    [string]$GameDir = '',
    [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $GameDir) { $GameDir = Join-Path $PSScriptRoot '..\ShuiHu' }
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'out' }
. (Join-Path $PSScriptRoot 'shuihu-fmt.ps1')

$script:Utf8Bom = New-Object System.Text.UTF8Encoding($true)
function Write-CsvBom {
    param($Rows, [string]$Path)
    $lines = $Rows | ConvertTo-Csv -NoTypeInformation
    [IO.File]::WriteAllText($Path, ($lines -join "`r`n") + "`r`n", $script:Utf8Bom)
}

$data = Join-Path $GameDir 'Data'
if (-not (Test-Path $data)) { throw "找不到数据目录: $data" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# ---------------------------------------------------------------- GOODS
$variants = @(
    @{ f = 'GOODS.DAT'; enc = 'gbk' },
    @{ f = 'GOODS.DAB'; enc = 'big5' },
    @{ f = 'GOODS.BIG'; enc = 'gbk' }
)
foreach ($v in $variants) {
    $p = Join-Path $data $v.f
    if (-not (Test-Path $p)) { continue }
    $recs = Get-GoodsRecords -Path $p -Encoding $v.enc
    $csv = Join-Path $OutDir ('goods-{0}.csv' -f $v.f.Replace('GOODS.', '').ToLower())
    Write-CsvBom $recs $csv
    "[GOODS] {0,-10} enc={1,-4} records={2,3} -> {3}" -f $v.f, $v.enc, $recs.Count, (Split-Path -Leaf $csv)
}

# ---------------------------------------------------------------- GRP
foreach ($f in 'UPPER.GRP', 'GROUND.GRP', 'GRID.GRP') {
    $p = Join-Path $data $f
    if (-not (Test-Path $p)) { continue }
    $grp = Get-GrpEntries -Path $p
    Write-CsvBom $grp.Entries (Join-Path $OutDir ('grp-{0}.csv' -f $f.Split('.')[0].ToLower()))

    $prevEnd = -1; $gaps = 0
    foreach ($e in $grp.Entries) {
        if ($prevEnd -ge 0 -and $e.Off -ne $prevEnd) { $gaps++ }
        $prevEnd = $e.Off + $e.Len
    }
    "[GRP] {0,-11} name='{1}' entries={2,5} table=0x{3:X} gaps={4} lastEnd==table:{5}" -f `
        $f, $grp.Name, $grp.Entries.Count, $grp.TableOffset, $gaps, ($prevEnd -eq $grp.TableOffset)
}

# ---------------------------------------------------------------- LIB / PIC
foreach ($f in 'MAN.LIB', 'EFFECT.LIB', 'PANEL.LIB', 'HEAD.LIB', 'OBJECT.LIB') {
    $p = Join-Path $data $f
    if (-not (Test-Path $p)) { continue }
    $c = Get-IndexedContainer -Path $p
    $base = $f.Split('.')[0].ToLower()
    Write-CsvBom $c.Entries (Join-Path $OutDir ('{0}-entries.csv' -f $base))
    if ($c.Ranges) { Write-CsvBom $c.Ranges (Join-Path $OutDir ('{0}-ranges.csv' -f $base)) }

    $prevEnd = -1; $gaps = 0
    foreach ($e in $c.Entries) {
        if ($prevEnd -ge 0 -and $e.Off -ne $prevEnd) { $gaps++ }
        $prevEnd = $e.Off + $e.Len
    }
    $rc = if ($c.Ranges) { $c.Ranges.Count } else { 0 }
    "[{0}] {1,-11} entries={2,6} table=0x{3:X} dataStart=0x{4:X} gaps={5} lastEnd=0x{6:X} ranges={7}" -f `
        $c.Magic, $f, $c.Entries.Count, $c.TableOffset, $c.DataStart, $gaps, $prevEnd, $rc
}

""
"[头部一览]"
Get-ChildItem $data -File |
    Where-Object { $_.Extension -in '.LIB', '.GRP', '.PIC' } |
    ForEach-Object { Get-PilHeader $_.FullName } |
    Sort-Object -Property Size -Descending |
    Format-Table File, Size, Magic, Ver, Count, A, AvgPer -AutoSize |
    Out-String -Width 120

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
