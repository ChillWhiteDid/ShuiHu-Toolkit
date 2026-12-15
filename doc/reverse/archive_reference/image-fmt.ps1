# image-fmt.ps1 — 图库条目解码（阶段 B 成果，2026-11-10）
# 依据 ShuiHu.org 反编译：FUN_0041bae0（LIB/PIC 条目）、FUN_0041f2c0（GRP 加载）、
#   FUN_00420a70（RLE-A 行推进）、FUN_0041f940（RLE-B 行推进）
# 结论：条目载荷 = 8bpp 调色板索引，按 W×H 行优先；标志字节 +14 决定编码：
#   0 = 原样 W×H 字节
#   1 = RLE-A：[tag][value] 当 (tag & 0xC0)==0xC0 时重复 (tag & 0x3F) 次；否则该字节即 1 个像素
#   2 = RLE-B：b<0x80 → 字面量 b+1 个像素（后跟 b+1 字节）；b==0x80 → 1 个像素；
#               b>0x80 → 重复 (0x101-b) 次（后跟 1 字节取值）
# 两种 RLE 都逐行重置、行首字节对齐（与反编译里"只算行消费量"的推进函数一致）。

function Read-Palette {
    param([string]$Path)
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    if ($b.Length -ne 768) { throw "调色板应为 768 B，实际 $($b.Length)" }
    $p = New-Object 'byte[][]' 256
    for ($i = 0; $i -lt 256; $i++) {
        $p[$i] = @($b[$i * 3], $b[$i * 3 + 1], $b[$i * 3 + 2])
    }
    return , $p
}

function Expand-RowA {   # flag = 1
    param([byte[]]$b, [int]$s, [int]$width, [byte[]]$dst, [int]$dstOff)
    $p = 0; $x = 0
    while ($x -lt $width) {
        $tag = $b[$s + $p]
        if (($tag -band 0xC0) -eq 0xC0) {
            $n = $tag -band 0x3F
            $v = $b[$s + $p + 1]
            for ($k = 0; $k -lt $n -and $x -lt $width; $k++) { $dst[$dstOff + $x] = $v; $x++ }
            $p += 2
        }
        else { $dst[$dstOff + $x] = $tag; $x++; $p += 1 }
    }
    return $p
}

function Expand-RowB {   # flag = 2
    param([byte[]]$b, [int]$s, [int]$width, [byte[]]$dst, [int]$dstOff)
    $p = 0; $x = 0
    while ($x -lt $width) {
        $tag = $b[$s + $p]
        if ($tag -lt 0x80) {
            $n = $tag + 1
            for ($k = 0; $k -lt $n -and $x -lt $width; $k++) { $dst[$dstOff + $x] = $b[$s + $p + 1 + $k]; $x++ }
            $p += $n + 1
        }
        elseif ($tag -eq 0x80) { $dst[$dstOff + $x] = 0x80; $x++; $p += 1 }
        else {
            $n = 0x101 - $tag
            $v = $b[$s + $p + 1]
            for ($k = 0; $k -lt $n -and $x -lt $width; $k++) { $dst[$dstOff + $x] = $v; $x++ }
            $p += 2
        }
    }
    return $p
}

# 解码一个条目 → 8bpp 像素数组（行优先，长度 W*H）；失败返回 $null
function Decode-Entry {
    param([byte[]]$b, [int]$Off, [int]$W, [int]$H, [int]$Flag, [int]$Len)
    $px = New-Object byte[] ($W * $H)
    if ($Flag -eq 0) {
        if ($Len -ne $W * $H) { return $null }
        [Array]::Copy($b, $Off, $px, 0, $W * $H)
        return , $px
    }
    $p = 0
    for ($y = 0; $y -lt $H; $y++) {
        $used = if ($Flag -eq 1) { Expand-RowA $b ($Off + $p) $W $px ($y * $W) }
                else { Expand-RowB $b ($Off + $p) $W $px ($y * $W) }
        if ($used -le 0) { return $null }
        $p += $used
    }
    if ($p -ne $Len) { return $null }
    return , $px
}

# 8bpp 索引 → PNG（用 System.Drawing 的索引位图，直接复用调色板）
function Save-IndexedPng {
    param([byte[]]$Pixels, [int]$W, [int]$H, $Palette, [string]$Path)
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap($W, $H, [System.Drawing.Imaging.PixelFormat]::Format8bppIndexed)
    $pal = $bmp.Palette
    for ($i = 0; $i -lt 256; $i++) {
        $c = $Palette[$i]
        $pal.Entries[$i] = [System.Drawing.Color]::FromArgb(255, $c[0], $c[1], $c[2])
    }
    $bmp.Palette = $pal
    $rect = New-Object System.Drawing.Rectangle(0, 0, $W, $H)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::WriteOnly, [System.Drawing.Imaging.PixelFormat]::Format8bppIndexed)
    try {
        $stride = $data.Stride
        $buf = New-Object byte[] ($stride * $H)
        for ($y = 0; $y -lt $H; $y++) {
            [Array]::Copy($Pixels, $y * $W, $buf, $y * $stride, $W)
        }
        [System.Runtime.InteropServices.Marshal]::Copy($buf, 0, $data.Scan0, $buf.Length)
    }
    finally { $bmp.UnlockBits($data) }
    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

# 按 19 B 尾部索引（LIB/PIC）或 20 B 尾部索引（GRP）取条目
function Get-EntryDef {
    param([byte[]]$b, [int]$Index, [int]$Stride, [int]$Table, [int]$OffPos, [int]$WPos, [int]$HPos, [int]$FlagPos, [int]$LenPos)
    $o = $Table + $Index * $Stride
    [pscustomobject]@{
        Off  = [BitConverter]::ToUInt32($b, $o + $OffPos)
        W    = [BitConverter]::ToUInt16($b, $o + $WPos)
        H    = [BitConverter]::ToUInt16($b, $o + $HPos)
        Flag = [BitConverter]::ToUInt16($b, $o + $FlagPos)
        Len  = [BitConverter]::ToUInt32($b, $o + $LenPos)
    }
}
