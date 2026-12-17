<#
  man-effect-pack.ps1 - 追加 MAN.LIB / EFFECT.LIB 资源（I-04）

  模式：
    Effect  给 EFFECT.LIB 追加 1 个新特效编号（表B 末尾）和 N 帧生成的 RLE-A 图形。
            新特效 1 基编号 = 原表B 条数 + 1；新帧条目追加在条目表末尾。
    Man     给 MAN.LIB 的指定 class 追加 1 个动作组（4 个朝向）。做法是把该
            class 现有的某个 动作码 组（默认取最后一个匹配组）的帧条目复制成
            新条目，再在 class 段区间末尾插入 4 个表B 段。新组动作码默认 0，
            新动作组下标 = 追加前该 class 中同动作码组的数量。

  新资源不会修改原文件，除非 -OutputPath 指向原文件且带 -Force。
  追加新特效/新动作后，游戏内用技能覆盖字段引用：
    - 新特效：skill/seg 的 effect/fx = 新特效 1 基编号（>60）
    - 新动作：skill 的 action = 新动作组下标（如 class1 追加后为 4）

  前置：源 LIB 必须是游戏原始格式（结构自洽），测试前请备份源文件。

  用法示例：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\man-effect-pack.ps1 -Mode Effect -InputPath out\game\Data\EFFECT.LIB -OutputPath bin\effect-test.lib
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\man-effect-pack.ps1 -Mode Man -InputPath out\game\Data\MAN.LIB -OutputPath bin\man-test.lib -Class 1 -ActionCode 0 -SourceGroup 3
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Effect', 'Man')][string]$Mode,
    [Parameter(Mandatory = $true)][string]$InputPath,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [ValidateRange(1, 255)][int]$Frames = 5,
    [int]$Class = 1,
    [int]$ActionCode = 0,
    [int]$SourceGroup = -1,
    [switch]$Force,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

function Get-U16 {
    param([byte[]]$B, [int]$Off)
    return ([int]$B[$Off]) -bor (([int]$B[$Off + 1]) -shl 8)
}

function Get-U32 {
    param([byte[]]$B, [int]$Off)
    return ([int]$B[$Off]) -bor (([int]$B[$Off + 1]) -shl 8) -bor
           (([int]$B[$Off + 2]) -shl 16) -bor (([int]$B[$Off + 3]) -shl 24)
}

function Set-U16 {
    param([byte[]]$B, [int]$Off, [int]$Value)
    $B[$Off] = [byte]($Value -band 0xFF)
    $B[$Off + 1] = [byte](($Value -shr 8) -band 0xFF)
}

function Set-U32 {
    param([byte[]]$B, [int]$Off, [int]$Value)
    $B[$Off] = [byte]($Value -band 0xFF)
    $B[$Off + 1] = [byte](($Value -shr 8) -band 0xFF)
    $B[$Off + 2] = [byte](($Value -shr 16) -band 0xFF)
    $B[$Off + 3] = [byte](($Value -shr 24) -band 0xFF)
}

function ConvertTo-RleA {
    param([byte[]]$Pixels, [int]$Width, [int]$Height)
    $out = New-Object 'System.Collections.Generic.List[byte]'
    for ($y = 0; $y -lt $Height; $y++) {
        $x = 0
        while ($x -lt $Width) {
            $v = $Pixels[$y * $Width + $x]
            $run = 1
            while ($x + $run -lt $Width -and $run -lt 63 -and
                   $Pixels[$y * $Width + $x + $run] -eq $v) { $run++ }
            if ($run -ge 2) {
                $out.Add([byte](0xC0 -bor $run))
                $out.Add([byte]$v)
            } else {
                $out.Add([byte]$v)
            }
            $x += $run
        }
    }
    return ,$out.ToArray()
}

function New-EffectPixels {
    param([int]$Width, [int]$Height, [int]$Frame, [int]$FrameCount)
    $px = New-Object byte[] ($Width * $Height)
    $cx = ($Width - 1) / 2.0
    $cy = ($Height - 1) / 2.0
    $maxR = ([Math]::Min($Width, $Height) / 2.0) - 1.0
    $r = 2.0 + ($maxR - 2.0) * (($Frame + 1.0) / $FrameCount)
    if ($r -lt 1.5) { $r = 1.5 }
    for ($y = 0; $y -lt $Height; $y++) {
        for ($x = 0; $x -lt $Width; $x++) {
            $d = [Math]::Abs($x - $cx) + [Math]::Abs($y - $cy)
            if ($d -le $r) {
                if ($d -ge ($r - 1.2)) {
                    $px[$y * $Width + $x] = 38   # palette red
                } else {
                    $px[$y * $Width + $x] = 15   # palette white
                }
            }
        }
    }
    return ,$px
}

$inputFull = [IO.Path]::GetFullPath($InputPath)
$outputFull = [IO.Path]::GetFullPath($OutputPath)
if (-not (Test-Path -LiteralPath $inputFull)) { throw ('input not found: ' + $inputFull) }
if ((Test-Path -LiteralPath $outputFull) -and -not $Force) {
    throw ('output exists (use -Force): ' + $outputFull)
}
$parent = Split-Path -Parent $outputFull
if ($parent -and -not (Test-Path -LiteralPath $parent)) {
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
}

$src = [IO.File]::ReadAllBytes($inputFull)
if ($src.Length -lt 15) { throw 'LIB file too short' }
if ($src[0] -ne 0x4C -or $src[1] -ne 0x49 -or $src[2] -ne 0x42 -or $src[3] -ne 0) {
    throw 'not a LIB file (missing LIB\\0)'
}

$count = Get-U16 $src 5
$nb = Get-U16 $src 7
$na = Get-U16 $src 9
$tblA = Get-U32 $src 11
if ($nb -le 0 -or $count -le 0 -or $tblA -lt 15) { throw 'invalid LIB header' }
$expected = $tblA + $na * 8 + $nb * 8 + $count * 19
if ($expected -ne $src.Length) {
    throw ('LIB structure mismatch: expected=' + $expected + ' size=' + $src.Length)
}
$payloadLen = $tblA - 15
$tblBOff = $tblA + $na * 8
$entryOff = $tblBOff + $nb * 8
if ($entryOff + $count * 19 -ne $src.Length) { throw 'entry table offset mismatch' }

$outBytes = $null
$summary = @()
$newTblAOff = 0
$newPayloadBytes = $null
$newTableA = $null
$newTableB = $null
$newEntries = $null
$newTotal = 0

if ($Mode -eq 'Effect') {
    if ($count -lt 1) { throw 'EFFECT has no reference entry' }
    $refOff = $entryOff
    $refW = Get-U16 $src ($refOff + 4)
    $refH = Get-U16 $src ($refOff + 8)
    if ($refW -le 0 -or $refH -le 0 -or $refW -gt 512 -or $refH -gt 512) {
        throw ('bad reference effect entry size: ' + $refW + 'x' + $refH)
    }
    $refDesc = New-Object byte[] 19
    [Array]::Copy($src, $refOff, $refDesc, 0, 19)

    $newPayload = New-Object 'System.Collections.Generic.List[byte]'
    $newEntryList = New-Object 'System.Collections.Generic.List[byte]'
    for ($f = 0; $f -lt $Frames; $f++) {
        $px = New-EffectPixels -Width $refW -Height $refH -Frame $f -FrameCount $Frames
        $payload = ConvertTo-RleA -Pixels $px -Width $refW -Height $refH
        $absOff = $tblA + $newPayload.Count
        $desc = New-Object byte[] 19
        [Array]::Copy($refDesc, 0, $desc, 0, 19)
        Set-U32 $desc 0 $absOff
        $desc[14] = 1
        Set-U32 $desc 15 $payload.Length
        $newEntryList.AddRange([byte[]]$desc)
        $newPayload.AddRange([byte[]]$payload)
    }

    $newPayloadBytes = $newPayload.ToArray()
    $newEntryBytes = $newEntryList.ToArray()
    $newTblAOff = $tblA + $newPayloadBytes.Length
    $newTableA = New-Object byte[] ($na * 8)
    if ($na -gt 0) { [Array]::Copy($src, $tblA, $newTableA, 0, $na * 8) }
    $newTableB = New-Object byte[] (($nb + 1) * 8)
    [Array]::Copy($src, $tblBOff, $newTableB, 0, $nb * 8)
    Set-U16 $newTableB ($nb * 8) $count
    Set-U16 $newTableB ($nb * 8 + 2) ($count + $Frames - 1)
    Set-U16 $newTableB ($nb * 8 + 4) $Frames
    Set-U16 $newTableB ($nb * 8 + 6) 4
    $newEntries = New-Object byte[] ($count * 19 + $newEntryBytes.Length)
    [Array]::Copy($src, $entryOff, $newEntries, 0, $count * 19)
    [Array]::Copy($newEntryBytes, 0, $newEntries, $count * 19, $newEntryBytes.Length)
    $newTotal = 15 + $payloadLen + $newPayloadBytes.Length + ($na + $nb + 1) * 8 + $newEntries.Length
    if (($count + $Frames) -gt 65535 -or ($nb + 1) -gt 65535) {
        throw 'entry/table count overflow'
    }
    $summary += ('mode=Effect')
    $summary += ('new_effect_id=' + ($nb + 1))
    $summary += ('new_effect_index=' + $nb)
    $summary += ('frames=' + $Frames)
    $summary += ('entry_count=' + ($count + $Frames))
    $summary += ('table_b_count=' + ($nb + 1))
    $summary += ('frame_size=' + $refW + 'x' + $refH)
} elseif ($Mode -eq 'Man') {
    if ($na -lt 1) { throw 'MAN has no table A' }
    if ($Class -lt 0 -or $Class -ge $na) { throw ('class out of range: ' + $Class) }
    $classOff = $tblA + $Class * 8
    $firstSeg = Get-U16 $src $classOff
    $lastSeg = Get-U16 $src ($classOff + 2)
    $segCount = Get-U16 $src ($classOff + 4)
    if ($segCount -ne ($lastSeg - $firstSeg + 1)) { throw 'class table A count mismatch' }
    if (($segCount % 4) -ne 0) { throw 'class group count not divisible by 4' }

    $groups = @()
    for ($g = $firstSeg; $g -le $lastSeg; $g += 4) {
        $a0 = Get-U16 $src ($tblBOff + $g * 8 + 6)
        $a1 = Get-U16 $src ($tblBOff + ($g + 1) * 8 + 6)
        $a2 = Get-U16 $src ($tblBOff + ($g + 2) * 8 + 6)
        $a3 = Get-U16 $src ($tblBOff + ($g + 3) * 8 + 6)
        if ($a0 -ne $a1 -or $a0 -ne $a2 -or $a0 -ne $a3) {
            throw ('mixed action code in group at segment ' + $g)
        }
        $groups += $a0
    }
    $matching = @()
    for ($i = 0; $i -lt $groups.Count; $i++) {
        if ($groups[$i] -eq $ActionCode) { $matching += $i }
    }
    if ($matching.Count -eq 0) { throw ('no group with action code ' + $ActionCode) }
    if ($SourceGroup -lt 0) { $SourceGroup = $matching.Count - 1 }
    if ($SourceGroup -ge $matching.Count) { throw 'source group out of range' }
    $sourceGroupIndex = $matching[$SourceGroup]
    $sourceSeg = $firstSeg + $sourceGroupIndex * 4

    $newPayload = New-Object 'System.Collections.Generic.List[byte]'
    $newEntryList = New-Object 'System.Collections.Generic.List[byte]'
    $newGroupSeg = New-Object byte[] 32
    for ($d = 0; $d -lt 4; $d++) {
        $seg = $sourceSeg + $d
        $bo = $tblBOff + $seg * 8
        $sf = Get-U16 $src $bo
        $sl = Get-U16 $src ($bo + 2)
        $sc = Get-U16 $src ($bo + 4)
        if ($sc -ne ($sl - $sf + 1)) { throw ('segment count mismatch at segment ' + $seg) }
        $newFirst = $count + [int]($newEntryList.Count / 19)
        for ($e = $sf; $e -le $sl; $e++) {
            $eo = $entryOff + $e * 19
            $srcOff = Get-U32 $src $eo
            $srcLen = Get-U32 $src ($eo + 15)
            if ($srcOff -lt 15 -or $srcLen -le 0 -or
                ($srcOff + $srcLen) -gt $tblA) {
                throw ('bad source payload at entry ' + $e)
            }
            $payload = New-Object byte[] $srcLen
            [Array]::Copy($src, $srcOff, $payload, 0, $srcLen)
            $absOff = $tblA + $newPayload.Count
            $desc = New-Object byte[] 19
            [Array]::Copy($src, $eo, $desc, 0, 19)
            Set-U32 $desc 0 $absOff
            $newEntryList.AddRange([byte[]]$desc)
            $newPayload.AddRange([byte[]]$payload)
        }
        $newLast = $count + [int]($newEntryList.Count / 19) - 1
        Set-U16 $newGroupSeg ($d * 8) $newFirst
        Set-U16 $newGroupSeg ($d * 8 + 2) $newLast
        Set-U16 $newGroupSeg ($d * 8 + 4) $sc
        Set-U16 $newGroupSeg ($d * 8 + 6) $ActionCode
    }

    $newPayloadBytes = $newPayload.ToArray()
    $newEntryBytes = $newEntryList.ToArray()
    $newTblAOff = $tblA + $newPayloadBytes.Length
    $newTableA = New-Object byte[] ($na * 8)
    [Array]::Copy($src, $tblA, $newTableA, 0, $na * 8)
    for ($i = 0; $i -lt $na; $i++) {
        $ao = $i * 8
        if ($i -eq $Class) {
            Set-U16 $newTableA ($ao + 2) ($lastSeg + 4)
            Set-U16 $newTableA ($ao + 4) ($segCount + 4)
        } elseif ($i -gt $Class) {
            $f = Get-U16 $newTableA $ao
            $l = Get-U16 $newTableA ($ao + 2)
            Set-U16 $newTableA $ao ($f + 4)
            Set-U16 $newTableA ($ao + 2) ($l + 4)
        }
    }
    $insertIndex = $lastSeg + 1
    $newTableB = New-Object byte[] (($nb + 4) * 8)
    [Array]::Copy($src, $tblBOff, $newTableB, 0, $insertIndex * 8)
    [Array]::Copy($newGroupSeg, 0, $newTableB, $insertIndex * 8, 32)
    [Array]::Copy($src, $tblBOff + $insertIndex * 8, $newTableB,
                 ($insertIndex + 4) * 8, ($nb - $insertIndex) * 8)
    $newEntries = New-Object byte[] ($count * 19 + $newEntryBytes.Length)
    [Array]::Copy($src, $entryOff, $newEntries, 0, $count * 19)
    [Array]::Copy($newEntryBytes, 0, $newEntries, $count * 19, $newEntryBytes.Length)
    if (($count + [int]($newEntryBytes.Length / 19)) -gt 65535 -or ($nb + 4) -gt 65535) {
        throw 'entry/table count overflow'
    }
    $newTotal = 15 + $payloadLen + $newPayloadBytes.Length + ($na + $nb + 4) * 8 + $newEntries.Length
    $summary += ('mode=Man')
    $summary += ('class=' + $Class)
    $summary += ('action_code=' + $ActionCode)
    $summary += ('source_group=' + $SourceGroup)
    $summary += ('new_action_index=' + $matching.Count)
    $summary += ('source_segment=' + $sourceSeg)
    $summary += ('entry_count=' + ($count + [int]($newEntryBytes.Length / 19)))
    $summary += ('table_b_count=' + ($nb + 4))
    $summary += ('insert_segment=' + ($lastSeg + 1))
} else {
    throw ('unsupported mode: ' + $Mode)
}

$outBytes = New-Object byte[] $newTotal
[Array]::Copy($src, 0, $outBytes, 0, 15)
# header counts: count from entries, nb from tableB, na preserved
$newCount = [int]($newEntries.Length / 19)
$newNb = if ($Mode -eq 'Effect') { $nb + 1 } else { $nb + 4 }
Set-U16 $outBytes 5 $newCount
Set-U16 $outBytes 7 $newNb
Set-U16 $outBytes 9 $na
Set-U32 $outBytes 11 $newTblAOff
[Array]::Copy($src, 15, $outBytes, 15, $payloadLen)
[Array]::Copy($newPayloadBytes, 0, $outBytes, 15 + $payloadLen, $newPayloadBytes.Length)
[Array]::Copy($newTableA, 0, $outBytes, 15 + $payloadLen + $newPayloadBytes.Length, $newTableA.Length)
[Array]::Copy($newTableB, 0, $outBytes, 15 + $payloadLen + $newPayloadBytes.Length + $newTableA.Length, $newTableB.Length)
[Array]::Copy($newEntries, 0, $outBytes,
             15 + $payloadLen + $newPayloadBytes.Length + $newTableA.Length + $newTableB.Length,
             $newEntries.Length)
if ($outBytes.Length -ne $newTotal) { throw 'internal output size mismatch' }

$summary += ('input_size=' + $src.Length)
$summary += ('output_size=' + $newTotal)
$summary += ('output=' + $outputFull)
if ($DryRun) {
    $summary += 'dry_run=1'
} else {
    [IO.File]::WriteAllBytes($outputFull, $outBytes)
    $summary += 'dry_run=0'
}
$summary | ForEach-Object { Write-Output $_ }
