<#
  uninstall.ps1 - 删除 install.ps1 写入的 HKCU CLSID 覆盖，恢复系统 ddraw.dll。

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\uninstall.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$CLSID = '{D7B70EE0-4340-11CF-B063-0020AFC2CD35}'
# 32 位进程查询的是 32 位注册表视图，install 写的是 Wow6432Node；两处都清，避免残留
$keyRoot  = "HKCU\Software\Classes\Wow6432Node\CLSID\$CLSID"
$keyRoot64 = "HKCU\Software\Classes\CLSID\$CLSID"

function RegQuery([string]$k) {
    $lines = & cmd /c "reg query `"$k`" 2>nul"
    return @{ Code = $LASTEXITCODE; Lines = @($lines) }
}

$r = RegQuery "$keyRoot\InprocServer32"
$r64 = RegQuery "$keyRoot64\InprocServer32"
if ($r.Code -ne 0 -and $r64.Code -ne 0) {
    Write-Host "本来就未注册（HKCU 无 CLSID_DirectDraw 覆盖），无需删除。"
    exit 0
}
Write-Host "当前注册："
$r.Lines | Where-Object { $_ -match 'REG_' } | ForEach-Object { Write-Host ("  [Wow6432Node] " + $_.Trim()) }
$r64.Lines | Where-Object { $_ -match 'REG_' } | ForEach-Object { Write-Host ("  [64bit view]  " + $_.Trim()) }

if ($r.Code -eq 0) {
    & cmd /c "reg delete `"$keyRoot`" /f >nul 2>nul"
    if ($LASTEXITCODE -ne 0) { Write-Host "FAILED: reg delete (Wow6432Node)"; exit 3 }
}
if ($r64.Code -eq 0) {
    & cmd /c "reg delete `"$keyRoot64`" /f >nul 2>nul"
    if ($LASTEXITCODE -ne 0) { Write-Host "FAILED: reg delete (64bit view)"; exit 3 }
}

if ((RegQuery "$keyRoot\InprocServer32").Code -eq 0) { Write-Host "WARN: Wow6432Node 键仍存在"; exit 4 }
if ((RegQuery "$keyRoot64\InprocServer32").Code -eq 0) { Write-Host "WARN: 64bit 键仍存在"; exit 4 }
Write-Host "uninstalled: HKCU\Software\Classes\Wow6432Node\CLSID\$CLSID 已删除，系统 ddraw.dll 恢复"
exit 0