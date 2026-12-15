<#
.SYNOPSIS
    editor-regress.ps1 —— 编辑器回归总入口（P8 用，P1 起可用）

.DESCRIPTION
    三步，任一失败即整体失败：
      1) 构建：build\build-editor.bat（自动设置本机沙箱所需环境变量）
      2) 单元/模块测试：editor\tests\ShuiHuEdit.Tests\bin\Release\net48\ShuiHuEdit.Tests.exe
      3) 界面自检：ShuiHuEdit.exe --smoke（建壳 → 逐页导航 → 离屏渲染 PNG，不需要真实屏幕）

.PARAMETER SkipBuild
    跳过构建（直接用现有产物；调试时省时间）。

.PARAMETER SkipApp
    跳过界面自检（只改数据层/CLI 时）。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\editor-regress.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\editor-regress.ps1 -SkipBuild
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$SkipApp
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $scriptDir
$testsExe = Join-Path $repo 'editor\tests\ShuiHuEdit.Tests\bin\Release\net48\ShuiHuEdit.Tests.exe'

$results = New-Object System.Collections.ArrayList

function Add-Step([string]$name, [bool]$pass, [string]$detail) {
    [void]$results.Add([pscustomobject]@{ Name = $name; Pass = $pass; Detail = $detail })
    $color = if ($pass) { 'Green' } else { 'Red' }
    Write-Host ("  {0}  {1}  {2}" -f $(if ($pass) { 'PASS' } else { 'FAIL' }), $name.PadRight(16), $detail) -ForegroundColor $color
}

Write-Host '=== editor-regress ==='
Write-Host "  repo = $repo"

# ---------------------------------------------------------------- 1. build
if (-not $SkipBuild) {
    $bat = Join-Path $repo 'build\build-editor.bat'
    if (-not (Test-Path -LiteralPath $bat)) { Add-Step 'build' $false "缺少 $bat"; }
    else {
        $out = & $bat 2>&1 | Out-String
        $ok = ($LASTEXITCODE -eq 0)
        $tail = (($out -split "`r?`n") | Where-Object { $_ -match '警告|错误|已成功|error|warning' } | Select-Object -Last 2) -join ' / '
        Add-Step 'build' $ok $tail
        if (-not $ok) { Write-Host $out }
    }
}

# ---------------------------------------------------------------- 2. tests
if (-not (Test-Path -LiteralPath $testsExe)) {
    Add-Step 'tests' $false "缺少 $testsExe（先构建）"
} else {
    $out = & $testsExe 2>&1 | Out-String
    $ok = ($LASTEXITCODE -eq 0)
    $summary = (($out -split "`r?`n") | Where-Object { $_ -match '套件 .* 个，断言' } | Select-Object -Last 1)
    Add-Step 'tests' $ok $summary
    if (-not $ok) { Write-Host $out }
}

# ---------------------------------------------------------------- 3. 界面自检（--smoke）
if (-not $SkipApp) {
    $appExe = Join-Path $repo 'editor\src\ShuiHuEdit.App\bin\Release\net48\ShuiHuEdit.exe'
    if (-not (Test-Path -LiteralPath $appExe)) {
        Add-Step 'app-smoke' $false "缺少 $appExe（先构建）"
    }
    else {
        $png = Join-Path $repo 'out\tmp\app-smoke\regress.png'
        $log = Join-Path $repo 'out\tmp\app-smoke\smoke.log'
        New-Item -ItemType Directory -Force -Path (Split-Path $png) | Out-Null
        $args = @('--smoke', '--page', '存档', '--out', $png)
        $gameDir = Join-Path $repo 'out\game'
        if (Test-Path -LiteralPath $gameDir) { $args += @('--game', $gameDir) }

        # 用 .NET Process API（Start-Process -Wait -PassThru 对本机 WPF 进程偶发不返回）
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $appExe
        $psi.Arguments = ($args | ForEach-Object { if ($_ -match '[\s"]') { '"' + $_ + '"' } else { $_ } }) -join ' '
        $psi.WorkingDirectory = Split-Path $appExe
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
        $psi.StandardErrorEncoding = [Text.Encoding]::UTF8
        $proc = [System.Diagnostics.Process]::Start($psi)
        $null = $proc.StandardOutput.ReadToEndAsync()
        $null = $proc.StandardError.ReadToEndAsync()
        if (-not $proc.WaitForExit(120000)) {
            try { $proc.Kill() } catch { }
            Add-Step 'app-smoke' $false '界面自检超时（120s 未退出）'
        }
        else {
            $text = if (Test-Path -LiteralPath $log) { [IO.File]::ReadAllText($log, [Text.Encoding]::UTF8) } else { '' }
            $pages = ([regex]::Matches($text, 'page OK')).Count
            $ok = ($proc.ExitCode -eq 0) -and ($text -match 'SMOKE: PASS')
            $pngNote = if (Test-Path -LiteralPath $png) { "截图 $([math]::Round((Get-Item $png).Length / 1KB, 1)) KB" } else { '无截图' }
            Add-Step 'app-smoke' $ok ("页面 $pages 个 / exit=$($proc.ExitCode) / $pngNote")
            if (-not $ok) { Write-Host $text }
        }
    }
}

# ---------------------------------------------------------------- 汇总
$failed = @($results | Where-Object { -not $_.Pass })
Write-Host ''
Write-Host '-----------------------------------------------'
if ($failed.Count -eq 0) {
    Write-Host ("editor-regress: PASS（{0} 步全绿）" -f $results.Count) -ForegroundColor Green
    exit 0
}
Write-Host ("editor-regress: FAIL（{0}/{1} 步失败）" -f $failed.Count, $results.Count) -ForegroundColor Red
exit 1
