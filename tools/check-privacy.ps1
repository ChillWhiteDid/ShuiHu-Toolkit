<#
  check-privacy.ps1 - 隐私与仓库卫生门禁（本地钩子 / CI / 构建 / 打包共用）。

  默认扫描 git 已跟踪文件；-Staged 只扫描暂存区（pre-commit）；
  -BuildOutputs 扫描 Release 构建输出、中间层 DLL 与 dist\staging（构建/打包门禁）；
  -UpdateImageAllowlist 在人工审阅图片后重新生成 .privacy/image-allowlist.json。

  硬性拦截：
    - 本机用户目录绝对路径（Windows / macOS / Linux）与当前系统用户名
    - 常见个人邮箱与常见 Secret 格式
    - 禁止入库的产物扩展名、忽略目录
    - 图片必须登记在 allowlist 且 SHA-256 一致（防止截图悄悄变化）

  退出码：0 = 通过；1 = 有违规；2 = 脚本/参数错误。
#>
[CmdletBinding()]
param(
    [switch]$Staged,
    [switch]$BuildOutputs,
    [switch]$UpdateImageAllowlist,
    [string[]]$BannedTokens = @()
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$AllowlistRel = '.privacy/image-allowlist.json'
$AllowlistPath = [IO.Path]::Combine($RepoRoot, '.privacy', 'image-allowlist.json')

$modes = 0
if ($Staged) { $modes++ }
if ($BuildOutputs) { $modes++ }
if ($UpdateImageAllowlist) { $modes++ }
if ($modes -gt 1) {
    Write-Host 'FAIL  参数互斥：-Staged / -BuildOutputs / -UpdateImageAllowlist 只能选一个'
    exit 2
}

$ImageExts = @('.png', '.jpg', '.jpeg', '.gif', '.webp', '.bmp', '.ico')
$BannedExtensions = @('.exe', '.dll', '.pdb', '.zip', '.7z', '.rar', '.msi', '.cab', '.nupkg', '.log', '.tmp', '.bak', '.user', '.swp', '.swo')

$PathRules = @(
    @{ Name = '忽略目录 out/tmp';      Regex = '(?i)(^|/)out/tmp/' },
    @{ Name = '忽略目录 out/game';     Regex = '(?i)(^|/)out/game/' },
    @{ Name = '忽略目录 out/backup';   Regex = '(?i)(^|/)out/backup/' },
    @{ Name = '忽略目录 bin/dump';     Regex = '(?i)(^|/)bin/dump/' },
    @{ Name = '忽略目录 dist/staging'; Regex = '(?i)(^|/)dist/staging/' },
    @{ Name = '编辑器构建产物';        Regex = '(?i)(^|/)editor/(.*/)?(bin|obj)/' },
    @{ Name = '探针输出';              Regex = '(?i)(^|/)shim/probe/out/' },
    @{ Name = 'IDE/本地目录';          Regex = '(?i)(^|/)\.(vs|vscode|idea)/' },
    @{ Name = 'node_modules';          Regex = '(?i)(^|/)node_modules/' }
)

# 说明：模式本身不得写成真正可命中的本机路径示例；文档统一使用 %USERPROFILE% 或 <repo>。
$ContentRules = @(
    @{ Name = '本机用户目录绝对路径'; Regex = '[A-Za-z]:[\\/]+Users[\\/]+[^\\/\s"''<>|]+' },
    @{ Name = '旧版用户目录绝对路径'; Regex = '[A-Za-z]:[\\/]+Documents and Settings[\\/]+[^\\/\s"''<>|]+' },
    @{ Name = 'POSIX 用户主目录绝对路径'; Regex = '(?<![:/])/(?:Users|home)/[A-Za-z0-9._-]+' },
    @{ Name = '个人邮箱'; Regex = '[A-Za-z0-9._%+-]+@(?:outlook|gmail|hotmail|qq|163|126|foxmail|icloud|yahoo)\.com' },
    @{ Name = 'GitHub token'; Regex = '(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}' },
    @{ Name = 'GitHub fine-grained token'; Regex = 'github_pat_[A-Za-z0-9_]{20,}' },
    @{ Name = 'AWS access key'; Regex = 'AKIA[0-9A-Z]{16}' },
    @{ Name = 'PEM 私钥'; Regex = '-----BEGIN (?:RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----' },
    @{ Name = 'Slack token'; Regex = 'xox[baprs]-[A-Za-z0-9-]{10,}' }
)

$ContentRegexes = @()
foreach ($r in $ContentRules) {
    $ContentRegexes += [pscustomobject]@{ Name = $r.Name; Rx = [regex]::new($r.Regex, [Text.RegularExpressions.RegexOptions]::IgnoreCase) }
}
$PathRegexes = @()
foreach ($r in $PathRules) {
    $PathRegexes += [pscustomobject]@{ Name = $r.Name; Rx = [regex]::new($r.Regex, [Text.RegularExpressions.RegexOptions]::IgnoreCase) }
}

# 当前系统用户名（不写入仓库）也作为禁用词；跳过常见 CI/系统账号。
$Tokens = New-Object System.Collections.Generic.List[string]
$skipTokens = @('runner', 'runneradmin', 'user', 'admin', 'root', 'ubuntu', 'github', 'actions', 'vagrant', 'azureuser', 'codespace', 'build', 'test', 'guest')
foreach ($v in @($BannedTokens) + @($env:USERNAME) + @($env:USER)) {
    if ([string]::IsNullOrWhiteSpace($v)) { continue }
    $t = $v.Trim()
    if ($t.Length -lt 3) { continue }
    if ($skipTokens -contains $t.ToLowerInvariant()) { continue }
    if (-not $Tokens.Contains($t)) { $Tokens.Add($t) }
}
$TokenRegexes = @()
foreach ($t in $Tokens) {
    $TokenRegexes += [pscustomobject]@{ Name = ('本机用户名 ' + $t); Rx = [regex]::new('(?i)(?<![A-Za-z0-9_])' + [regex]::Escape($t) + '(?![A-Za-z0-9_])') }
}

$Latin1 = [Text.Encoding]::GetEncoding(28591)

function Get-GitFileList {
    param([string[]]$GitArgs)
    $out = & git -C $RepoRoot -c core.quotepath=false @GitArgs 2>$null
    if ($LASTEXITCODE -ne 0) { throw ('git 失败: ' + ($GitArgs -join ' ')) }
    return @($out | Where-Object { $_ -ne $null -and $_.ToString().Trim().Length -gt 0 })
}

function Get-FullPath([string]$Rel) {
    return [IO.Path]::Combine($RepoRoot, ($Rel -replace '/', [IO.Path]::DirectorySeparatorChar))
}

function Get-Sha256Hex([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash($Bytes)
        return ([BitConverter]::ToString($hash) -replace '-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

function Get-ImageAllowlist {
    param([switch]$FromIndex)
    $txt = $null
    if ($FromIndex) {
        $txt = & git -C $RepoRoot show (':' + $AllowlistRel) 2>$null
        if ($LASTEXITCODE -ne 0) { return @{} }
    } elseif (Test-Path -LiteralPath $AllowlistPath) {
        $txt = [IO.File]::ReadAllText($AllowlistPath)
    }
    if ([string]::IsNullOrWhiteSpace($txt)) { return @{} }
    $obj = $txt | ConvertFrom-Json
    $map = @{}
    if ($obj -and $obj.images) {
        foreach ($p in $obj.images.PSObject.Properties) { $map[$p.Name] = [string]$p.Value }
    }
    return $map
}

function Get-ContentViolations([byte[]]$Bytes) {
    $reasons = New-Object System.Collections.Generic.List[string]
    $latin1 = $Latin1.GetString($Bytes)
    $unicode = [Text.Encoding]::Unicode.GetString($Bytes)
    foreach ($r in $ContentRegexes) {
        if ($r.Rx.IsMatch($latin1) -or $r.Rx.IsMatch($unicode)) { $reasons.Add($r.Name) }
    }
    foreach ($r in $TokenRegexes) {
        if ($r.Rx.IsMatch($latin1) -or $r.Rx.IsMatch($unicode)) { $reasons.Add($r.Name) }
    }
    return @($reasons)
}

function Get-ImageAllowlistJson {
    $tracked = Get-GitFileList -GitArgs @('ls-files')
    $images = @($tracked | Where-Object { $ImageExts -contains [IO.Path]::GetExtension($_).ToLowerInvariant() } | Sort-Object)
    if ($images.Count -eq 0) { throw '没有找到已跟踪图片' }
    $map = [ordered]@{}
    foreach ($rel in $images) {
        $bytes = [IO.File]::ReadAllBytes((Get-FullPath $rel))
        $map[$rel] = Get-Sha256Hex $bytes
    }
    $obj = [ordered]@{
        schema = 1
        note   = '所有被跟踪图片的 SHA-256。更新图片前必须人工审阅；随后运行 tools/check-privacy.ps1 -UpdateImageAllowlist 并一并提交本文件。'
        images = $map
    }
    return ($obj | ConvertTo-Json -Depth 5)
}

# ---------------------------------------------------------------- 更新图片 allowlist
if ($UpdateImageAllowlist) {
    $json = Get-ImageAllowlistJson
    $dir = [IO.Path]::GetDirectoryName($AllowlistPath)
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [IO.File]::WriteAllText($AllowlistPath, ($json + "`n"), (New-Object Text.UTF8Encoding($false)))
    Write-Host ('allowlist: ' + $AllowlistRel)
    Write-Host '已更新；请确认每张图片已人工审阅（尤其 UI 截图不得出现本机路径/用户名），并提交本文件。'
    exit 0
}

$failures = New-Object System.Collections.Generic.List[string]
$scanned = 0
$images = 0

# ---------------------------------------------------------------- 构建/打包产物模式
if ($BuildOutputs) {
    $outs = New-Object System.Collections.Generic.List[string]
    foreach ($pattern in @('editor/src/*/bin/Release/net48', 'editor/tests/*/bin/Release/net48', 'dist/staging')) {
        $dirs = @(Get-ChildItem -Path ([IO.Path]::Combine($RepoRoot, $pattern)) -Directory -ErrorAction SilentlyContinue)
        foreach ($d in $dirs) {
            Get-ChildItem -LiteralPath $d.FullName -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object { $outs.Add($_.FullName) }
        }
    }
    foreach ($rel in @('bin/ShuiHuDDraw.dll', 'shim/probe/probe.exe')) {
        $p = Get-FullPath $rel
        if (Test-Path -LiteralPath $p) { $outs.Add($p) }
    }
    $outs = @($outs | Sort-Object -Unique)
    if ($outs.Count -eq 0) {
        $failures.Add('未找到任何 Release 构建产物（先运行 build\build-editor.bat）')
    }
    foreach ($full in $outs) {
        $ext = [IO.Path]::GetExtension($full).ToLowerInvariant()
        $rel = $full
        if ($full.StartsWith($RepoRoot, [StringComparison]::OrdinalIgnoreCase)) { $rel = $full.Substring($RepoRoot.Length).TrimStart('\', '/') }
        # 打包内容（dist/staging）全量扫描；编辑器/测试 bin 只扫会随包发布的二进制与配置，
        # 不扫 ShuiHuEdit.ini 等本机运行态文件（它们不入包，也不应被当作发布物）。
        $inStaging = ($rel -replace '\\', '/') -match '(^|/)dist/staging/'
        if (-not $inStaging -and @('.exe', '.dll', '.config', '.pdb') -notcontains $ext) { continue }
        $scanned++
        if ($ext -eq '.pdb') { $failures.Add($rel + ': Release 产物不应包含 PDB') }
        $bytes = [IO.File]::ReadAllBytes($full)
        foreach ($reason in (Get-ContentViolations $bytes)) { $failures.Add($rel + ': ' + $reason) }
    }
} else {
    # ------------------------------------------------------------ 跟踪/暂存文件模式
    $isStaged = [bool]$Staged
    if ($isStaged) {
        $files = Get-GitFileList -GitArgs @('diff', '--cached', '--name-only', '--diff-filter=ACMR')
        $allow = Get-ImageAllowlist -FromIndex
    } else {
        $files = Get-GitFileList -GitArgs @('ls-files')
        $allow = Get-ImageAllowlist
    }
    if ($files.Count -eq 0) {
        Write-Host ''
        Write-Host ('PRIVACY: PASS（暂存区，0 个文件）') -ForegroundColor Green
        exit 0
    }
    $allowSeen = @{}

    foreach ($rel in $files) {
        $scanned++
        $full = Get-FullPath $rel
        if (-not (Test-Path -LiteralPath $full)) { $failures.Add($rel + ': 文件不存在'); continue }
        $ext = [IO.Path]::GetExtension($rel).ToLowerInvariant()

        foreach ($r in $PathRegexes) {
            if ($r.Rx.IsMatch($rel)) { $failures.Add($rel + ': ' + $r.Name) }
        }
        if ($BannedExtensions -contains $ext) {
            $failures.Add($rel + ': 禁止入库的产物类型 ' + $ext + '（应走 Release / 本地构建）')
        }

        $bytes = [IO.File]::ReadAllBytes($full)
        foreach ($reason in (Get-ContentViolations $bytes)) { $failures.Add($rel + ': ' + $reason) }

        if ($ImageExts -contains $ext) {
            $images++
            $hash = Get-Sha256Hex $bytes
            if (-not $allow.ContainsKey($rel)) {
                $failures.Add($rel + ': 图片未登记在 allowlist（人工审阅后运行 -UpdateImageAllowlist）')
            } elseif ($allow[$rel] -ne $hash) {
                $failures.Add($rel + ': 图片 hash 与 allowlist 不一致（需人工审阅并更新 allowlist）')
            } else {
                $allowSeen[$rel] = $true
            }
        }
    }
    if (-not $isStaged) {
        foreach ($k in $allow.Keys) {
            if (-not $allowSeen.ContainsKey($k)) {
                Write-Host ('WARN  allowlist 中的图片已不在跟踪范围（请确认已删除后同步 allowlist）: ' + $k)
            }
        }
    }
}

Write-Host ''
foreach ($f in $failures) { Write-Host ('FAIL  ' + $f) -ForegroundColor Red }
if ($failures.Count -gt 0) {
    Write-Host ('PRIVACY: FAIL（' + $failures.Count + ' 项，扫描 ' + $scanned + ' 个文件，图片 ' + $images + ' 张）') -ForegroundColor Red
    exit 1
}
$modeLabel = if ($BuildOutputs) { '构建产物' } elseif ($Staged) { '暂存区' } else { '已跟踪文件' }
Write-Host ('PRIVACY: PASS（' + $modeLabel + '，' + $scanned + ' 个文件，图片 ' + $images + ' 张）') -ForegroundColor Green
exit 0
