# demo-patch-map.ps1 - 地图栅格回写验证（阶段 A 验收用）
# 作用：把 N01.MAP 栅格 (row 0, col 0) 的 tileId 从 0x1D 改成 0x1E，写出副本并复验。
# 运行：powershell -NoProfile -ExecutionPolicy Bypass -File .\demo-patch-map.ps1
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'map-fmt.ps1')

$src = Join-Path $PSScriptRoot '..\ShuiHu\Map\N01.MAP'
$outDir = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$dst = Join-Path $outDir 'N01.PATCHED.MAP'

$orig = Get-MapFile -Path $src
$before = $orig.Grid[0].Tile

$b = [IO.File]::ReadAllBytes($src)
$w = [BitConverter]::ToUInt16($b, 5)
# 第 0 行第 0 列：记录 0，tileId 位于文件偏移 9
$off = 9
$newTile = 0x1E
$b[$off] = [byte]($newTile -band 0xFF)
$b[$off + 1] = [byte]($newTile -shr 8)
[IO.File]::WriteAllBytes($dst, $b)

# 差异统计
$origBytes = [IO.File]::ReadAllBytes($src)
$diff = 0; $first = -1
for ($i = 0; $i -lt $origBytes.Length; $i++) {
    if ($origBytes[$i] -ne $b[$i]) { $diff++; if ($first -lt 0) { $first = $i } }
}

# 复验
$patched = Get-MapFile -Path $dst
"原值 tile({0},{1}) = 0x{2:X2}" -f 0, 0, $before
"新值 tile({0},{1}) = 0x{2:X2}" -f 0, 0, $patched.Grid[0].Tile
"差异字节数 = {0}（首个 @0x{1:X}）" -f $diff, $first
"闭合复验: size={0}, 9+5n={1}, w*h={2}, n={3}, tail={4}" -f `
    $patched.Size, (9 + 5 * $patched.Records), $patched.Cells, $patched.Records, $patched.Tail
if ($patched.Grid[0].Tile -ne $newTile -or $diff -ne 1) { throw "回写验证失败" }
"OK: 单字节回写后可被同一解析器读回"

# ---- 文档体检（脚本收尾；缺 doccheck.ps1 时静默跳过）----
# 非致命：体检未通过不影响本脚本的产物与退出码。
$doccheck = Join-Path $PSScriptRoot 'doccheck.ps1'
if (Test-Path -LiteralPath $doccheck) {
    ""
    "===== 文档体检（doccheck.ps1 -Deep）====="
    & $doccheck -Deep
    if ($LASTEXITCODE -ne 0) { "!! 文档体检未通过 —— 见上方 FAIL 行；本次产物不受影响" }
}
