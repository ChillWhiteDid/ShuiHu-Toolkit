<#
  make-release.ps1 - 生成「开箱即用」便携包（zip + SHA256SUMS）

  做什么：
    1) 定位 gcc（SHU_GCC -> PATH -> 仓库同级 tools\mingw）并构建 bin\ShuiHuDDraw.dll + bin\shuihu-hook.dll
    2) 校验 DLL（存在 / 体积 / 导出 DllGetClassObject、DllCanUnloadNow、ShuiHuHook_Init）
    2b) 构建编辑器（build\build-editor.bat）并校验 ShuiHuEdit.exe + ShuiHuEdit.Core.dll
    3) 组装 dist\staging\ShuiHu-Win11-Layer-v<版本>\（中间层 + 可选逻辑层 + 编辑器 + 启动脚本 + 文档）
    4) 压缩成 dist\ShuiHu-Win11-Layer-v<版本>.zip
    5) 生成 dist\SHA256SUMS.txt（zip + 中间层/逻辑层 DLL + 编辑器）

  用法：
    powershell -NoProfile -ExecutionPolicy Bypass -File dist\make-release.ps1 -Version 1.0
    powershell ... -File dist\make-release.ps1 -Version 1.0 -SkipBuild     # 用现有 DLL，不重新编译

  产物（均被 .gitignore 忽略）：
    dist\staging\<包名>\        组装目录
    dist\<包名>.zip             发布附件
    dist\SHA256SUMS.txt         校验和
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$distDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root    = Split-Path -Parent $distDir
$pkgName = "ShuiHu-Win11-Layer-v$Version"
$stagingRoot = Join-Path $distDir 'staging'
$pkg     = Join-Path $stagingRoot $pkgName
$zipPath = Join-Path $distDir ("$pkgName.zip")
$sumPath = Join-Path $distDir 'SHA256SUMS.txt'
$dll     = Join-Path $root 'bin\ShuiHuDDraw.dll'
$hook    = Join-Path $root 'bin\shuihu-hook.dll'

function Fail([string]$msg) { Write-Host ("[FAIL] " + $msg); exit 1 }
function Step([string]$msg) { Write-Host ("== " + $msg) }

Write-Host "root   : $root"
Write-Host "dist   : $distDir"
Write-Host "package: $pkgName"
Write-Host ""

# ---------------------------------------------------------------- 1) gcc + 构建
if (-not $SkipBuild) {
    Step '定位 gcc'
    $gcc = ''
    if ($env:SHU_GCC) { $gcc = $env:SHU_GCC }
    if (-not $gcc) {
        $c = Get-Command gcc.exe -ErrorAction SilentlyContinue
        if ($c) { $gcc = $c.Source }
    }
    if (-not $gcc) {
        $sib = Join-Path $root '..\..\..\tools\mingw\mingw32\bin\gcc.exe'
        if (Test-Path -LiteralPath $sib) { $gcc = (Resolve-Path -LiteralPath $sib).Path }
    }
    if (-not $gcc) { Fail '找不到 gcc.exe（设 SHU_GCC 或放进 PATH，见 README §0.1）' }
    Write-Host ("gcc    : $gcc")
    $gccVer = (& $gcc --version 2>&1 | Select-Object -First 1)
    Write-Host ("         $gccVer")
    $env:SHU_GCC = $gcc

    Step '构建中间层 (build\build-shim.bat)'
    & cmd /c "`"$(Join-Path $root 'build\build-shim.bat')`""
    if ($LASTEXITCODE -ne 0) { Fail "build-shim.bat 失败（exit $LASTEXITCODE）" }

    Step '构建逻辑层 (build\build-hook.bat)'
    & cmd /c "`"$(Join-Path $root 'build\build-hook.bat')`""
    if ($LASTEXITCODE -ne 0) { Fail "build-hook.bat 失败（exit $LASTEXITCODE）" }

    Step '构建编辑器 (build\build-editor.bat)'
    & cmd /c "`"$(Join-Path $root 'build\build-editor.bat')`""
    if ($LASTEXITCODE -ne 0) { Fail "build-editor.bat 失败（exit $LASTEXITCODE）" }
} else {
    Write-Host '（-SkipBuild：跳过构建，使用现有 DLL）'
    # 即使跳过构建也尽量记录 gcc 版本，便于追溯现有 DLL 的来源
    $gccProbe = ''
    if ($env:SHU_GCC) { $gccProbe = $env:SHU_GCC }
    if (-not $gccProbe) { $gc = Get-Command gcc.exe -ErrorAction SilentlyContinue; if ($gc) { $gccProbe = $gc.Source } }
    if (-not $gccProbe) { $sib2 = Join-Path $root '..\..\..\tools\mingw\mingw32\bin\gcc.exe'; if (Test-Path -LiteralPath $sib2) { $gccProbe = $sib2 } }
    if ($gccProbe) { $gccVer = ((& $gccProbe --version 2>&1 | Select-Object -First 1) + '  (from existing DLL, -SkipBuild)') }
    else { $gccVer = 'unknown (-SkipBuild)' }
}

# ---------------------------------------------------------------- 2) 校验 DLL
Step '校验 DLL'
if (-not (Test-Path -LiteralPath $dll)) { Fail "DLL 不存在: $dll" }
$dllInfo = Get-Item -LiteralPath $dll
if ($dllInfo.Length -lt 100KB) { Fail ("DLL 体积异常: " + $dllInfo.Length + ' B') }
Write-Host ("DLL    : $($dllInfo.FullName)  $($dllInfo.Length) B")

$objdump = Join-Path $root '..\..\..\tools\mingw\mingw32\bin\objdump.exe'
if (Test-Path -LiteralPath $objdump) {
    $dump = (& $objdump -p $dll 2>&1 | Out-String)
    foreach ($sym in @('DllGetClassObject', 'DllCanUnloadNow')) {
        if ($dump -notmatch [regex]::Escape($sym)) { Fail "DLL 导出表缺少 $sym" }
    }
    Write-Host 'exports: DllGetClassObject / DllCanUnloadNow  OK'
} else {
    Write-Host 'WARN   : 没找到 objdump，跳过导出表校验'
}
$dllHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
Write-Host ("sha256 : $dllHash")

# ---------------------------------------------------------------- 2a) 校验逻辑层
Step '校验逻辑层 DLL'
if (-not (Test-Path -LiteralPath $hook)) { Fail "逻辑层 DLL 不存在: $hook" }
$hookInfo = Get-Item -LiteralPath $hook
if ($hookInfo.Length -lt 100KB) { Fail ("逻辑层 DLL 体积异常: " + $hookInfo.Length + ' B') }
Write-Host ("hook   : $($hookInfo.FullName)  $($hookInfo.Length) B")
if (Test-Path -LiteralPath $objdump) {
    $hookDump = (& $objdump -p $hook 2>&1 | Out-String)
    if ($hookDump -notmatch 'ShuiHuHook_Init') { Fail '逻辑层 DLL 导出表缺少 ShuiHuHook_Init' }
    Write-Host 'exports: ShuiHuHook_Init  OK'
} else {
    Write-Host 'WARN   : 没找到 objdump，跳过逻辑层导出表校验'
}
$hookHash = (Get-FileHash -LiteralPath $hook -Algorithm SHA256).Hash
Write-Host ("hook sha256 : $hookHash")

# ---------------------------------------------------------------- 2b) 校验编辑器产物
Step '校验编辑器产物'
$editorOut = Join-Path $root 'editor\src\ShuiHuEdit.App\bin\Release\net48'
$editorExe = Join-Path $editorOut 'ShuiHuEdit.exe'
$editorCore = Join-Path $editorOut 'ShuiHuEdit.Core.dll'
if (-not (Test-Path -LiteralPath $editorExe))  { Fail "编辑器 exe 不存在: $editorExe（先跑 build\build-editor.bat）" }
if (-not (Test-Path -LiteralPath $editorCore)) { Fail "编辑器 Core.dll 不存在: $editorCore" }
$editorExeInfo = Get-Item -LiteralPath $editorExe
$editorCoreInfo = Get-Item -LiteralPath $editorCore
if ($editorExeInfo.Length -lt 50KB) { Fail ("编辑器 exe 体积异常: " + $editorExeInfo.Length + ' B') }
Write-Host ("editor : $($editorExeInfo.Name)  $($editorExeInfo.Length) B")
Write-Host ("core   : $($editorCoreInfo.Name)  $($editorCoreInfo.Length) B")
$editorExeHash = (Get-FileHash -LiteralPath $editorExe -Algorithm SHA256).Hash
$editorCoreHash = (Get-FileHash -LiteralPath $editorCore -Algorithm SHA256).Hash
Write-Host ("editor sha256 : $editorExeHash")

# ---------------------------------------------------------------- 3) 组装
Step '组装便携包目录'
if (Test-Path -LiteralPath $pkg) {
    Write-Host ("  remove: $pkg")
    Remove-Item -LiteralPath $pkg -Recurse -Force
}
New-Item -ItemType Directory -Path $pkg -Force | Out-Null
foreach ($d in @('bin', 'game', 'doc', 'editor')) { New-Item -ItemType Directory -Path (Join-Path $pkg $d) -Force | Out-Null }

# (源路径, 包内相对路径)
$files = @(
    @{ src = 'bin\ShuiHuDDraw.dll';        dst = 'bin\ShuiHuDDraw.dll' },
    @{ src = 'bin\shuihu-hook.dll';        dst = 'bin\shuihu-hook.dll' },
    @{ src = 'bin\shim.ini';               dst = 'bin\shim.ini' },
    @{ src = 'tools\install.ps1';          dst = 'install.ps1' },
    @{ src = 'tools\uninstall.ps1';        dst = 'uninstall.ps1' },
    @{ src = 'tools\start-game.ps1';       dst = 'start-game.ps1' },
    @{ src = 'dist\wrap\install.bat';      dst = 'install.bat' },
    @{ src = 'dist\wrap\uninstall.bat';    dst = 'uninstall.bat' },
    @{ src = 'dist\wrap\start-game.bat';   dst = 'start-game.bat' },
    @{ src = 'doc\shim\使用说明.md';       dst = '使用说明.md' },
    @{ src = 'README.md';                  dst = 'README.md' },
    @{ src = 'LICENSE';                    dst = 'LICENSE' },
    @{ src = 'doc\shim\中间层说明.md';     dst = 'doc\中间层说明.md' },
    @{ src = 'doc\shim\BGM与F11验收证据.md'; dst = 'doc\BGM与F11验收证据.md' },
    @{ src = 'doc\shim\使用说明.md';       dst = 'doc\使用说明.md' },
    @{ src = 'editor\src\ShuiHuEdit.App\bin\Release\net48\ShuiHuEdit.exe';      dst = 'editor\ShuiHuEdit.exe' },
    @{ src = 'editor\src\ShuiHuEdit.App\bin\Release\net48\ShuiHuEdit.Core.dll'; dst = 'editor\ShuiHuEdit.Core.dll' },
    @{ src = 'tools\start-editor.ps1';     dst = 'start-editor.ps1' },
    @{ src = 'dist\wrap\start-editor.bat'; dst = 'start-editor.bat' },
    @{ src = 'doc\editor\使用说明.md';     dst = 'doc\编辑器使用说明.md' },
    @{ src = 'doc\shim\逻辑层调试接口.md'; dst = 'doc\逻辑层调试接口.md' },
    @{ src = 'doc\shim\逻辑层关卡包格式.md'; dst = 'doc\逻辑层关卡包格式.md' },
    @{ src = 'doc\shim\逻辑层技能覆盖格式.md'; dst = 'doc\逻辑层技能覆盖格式.md' },
    @{ src = 'doc\shim\逻辑层资源格式.md'; dst = 'doc\逻辑层资源格式.md' },
    @{ src = 'doc\shim\扩展特效包格式.md'; dst = 'doc\扩展特效包格式.md' }
)
foreach ($f in $files) {
    $src = Join-Path $root $f.src
    if (-not (Test-Path -LiteralPath $src)) { Fail "缺少源文件: $src" }
    $dst = Join-Path $pkg $f.dst
    $dstDir = Split-Path -Parent $dst
    if (-not (Test-Path -LiteralPath $dstDir)) { New-Item -ItemType Directory -Path $dstDir -Force | Out-Null }
    Copy-Item -LiteralPath $src -Destination $dst -Force
    Write-Host ("  + " + $f.dst)
}

# 空 game 目录说明
$gameReadme = Join-Path $pkg 'game\README.txt'
$txt = @'
把《水浒传之梁山好汉》原版游戏文件全部复制到本目录。

放置后应能看到：
  game\ShuiHu.exe           （或 ShuiHu_org.exe / ShuiHu.org）
  game\Data\
  game\Map\
  game\Save\
  ...

音乐（可选）：复制到 game\Music\
  CD 镜像  CD1.cue + CD1.bin      （优先，音质最好）
  或 MP3   Track02.mp3 ... Track24.mp3
两者都没有也不影响游戏运行，只是没有背景音乐。

注意：游戏本体与音乐版权归原权利人所有，不随本包分发。
'@
[IO.File]::WriteAllText($gameReadme, ($txt -replace "`r?`n", "`r`n"), (New-Object Text.UTF8Encoding($true)))

# VERSION / build-info
[IO.File]::WriteAllText((Join-Path $pkg 'VERSION.txt'),
    ("ShuiHu-Win11-Layer v$Version`r`n"), (New-Object Text.UTF8Encoding($true)))

$info = @(
    "ShuiHu-Win11-Layer v$Version",
    ("packed : " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')),
    ("gcc    : " + $gccVer),
    ("dll    : bin\ShuiHuDDraw.dll  $($dllInfo.Length) B"),
    ("sha256 : " + $dllHash),
    ("hook   : bin\shuihu-hook.dll  $($hookInfo.Length) B"),
    ("hook sha256 : " + $hookHash),
    ("editor : editor\ShuiHuEdit.exe  $($editorExeInfo.Length) B  sha256 " + $editorExeHash),
    ("editor : editor\ShuiHuEdit.Core.dll  $($editorCoreInfo.Length) B  sha256 " + $editorCoreHash)
)
[IO.File]::WriteAllText((Join-Path $pkg 'build-info.txt'),
    (($info -join "`r`n") + "`r`n"), (New-Object Text.UTF8Encoding($true)))
Write-Host '  + VERSION.txt / build-info.txt'

# ---------------------------------------------------------------- 3b) 隐私门禁
Step '隐私扫描 (tools\check-privacy.ps1 -BuildOutputs)'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\check-privacy.ps1') -BuildOutputs
if ($LASTEXITCODE -ne 0) { Fail '隐私扫描失败：禁止打包/发布（见上方 FAIL 项）' }

# ---------------------------------------------------------------- 4) 压缩
Step '压缩 zip'
if (Test-Path -LiteralPath $zipPath) {
    Write-Host ("  remove: $zipPath")
    Remove-Item -LiteralPath $zipPath -Force
}
Compress-Archive -Path $pkg -DestinationPath $zipPath -CompressionLevel Optimal
if (-not (Test-Path -LiteralPath $zipPath)) { Fail "zip 未生成: $zipPath" }
$zipInfo = Get-Item -LiteralPath $zipPath
Write-Host ("zip    : $($zipInfo.FullName)  {0:N1} KB" -f ($zipInfo.Length / 1KB))

# ---------------------------------------------------------------- 5) 校验和
Step '生成 SHA256SUMS.txt'
$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
$lines = @(
    ("$zipHash  $pkgName.zip"),
    ("$dllHash  bin/ShuiHuDDraw.dll"),
    ("$hookHash  bin/shuihu-hook.dll"),
    ("$editorExeHash  editor/ShuiHuEdit.exe"),
    ("$editorCoreHash  editor/ShuiHuEdit.Core.dll")
)
[IO.File]::WriteAllText($sumPath, (($lines -join "`r`n") + "`r`n"), (New-Object Text.ASCIIEncoding))
Write-Host ("sums   : $sumPath")

# ---------------------------------------------------------------- 汇总
Write-Host ''
Write-Host '================ 打包完成 ================'
Write-Host ("包名   : $pkgName")
Write-Host ("目录   : $pkg")
Write-Host ("zip    : $zipPath  ({0:N1} KB)" -f ($zipInfo.Length / 1KB))
Write-Host ("SHA256 : $zipHash")
Write-Host ''
Write-Host '启动方式：'
Write-Host '  跑游戏   : start-game.bat'
Write-Host '  改存档   : start-editor.bat'
Write-Host ''
Write-Host '包内文件：'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$za = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $za.Entries | Sort-Object FullName | ForEach-Object {
        Write-Host ('  {0,10:N0}  {1}' -f $_.Length, $_.FullName)
    }
} finally { $za.Dispose() }
Write-Host ''
Write-Host '下一步：解压到干净目录实测（见 doc\shim\发布流程.md §3 自检清单），然后打 tag 推送。'
exit 0
