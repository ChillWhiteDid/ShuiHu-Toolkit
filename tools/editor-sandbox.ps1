<#
.SYNOPSIS
    editor-sandbox.ps1 —— 为并行 UI 开发创建隔离的 App 工程副本

.DESCRIPTION
    多个子代理同时改 `editor\src\ShuiHuEdit.App` 会互相踩 build（同一 obj/bin）与编译错误。
    本脚本把 App 工程复制到 `out\tmp\sandbox\<Name>\ShuiHuEdit.App\`，并把对 Core 的
    ProjectReference 换成**直接 HintPath 引用已编译的 Core.dll**（这样沙箱构建不会去碰共享的 Core obj/bin）。
    子代理在沙箱里改代码 + 构建 + 跑 --smoke；完成后只把**自己拥有的文件**拷回真实工程。

.PARAMETER Name
    沙箱名（如 a9 / a10 / a11）。

.PARAMETER Force
    沙箱已存在时先删除再重建。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\editor-sandbox.ps1 -Name a9 -Force
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Name,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $scriptDir
$src = Join-Path $repo 'editor\src\ShuiHuEdit.App'
$sandboxRoot = Join-Path $repo ("out\tmp\sandbox\" + $Name)
$dst = Join-Path $sandboxRoot 'ShuiHuEdit.App'

if (-not (Test-Path -LiteralPath $src)) { throw "App 工程不存在: $src" }

$coreDll = Join-Path $repo 'editor\src\ShuiHuEdit.Core\bin\Release\net48\ShuiHuEdit.Core.dll'
if (-not (Test-Path -LiteralPath $coreDll)) { throw "Core.dll 未构建（先跑 build\build-editor.bat）: $coreDll" }

if (Test-Path -LiteralPath $dst) {
    if (-not $Force) { throw "沙箱已存在: $dst（加 -Force 重建）" }
    Remove-Item -LiteralPath $dst -Recurse -Force
}

New-Item -ItemType Directory -Path $dst -Force | Out-Null

# 复制源码（不复制构建产物）
robocopy $src $dst /MIR /XD bin obj /NFL /NDL /NJH /NJS | Out-Null
# robocopy 成功退出码是 0..7（1 = 有文件被复制），不能让它变成脚本失败
if ($LASTEXITCODE -ge 8) { throw "robocopy 失败（退出码 $LASTEXITCODE）" }
$global:LASTEXITCODE = 0

# 重写 csproj：Core 改为直接 HintPath 引用（避免沙箱构建触碰共享 Core 的 obj/bin）
$csprojPath = Join-Path $dst 'ShuiHuEdit.App.csproj'
$csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <!-- 沙箱工程（tools\editor-sandbox.ps1 生成，勿手工维护） -->
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <UseWPF>true</UseWPF>
    <UseWindowsForms>true</UseWindowsForms>
    <RootNamespace>ShuiHuEdit.App</RootNamespace>
    <AssemblyName>ShuiHuEdit</AssemblyName>
    <PlatformTarget>AnyCPU</PlatformTarget>
    <ApplicationManifest>app.manifest</ApplicationManifest>
    <TargetFramework>net48</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <CodePage>65001</CodePage>
    <Deterministic>true</Deterministic>
    <AutoGenerateBindingRedirects>true</AutoGenerateBindingRedirects>
    <Version>0.2.0</Version>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="ShuiHuEdit.Core">
      <HintPath>$coreDll</HintPath>
      <Private>true</Private>
    </Reference>
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NETFramework.ReferenceAssemblies" Version="1.0.3" PrivateAssets="all" />
  </ItemGroup>
</Project>
"@
Set-Content -LiteralPath $csprojPath -Value $csproj -Encoding UTF8

Write-Host "sandbox = $dst"
Write-Host "csproj  = $csprojPath"
Write-Host ""
Write-Host "构建（沙箱，不影响真实工程）:"
Write-Host ('  $base=''' + '$env:USERPROFILE\Documents\Repository\REA\tools' + '''')
Write-Host '  $env:TEMP="$base\tmp"; $env:TMP="$base\tmp"; $env:APPDATA="$base\appdata"; $env:LOCALAPPDATA="$base\localappdata"'
Write-Host '  $env:DOTNET_CLI_HOME="$base\dotnet-home"; $env:NUGET_PACKAGES="$base\nuget-packages"; $env:PATH="$base\dotnet;$env:PATH"'
Write-Host ('  dotnet build "' + $csprojPath + '" -c Release')
Write-Host ('  & "' + (Join-Path $dst 'bin\Release\net48\ShuiHuEdit.exe') + '" --smoke --game "' + (Join-Path $repo 'out\game') + '" --out "' + (Join-Path $repo ('out\tmp\app-smoke\' + $Name + '.png')) + '"')
exit 0
