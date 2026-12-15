# demo-patch-goods.ps1 — 回写验证：改一处数值 → 重新解析确认
# 只在 ShuiHu-Re\out\ 内操作，绝不写回游戏目录。
# 运行: powershell -NoProfile -ExecutionPolicy Bypass -File .\demo-patch-goods.ps1
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'shuihu-fmt.ps1')

$src = Join-Path $PSScriptRoot '..\ShuiHu\Data\GOODS.DAT'
$dstDir = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force -Path $dstDir | Out-Null
$dst = Join-Path $dstDir 'GOODS.PATCHED.DAT'
Copy-Item -LiteralPath $src -Destination $dst -Force

$head = 11
$stride = 198
$recIndex = 0            # 皮手套（攻击力 7）
$atkOff = $head + $recIndex * $stride + 76

$bytes = [IO.File]::ReadAllBytes($dst)
$old = [BitConverter]::ToUInt16($bytes, $atkOff)
$bytes[$atkOff] = 99
$bytes[$atkOff + 1] = 0
[IO.File]::WriteAllBytes($dst, $bytes)

$after = Get-GoodsRecords -Path $dst
"记录 {0}  '{1}'" -f $recIndex, $after[$recIndex].Name
"  攻击力 {0} -> {1}   (偏移 0x{2:X})" -f $old, $after[$recIndex].Atk, $atkOff

$orig = [IO.File]::ReadAllBytes($src)
$new = [IO.File]::ReadAllBytes($dst)
$d = @()
for ($i = 0; $i -lt $orig.Length; $i++) { if ($orig[$i] -ne $new[$i]) { $d += $i } }
"  与原件差异字节数: {0}  (位置: {1})" -f $d.Count, (($d | ForEach-Object { '0x{0:X}' -f $_ }) -join ', ')
"  重解析后 200 条记录仍可读: {0}" -f ($after.Count -eq 200)

# ---- 文档体检（脚本收尾；缺 doccheck.ps1 时静默跳过）----
# 非致命：体检未通过不影响本脚本的产物与退出码。
$doccheck = Join-Path $PSScriptRoot 'doccheck.ps1'
if (Test-Path -LiteralPath $doccheck) {
    ""
    "===== 文档体检（doccheck.ps1 -Deep）====="
    & $doccheck -Deep
    if ($LASTEXITCODE -ne 0) { "!! 文档体检未通过 —— 见上方 FAIL 行；本次产物不受影响" }
}
