# shuihu-fmt.ps1 — 《水浒传之梁山好汉》数据格式解析库（阶段 A）
# 用法:  . .\shuihu-fmt.ps1
#        Get-GoodsRecords '..\ShuiHu\Data\GOODS.DAT'
#        Get-GrpEntries   '..\ShuiHu\Data\UPPER.GRP'
#        Get-IndexedContainer '..\ShuiHu\Data\HEAD.LIB'
#
# 约定：所有偏移为「相对记录/条目起点」；绝对偏移 = Base + Index*Stride + FieldOffset。
# 证据等级：下文 [观察] 项均由「合计大小精确闭合 + 首尾偏移吻合」验证。

try { [Text.Encoding]::RegisterProvider([Text.CodePagesEncodingProvider]::Instance) } catch { }
$script:Gbk = [Text.Encoding]::GetEncoding(936)    # 简体
$script:Big5 = [Text.Encoding]::GetEncoding(950)   # 繁体

function Read-CString {
    param([byte[]]$Bytes, [int]$Offset, [int]$MaxLen, [Text.Encoding]$Enc)
    $end = $Offset
    $limit = [Math]::Min($Offset + $MaxLen, $Bytes.Length)
    while ($end -lt $limit -and $Bytes[$end] -ne 0) { $end++ }
    if ($end -eq $Offset) { return '' }
    return $Enc.GetString($Bytes, $Offset, $end - $Offset)
}

function Get-Magic3 {
    param([byte[]]$Bytes)
    [Text.Encoding]::ASCII.GetString($Bytes, 0, 3)
}

# ================================================================ GOODS
# [观察] 布局:  'GOO\0' | u8 ver=1 | u16 count | u32 (=11) || count × 198 B
# [观察] 记录:  +0 u16 分类 | +2 u16 id | +4 u16 id(重复) | +6 name[20] | +26 desc[20]
#               +46 text3[20] | +66..197 数值区(132 B)
# [推断] +76 u16 攻击力（皮手套=7 / 青丝=9 / 白银=11 / 乌金=13 实测吻合）
# [观察] 变体:  GOODS.DAB = Big5 繁体原版；GOODS.DAT = GBK 简体转换
#               两者差异仅落在文本字段(+6..+64)，数值区逐字节相同
#               GOODS.BIG 与 DAT 仅差记录 61 尾部 26 B（DAT 有 13 个 u16，BIG 全 0）
function Get-GoodsRecords {
    param(
        [Parameter(Mandatory)][string]$Path,
        [ValidateSet('gbk', 'big5')][string]$Encoding = 'gbk'
    )
    $enc = if ($Encoding -eq 'big5') { $script:Big5 } else { $script:Gbk }
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    if ((Get-Magic3 $b) -ne 'GOO') { throw "不是 GOODS 容器: $Path" }

    $count = [BitConverter]::ToUInt16($b, 5)
    $head = [BitConverter]::ToUInt32($b, 7)
    $stride = 198
    if ($head + $count * $stride -ne $b.Length) {
        throw ("大小不闭合: head={0} count={1} stride={2} size={3}" -f $head, $count, $stride, $b.Length)
    }

    $out = New-Object System.Collections.Generic.List[object]
    for ($k = 0; $k -lt $count; $k++) {
        $s = $head + $k * $stride
        $out.Add([pscustomobject]@{
            Index = $k
            Cat   = [BitConverter]::ToUInt16($b, $s + 0)
            Id    = [BitConverter]::ToUInt16($b, $s + 2)
            Id2   = [BitConverter]::ToUInt16($b, $s + 4)
            Name  = Read-CString $b ($s + 6) 20 $enc
            Desc  = Read-CString $b ($s + 26) 20 $enc
            Text3 = Read-CString $b ($s + 46) 20 $enc
            Atk   = [BitConverter]::ToUInt16($b, $s + 76)
            Stats = (($s + 66)..($s + 197) | ForEach-Object { $b[$_].ToString('X2') }) -join ' '
        })
    }
    return $out
}

# ================================================================ GRP
# [观察] 布局:  'GRP\0' | u8 ver=1 | u16 count | u32 tableOffset(文件末尾)
#               name[128]（内部标签，如 "def\upper.txt"，非内嵌文本）
#               数据区自 0x8B 起（11 B 头 + 128 B 名字段），条目首尾相接
#               末尾 count × 20 B 条目表；末条目终点 == tableOffset
# [观察] 条目:  +0 u32 off | +4 u16 W | +6 u16 W(重复) | +8 u16 H
#               +10 u16 | +12 u16 | +14 u16 flag | +16 u32 len
# [未知] W/H 以外的三个 u16 与 flag 的语义
function Get-GrpEntries {
    param([Parameter(Mandatory)][string]$Path)
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    if ((Get-Magic3 $b) -ne 'GRP') { throw "不是 GRP 容器: $Path" }

    $count = [BitConverter]::ToUInt16($b, 5)
    $table = [BitConverter]::ToUInt32($b, 7)
    if ($table -ne $b.Length - 20 * $count) {
        throw ("条目表偏移不闭合: table={0} size-20N={1}" -f $table, ($b.Length - 20 * $count))
    }
    $name = Read-CString $b 11 128 $script:Gbk

    $out = New-Object System.Collections.Generic.List[object]
    for ($i = 0; $i -lt $count; $i++) {
        $o = $table + $i * 20
        $out.Add([pscustomobject]@{
            Index = $i
            Off   = [BitConverter]::ToUInt32($b, $o + 0)
            W     = [BitConverter]::ToUInt16($b, $o + 4)
            W2    = [BitConverter]::ToUInt16($b, $o + 6)
            H     = [BitConverter]::ToUInt16($b, $o + 8)
            F10   = [BitConverter]::ToUInt16($b, $o + 10)
            F12   = [BitConverter]::ToUInt16($b, $o + 12)
            Flag  = [BitConverter]::ToUInt16($b, $o + 14)
            Len   = [BitConverter]::ToUInt32($b, $o + 16)
        })
    }
    return [pscustomobject]@{ Name = $name; TableOffset = $table; Entries = $out }
}

# ================================================================ LIB / PIC（共用 19 B 尾部索引）
# [观察] 'LIB\0'：头 15 B（magic4 + ver1 + count2 + u32 A + u32 B），数据自 0x0F 起
# [观察] 'PIC\0'：头 11 B（magic4 + ver1 + count2 + u32 A），数据自 0x0B 起
#        两者的 A 字段 = 索引表偏移（= size − 19×count）
#        LIB 的 B 字段 = 末条目数据终点
# [观察] LIB 在「数据终点 → 索引表」之间还有一张 8 B 记录表 {u16 first, u16 last, u16 ?, u16 flag}
#        实测 EFFECT.LIB 该表 60 条、sum(last-first+1)=998=count，完全划分；
#        MAN.LIB(1692 条) / PANEL.LIB(107 条) 的区间总量 27,641 / 185 大于条目数 → 存在重叠 [未知]
# [观察] 19 B 条目: +0 u32 off | +4 u16 W | +6 u16 W | +8 u16 H
#                   +10 u16 WSmall | +12 u16 HSmall | +14 u8 flag | +15 u32 len
#        WSmall/HSmall ≈ W/2、H/2（HEAD 140×195 → 70×98；OBJECT 27×27 → 14×14）
function Get-IndexedContainer {
    param([Parameter(Mandatory)][string]$Path)
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    $magic = Get-Magic3 $b
    if ($magic -ne 'LIB' -and $magic -ne 'PIC') { throw "不是 LIB/PIC 容器: $Path" }

    $count = [BitConverter]::ToUInt16($b, 5)
    $hdrA = [BitConverter]::ToUInt32($b, 7)
    $stride = 19
    $dataStart = if ($magic -eq 'LIB') { 15 } else { 11 }
    $dataEnd = if ($magic -eq 'LIB') { [BitConverter]::ToUInt32($b, 11) } else { $null }
    # [观察] PIC 的头字段 A 就是索引表偏移；LIB 的 A 不是（MAN: 4,720,212 ≠ 51,134,704），
    #        LIB 的索引表位置只能由「文件尾 − 19×count」推出。
    $table = if ($magic -eq 'PIC') { $hdrA } else { $b.Length - $stride * $count }
    if ($magic -eq 'PIC' -and $hdrA -ne $b.Length - $stride * $count) {
        throw ("PIC 索引表偏移不闭合: hdrA={0} size-19N={1}" -f $hdrA, ($b.Length - $stride * $count))
    }

    $out = New-Object System.Collections.Generic.List[object]
    for ($i = 0; $i -lt $count; $i++) {
        $o = $table + $i * $stride
        $out.Add([pscustomobject]@{
            Index  = $i
            Off    = [BitConverter]::ToUInt32($b, $o + 0)
            W      = [BitConverter]::ToUInt16($b, $o + 4)
            W2     = [BitConverter]::ToUInt16($b, $o + 6)
            H      = [BitConverter]::ToUInt16($b, $o + 8)
            WSmall = [BitConverter]::ToUInt16($b, $o + 10)
            HSmall = [BitConverter]::ToUInt16($b, $o + 12)
            Flag   = $b[$o + 14]
            Len    = [BitConverter]::ToUInt32($b, $o + 15)
        })
    }

    # LIB 的区间表
    $ranges = $null
    if ($magic -eq 'LIB' -and $dataEnd -and $dataEnd -lt $table) {
        $rn = [int](($table - $dataEnd) / 8)
        $ranges = New-Object System.Collections.Generic.List[object]
        $span = 0
        for ($i = 0; $i -lt $rn; $i++) {
            $o = $dataEnd + $i * 8
            $a = [BitConverter]::ToUInt16($b, $o)
            $z = [BitConverter]::ToUInt16($b, $o + 2)
            $span += ($z - $a + 1)
            $ranges.Add([pscustomobject]@{
                Index = $i; First = $a; Last = $z
                F4    = [BitConverter]::ToUInt16($b, $o + 4)
                Flag  = [BitConverter]::ToUInt16($b, $o + 6)
            })
        }
    }

    return [pscustomobject]@{
        Magic = $magic; Count = $count; TableOffset = $table
        DataStart = $dataStart; DataEnd = $dataEnd
        Entries = $out; Ranges = $ranges
    }
}

# ================================================================ 头部一览
function Get-PilHeader {
    param([Parameter(Mandatory)][string]$Path)
    $b = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
    [pscustomobject]@{
        File   = Split-Path -Leaf $Path
        Size   = $b.Length
        Magic  = Get-Magic3 $b
        Ver    = $b[4]
        Count  = [BitConverter]::ToUInt16($b, 5)
        A      = [BitConverter]::ToUInt32($b, 7)
        AvgPer = [Math]::Round($b.Length / [double][BitConverter]::ToUInt16($b, 5), 1)
    }
}
