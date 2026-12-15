# map-fmt.ps1 - 《水浒传之梁山好汉》地图四件套 / 属性表 / 角色表解析库（阶段 A 续）
# 用法:  . .\map-fmt.ps1
#        Get-MapFile    '..\ShuiHu\Map\N01.MAP'
#        Get-ScriptFile '..\ShuiHu\Map\N01.PAB' -Encoding big5
#        Get-ActFile    '..\ShuiHu\Map\N01.ACT'
#        Get-AttFile    '..\ShuiHu\Data\GROUND.ATT'
#        Get-HumanFile  '..\ShuiHu\Data\HUMAN.HUM'
#
# 约定：偏移均为文件绝对偏移；字段偏移相对记录起点。
# 证据等级：本库只做「结构复现」，字段语义属 [推断]，未定项在报告中标 [未知]。

try { [Text.Encoding]::RegisterProvider([Text.CodePagesEncodingProvider]::Instance) } catch { }
$script:Gbk  = [Text.Encoding]::GetEncoding(936)
$script:Big5 = [Text.Encoding]::GetEncoding(950)

function Get-U16 { param([byte[]]$B, [int]$O) [BitConverter]::ToUInt16($B, $O) }
function Get-U32 { param([byte[]]$B, [int]$O) [BitConverter]::ToUInt32($B, $O) }
function Get-Magic3 { param([byte[]]$B) [Text.Encoding]::ASCII.GetString($B, 0, 3) }

# ================================================================ MAP
# [观察] 头 9 B: 'MAP\0' | u8 ver=1 | u16 w | u16 h        （63/63 满足 w == h）
# [观察] 数据: 5 B/条，(size - 9) 被 5 整除 —— 63/63 成立
# [观察] 记录: +0 u16 tileId | +2 u8 f1 | +3 u8 f2 | +4 u8 恒 0
#              f1 ∈ {0,2}；f2 ∈ {0,0x40,0x80,0xC0}
# [观察] 条数 n 恒 >= w*h（63/63）；前 w*h 条视为栅格，余下为 tail
# [未知] tail 段语义（见报告 U15）
function Get-MapFile {
    param([Parameter(Mandatory)][string]$Path)
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    if ((Get-Magic3 $b) -ne 'MAP') { throw "不是 MAP 文件: $Path" }
    $ver = $b[4]
    $w = Get-U16 $b 5
    $h = Get-U16 $b 7
    $data = $b.Length - 9
    $n = [int][Math]::Floor($data / 5)

    $rec = New-Object System.Collections.Generic.List[object]
    for ($i = 0; $i -lt $n; $i++) {
        $o = 9 + $i * 5
        $rec.Add([pscustomobject]@{
            Index = $i
            Tile  = Get-U16 $b $o
            F1    = $b[$o + 2]
            F2    = $b[$o + 3]
            Rsvd  = $b[$o + 4]
        })
    }

    $cells = $w * $h
    $tail = $n - $cells
    return [pscustomobject]@{
        File = Split-Path -Leaf $Path
        Size = $b.Length
        Ver  = $ver
        W    = $w
        H    = $h
        Cells = $cells
        Records = $n
        Tail = $tail
        DataRemainder = $data % 5
        Records_ = $rec
        Grid = if ($tail -ge 0) { $rec.GetRange(0, $cells) } else { $null }
        TailRecords = if ($tail -gt 0) { $rec.GetRange($cells, $tail) } else { $null }
    }
}

# ================================================================ PAS / PAB（同一脚本的两种编码）
# [观察] 头: 'PAS' | u8 X | ...；X 随内容变化，同一组的 .PAB 与 .PAS 该字节相同
# [观察] .PAB = Big5 繁体，.PAS = GBK 简体；两者结构逐字节一致，仅文本字节不同
#        （63 组里 62 组等长；ACT6-3 的 .PAS 比 .PAB 长 4 B）
# [观察] 正文含 NUL 结尾的文本串（对白/旁白），串间是二进制字段
# [未知] 串间字段语义（见报告 U17）
function Get-ScriptFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [ValidateSet('big5', 'gbk')][string]$Encoding = 'big5'
    )
    $enc = if ($Encoding -eq 'big5') { $script:Big5 } else { $script:Gbk }
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    if ((Get-Magic3 $b) -ne 'PAS') { throw "不是 PAS/PAB 文件: $Path" }

    # NUL 分隔的文本段：长度 >= 4 且解码后每个字符都可打印，才计为文本
    $texts = New-Object System.Collections.Generic.List[object]
    $start = 0
    for ($i = 0; $i -le $b.Length; $i++) {
        $isEnd = ($i -eq $b.Length) -or ($b[$i] -eq 0)
        if (-not $isEnd) { continue }
        $len = $i - $start
        if ($len -ge 4) {
            $s = $enc.GetString($b, $start, $len)
            $ok = $true
            foreach ($ch in $s.ToCharArray()) {
                $c = [int][char]$ch
                if ($c -lt 0x20 -or $c -eq 0x7F) { $ok = $false; break }
                if ($c -ge 0xFFFD) { $ok = $false; break }
            }
            if ($ok) { $texts.Add([pscustomobject]@{ Offset = $start; Len = $len; Text = $s }) }
        }
        $start = $i + 1
    }

    return [pscustomobject]@{
        File    = Split-Path -Leaf $Path
        Size    = $b.Length
        Byte3   = $b[3]
        Encoding = $Encoding
        Texts   = $texts
        Bytes   = $b
    }
}

# ================================================================ ACT
# [观察] 头 11 B: 'ACT' | u8 ver=2 | u8 sub=1 | u8 n | u8 0 | u32 dataOffset(=11)
# [观察] 63/63: size == 11 + n * 38
# [推断] 记录 19 个 u16；实测 +6 = x，+8 = y，且 x < w、y < h（与 MAP 头一致）
function Get-ActFile {
    param([Parameter(Mandatory)][string]$Path)
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    if ((Get-Magic3 $b) -ne 'ACT') { throw "不是 ACT 文件: $Path" }
    $ver = $b[3]
    $sub = $b[4]
    $n = $b[5]
    $off = Get-U32 $b 7
    $stride = 38

    $rec = New-Object System.Collections.Generic.List[object]
    for ($i = 0; $i -lt $n; $i++) {
        $o = $off + $i * $stride
        if ($o + $stride -gt $b.Length) { break }
        $f = New-Object int[] 19
        for ($k = 0; $k -lt 19; $k++) { $f[$k] = Get-U16 $b ($o + 2 * $k) }
        $rec.Add([pscustomobject]@{
            Index = $i; F0 = $f[0]; F1 = $f[1]; F2 = $f[2]; F3 = $f[3]; F4 = $f[4]
            F5 = $f[5]; F6 = $f[6]; F7 = $f[7]; F8 = $f[8]; F9 = $f[9]
            F10 = $f[10]; F11 = $f[11]; F12 = $f[12]; F13 = $f[13]; F14 = $f[14]
            F15 = $f[15]; F16 = $f[16]; F17 = $f[17]; F18 = $f[18]
        })
    }
    return [pscustomobject]@{
        File = Split-Path -Leaf $Path
        Size = $b.Length
        Ver = $ver; Sub = $sub; Count = $n; DataOffset = $off
        Expected = 11 + $n * $stride
        Closed = ($b.Length -eq 11 + $n * $stride)
        Records = $rec
    }
}

# ================================================================ ATT（图块属性表）
# [观察] 头 8 B: 'GOIF'(UPPER) / 'GPIF'(GROUND) | 00 08 00 00
# [观察] 其后 2048 B，值只有 0x00 / 0xFF（2048 = 2^11，覆盖两套图块索引空间）
# [推断] 每项 1 bit/1 byte 的通行/阻挡标志
function Get-AttFile {
    param([Parameter(Mandatory)][string]$Path)
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    $magic = [Text.Encoding]::ASCII.GetString($b, 0, 4)
    $table = $b[8..($b.Length - 1)]
    $ff = 0; foreach ($x in $table) { if ($x -eq 0xFF) { $ff++ } }
    $other = 0; foreach ($x in $table) { if ($x -ne 0x00 -and $x -ne 0xFF) { $other++ } }
    return [pscustomobject]@{
        File = Split-Path -Leaf $Path
        Size = $b.Length
        Magic = $magic
        TableBytes = $table.Length
        FFCount = $ff
        ZeroCount = ($table.Length - $ff - $other)
        OtherCount = $other
        Table = $table
    }
}

# ================================================================ HUMAN.HUM（部分）
# [观察] 头: 'HUM\0' | u8 ver=1 | u16 72 | u16 51 | u32 13
# [观察] 21,201 B；全文件无合法 GBK/Big5 文本串；零字节 15,400 / 21,201
# [未知] 记录边界（72/344/415 等步长的字节一致率都在 52-55% 基线附近）
function Get-HumanFile {
    param([Parameter(Mandatory)][string]$Path)
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    if ((Get-Magic3 $b) -ne 'HUM') { throw "不是 HUMAN.HUM: $Path" }
    $zero = 0; foreach ($x in $b) { if ($x -eq 0) { $zero++ } }
    return [pscustomobject]@{
        File = Split-Path -Leaf $Path
        Size = $b.Length
        Ver = $b[4]
        A = Get-U16 $b 5
        B = Get-U16 $b 7
        C = Get-U32 $b 9
        ZeroBytes = $zero
        Bytes = $b
    }
}

# ================================================================ DEFAULT.TBL
# [观察] 65,536 B = 256 x 256；实测 32,640 对非对角元素全部对称（0 例外）
# [推断] 对称关系表（图块/地形两两关系），非普通一维数据表
function Test-DefaultTbl {
    param([Parameter(Mandatory)][string]$Path)
    $t = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    if ($t.Length -ne 65536) { throw "DEFAULT.TBL 应为 65536 B，实测 $($t.Length)" }
    $asym = 0
    for ($i = 0; $i -lt 256; $i++) {
        for ($j = $i + 1; $j -lt 256; $j++) {
            if ($t[$i * 256 + $j] -ne $t[$j * 256 + $i]) { $asym++ }
        }
    }
    $vals = @{}; foreach ($x in $t) { $vals[$x] = 1 }
    return [pscustomobject]@{
        File = Split-Path -Leaf $Path
        Size = $t.Length
        Asymmetric = $asym
        DistinctBytes = $vals.Count
        Table = $t
    }
}
