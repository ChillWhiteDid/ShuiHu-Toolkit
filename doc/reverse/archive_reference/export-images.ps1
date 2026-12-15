# export-images.ps1 — 用阶段 B 解出的编码导出真实 PNG（验证 U3 解到底）
# 运行: powershell -NoProfile -ExecutionPolicy Bypass -File .\export-images.ps1
param(
    [string]$GameDir = '',
    [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $GameDir) { $GameDir = Join-Path $PSScriptRoot '..\ShuiHu' }
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'out' }
. (Join-Path $PSScriptRoot 'image-fmt.ps1')

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$pal = Read-Palette (Join-Path $GameDir 'Data\DEFAULT.PAL')

# LIB/PIC: 19 B 尾部索引, 首偏移 0xB；GRP: 20 B 尾部索引（表偏移在头 +7）
function Export-LibPic {
    param([string]$File, [int]$Index, [string]$Name)
    $b = [IO.File]::ReadAllBytes((Resolve-Path (Join-Path $GameDir "Data\$File")))
    $n = [BitConverter]::ToUInt16($b, 5)
    $table = $b.Length - 19 * $n
    $e = Get-EntryDef $b $Index 19 $table 0 4 8 14 15
    # LIB/PIC 的 flag 是单字节（+14），len 紧随其后（+15），不能用 u16 读
    $e.Flag = $b[$table + $Index * 19 + 14]
    $px = Decode-Entry $b $e.Off $e.W $e.H $e.Flag $e.Len
    if ($null -eq $px) { "[FAIL] $File e$Index (flag=$($e.Flag) $($e.W)x$($e.H) len=$($e.Len))"; return }
    $p = Join-Path $OutDir $Name
    Save-IndexedPng $px $e.W $e.H $pal $p
    "[OK]   {0} e{1}  {2}x{3} flag={4} len={5} -> {6}" -f $File, $Index, $e.W, $e.H, $e.Flag, $e.Len, $Name
}

function Export-Grp {
    param([string]$File, [int]$Index, [string]$Name)
    $b = [IO.File]::ReadAllBytes((Resolve-Path (Join-Path $GameDir "Data\$File")))
    $table = [BitConverter]::ToUInt32($b, 7)
    $e = Get-EntryDef $b $Index 20 $table 0 6 8 14 16
    $px = Decode-Entry $b $e.Off $e.W $e.H $e.Flag $e.Len
    if ($null -eq $px) { "[FAIL] $File e$Index (flag=$($e.Flag) $($e.W)x$($e.H) len=$($e.Len))"; return }
    $p = Join-Path $OutDir $Name
    Save-IndexedPng $px $e.W $e.H $pal $p
    "[OK]   {0} e{1}  {2}x{3} flag={4} len={5} -> {6}" -f $File, $Index, $e.W, $e.H, $e.Flag, $e.Len, $Name
}

Export-LibPic 'HEAD.LIB'   0 'head-000.png'
Export-LibPic 'OBJECT.LIB' 0 'object-000.png'
Export-LibPic 'MAN.LIB'    0 'man-000.png'
Export-Grp    'UPPER.GRP'  0 'upper-000.png'
Export-Grp    'GROUND.GRP' 0 'ground-000.png'

"--- 产物 ---"
Get-ChildItem $OutDir -Filter '*.png' | Select-Object Name, Length | Format-Table -AutoSize | Out-String -Width 60

# ---- 文档体检（脚本收尾；缺 doccheck.ps1 时静默跳过）----
# 非致命：体检未通过不影响本脚本的产物与退出码。
$doccheck = Join-Path $PSScriptRoot 'doccheck.ps1'
if (Test-Path -LiteralPath $doccheck) {
    ""
    "===== 文档体检（doccheck.ps1 -Deep）====="
    & $doccheck -Deep
    if ($LASTEXITCODE -ne 0) { "!! 文档体检未通过 —— 见上方 FAIL 行；本次产物不受影响" }
}
