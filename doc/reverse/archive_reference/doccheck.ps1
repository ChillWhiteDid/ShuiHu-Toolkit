# doccheck.ps1 — 长文档结构体检（控制字符 / 表格行 / 代码围栏 / 版本行）
#
# 用途：每次改写报告后跑一遍，防止三类历史事故复发：
#   1) 转义序列（\0 \r \t）被解释成控制字符，静默吃掉字符或破坏表格；
#   2) 表格行缺尾管道，整表渲染断裂；
#   3) 代码围栏（```）不成对，后续大段文字被当成代码块（v3.21 前的真实缺陷）。
#
# 只用 .NET API，不依赖外部命令；PS 5.1 / PS 7 均可运行。
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\doccheck.ps1
#   .\doccheck.ps1 -Path .\报告审读清单.md
#   .\doccheck.ps1 -All            # 检查本目录下所有 .md
#   .\doccheck.ps1 -Deep           # 额外校验每张表各行的单元格数是否与表头一致
#
# 退出码：0 = 全部通过；1 = 有违规项。

[CmdletBinding()]
param(
    [string]$Path = '',
    [switch]$All,
    [switch]$Deep,
    [int]$MaxShow = 6
)

$ErrorActionPreference = 'Stop'

# PS 5.1 在 param 默认值阶段取不到 $PSScriptRoot，这里补解析
$Root = $PSScriptRoot
if ([string]::IsNullOrEmpty($Root)) { $Root = (Get-Location).Path }
if ([string]::IsNullOrEmpty($Path)) { $Path = Join-Path $Root 'ShuiHu-分析报告.md' }

$failed = 0

function Show-Lines {
    param($Label, $Numbers, $Total)
    $shown = @($Numbers | Sort-Object -Unique | Select-Object -First $MaxShow)
    $suffix = if ($Total -gt $MaxShow) { " ... (+$($Total - $MaxShow) more)" } else { '' }
    Write-Host ("         {0}: L{1}{2}" -f $Label, ($shown -join ', L'), $suffix)
}

function Test-Doc {
    param([string]$File)

    if (-not (Test-Path -LiteralPath $File)) {
        Write-Host "== doccheck: MISSING $File =="
        $script:failed++
        return
    }

    $name = Split-Path -Leaf $File
    $bytes = [System.IO.File]::ReadAllBytes($File)
    $lines = [System.IO.File]::ReadAllLines($File)
    $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)

    Write-Host ("== doccheck: {0} ==" -f $name)
    Write-Host ("         size={0:N0} B, lines={1:N0}, BOM={2}" -f $bytes.Length, $lines.Count, $(if ($hasBom) { 'yes' } else { 'no' }))

    # ---- 1) 控制字符（0x00-0x1F 除 0x0A；0x09 TAB 单独报）----
    $badBytes = @()
    $tabBytes = 0
    $lineOfByte = 1
    $ctrlLines = @()
    $tabLines = @()
    for ($i = 0; $i -lt $bytes.Length; $i++) {
        $b = $bytes[$i]
        if ($b -eq 0x0A) { $lineOfByte++; continue }
        if ($b -eq 0x09) {
            $tabBytes++
            if ($tabLines.Count -lt 200) { $tabLines += $lineOfByte }
            continue
        }
        if ($b -lt 0x20) {
            $badBytes += $b
            if ($ctrlLines.Count -lt 200) { $ctrlLines += $lineOfByte }
        }
    }
    if ($badBytes.Count -eq 0) {
        Write-Host "[PASS] control chars: 0"
    } else {
        Write-Host ("[FAIL] control chars: {0} (e.g. 0x{1:X2})" -f $badBytes.Count, $badBytes[0])
        Show-Lines 'lines' $ctrlLines $ctrlLines.Count
        $script:failed++
    }
    if ($tabBytes -gt 0) {
        Write-Host ("[WARN] TAB found: {0} byte(s) — 项目约定正文不用 TAB（历史 \t 事故）" -f $tabBytes)
        Show-Lines 'lines' $tabLines $tabLines.Count
    }

    # ---- 2) 代码围栏配对 ----
    $fenceCount = 0
    $open = $false
    $openAt = 0
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i].TrimStart().StartsWith('```')) {
            $fenceCount++
            if (-not $open) { $open = $true; $openAt = $i + 1 } else { $open = $false }
        }
    }
    if ($fenceCount % 2 -eq 0 -and -not $open) {
        Write-Host ("[PASS] code fences: {0} (paired)" -f $fenceCount)
    } else {
        Write-Host ("[FAIL] code fences: {0} (unpaired; opened at L{1})" -f $fenceCount, $openAt)
        $script:failed++
    }

    # ---- 3) 表格行（跳过代码围栏内的内容）----
    $inFence = $false
    $brokenRows = @()
    $tableBlocks = 0
    $prevWasRow = $false
    $cellMismatch = @()
    $headerCells = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $raw = $lines[$i]
        if ($raw.TrimStart().StartsWith('```')) { $inFence = -not $inFence; $prevWasRow = $false; continue }
        if ($inFence) { continue }

        $s = $raw.Trim()
        $s = $s -replace '^>\s*', ''
        $isRow = $s.StartsWith('|')

        if ($isRow -and -not $raw.TrimEnd().EndsWith('|')) {
            $brokenRows += ($i + 1)
        }

        if ($isRow) {
            if (-not $prevWasRow) { $tableBlocks++; $headerCells = -1 }
            if ($Deep) {
                $n = ([regex]::Matches($s, '(?<!\\)\|')).Count - 1
                if ($headerCells -lt 0) { $headerCells = $n }
                elseif ($s -notmatch '^[\|\s:\-]+$' -and $n -ne $headerCells) {
                    $cellMismatch += ($i + 1)
                }
            }
        }
        $prevWasRow = $isRow
    }
    if ($brokenRows.Count -eq 0) {
        Write-Host ("[PASS] table rows: 0 broken ({0} table block(s))" -f $tableBlocks)
    } else {
        Write-Host ("[FAIL] table rows: {0} row(s) start with | but lack trailing |" -f $brokenRows.Count)
        Show-Lines 'lines' $brokenRows $brokenRows.Count
        $script:failed++
    }
    if ($Deep) {
        if ($cellMismatch.Count -eq 0) {
            Write-Host "[PASS] table cells: header/row cell counts match"
        } else {
            Write-Host ("[WARN] table cells: {0} row(s) differ from header count" -f $cellMismatch.Count)
            Show-Lines 'lines' $cellMismatch $cellMismatch.Count
        }
    }

    # ---- 4) 版本行（报告类文档）----
    $verLine = $lines | Where-Object { $_ -match '^\|\s*版本\s*\|' } | Select-Object -First 1
    if ($verLine) {
        Write-Host ("[INFO] version: {0}" -f $verLine.Trim())
    }

    # ---- 5) 结论 ----
    $before = $script:failed
    if ($script:failed -eq 0) { Write-Host "RESULT: PASS" } else { Write-Host "RESULT: FAIL" }
    Write-Host ''
}

if ($All) {
    $files = Get-ChildItem -LiteralPath $Root -Filter '*.md' -File | Sort-Object Name
    if (-not $files) { Write-Host "no .md found in $Root"; exit 1 }
    foreach ($f in $files) { Test-Doc -File $f.FullName }
} else {
    Test-Doc -File $Path
}

# ---- 双引擎工作流门禁（非致命；缺 workflow-check.ps1 时静默跳过）----
# 目的：报告缺 §0.1/§2.x/§2.y 时提醒，但不改变 doccheck 的退出码与既有报告结论。
if (-not $All -and ((Split-Path -Leaf $Path) -like '*-分析报告.md')) {
    $repoRoot = Split-Path -Parent (Split-Path -Parent $Root)
    $wfcheck = Join-Path $repoRoot 'tools\workflow-check.ps1'
    if (Test-Path -LiteralPath $wfcheck) {
        Write-Host ''
        Write-Host '===== 双引擎工作流门禁（workflow-check.ps1 -SkipEngine）====='
        & $wfcheck -Quiet -SkipEngine -ReportPath $Path
        if ($LASTEXITCODE -ne 0) {
            Write-Host ("[WARN] workflow-check exit {0}（不阻断 doccheck）" -f $LASTEXITCODE)
        }
    }
}

if ($failed -gt 0) {
    Write-Host ("FAILED: {0} check(s)" -f $failed)
    exit 1
}
Write-Host 'ALL CHECKS PASSED'
exit 0
