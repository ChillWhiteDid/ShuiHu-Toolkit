@echo off
rem ============================================================
rem  build-editor.bat - build the C# editor (net48) with .NET SDK 8
rem  Keep this file PURE ASCII (cmd parses GBK trail bytes).
rem
rem  Requires: .NET SDK 8. It resolves the tools root in this order:
rem    1) REA_TOOLS environment variable (points at ...\REA\tools)
rem    2) repo sibling: <repo>\..\..\..\tools
rem    3) %USERPROFILE%\Documents\Repository\REA\tools (this dev box)
rem
rem  The TEMP/APPDATA redirect exists because MSBuild child processes
rem  cannot write %TEMP% nor read %APPDATA% inside this sandbox while
rem  the parent process can. Details: doc\editor\dev-notes.md section 5.4.2.
rem  -m:1 is required on this dev box: multi-process MSBuild fails inside the
rem  sandbox (silent restore failure). Single-process is slower but reliable.
rem  After build: check-privacy scans Release outputs for local paths / PDB.
rem ============================================================
setlocal
set "ROOT=%~dp0.."

if not defined REA_TOOLS if exist "%ROOT%\..\..\..\tools\dotnet\dotnet.exe" set "REA_TOOLS=%ROOT%\..\..\..\tools"
if not defined REA_TOOLS if exist "%USERPROFILE%\Documents\Repository\REA\tools\dotnet\dotnet.exe" set "REA_TOOLS=%USERPROFILE%\Documents\Repository\REA\tools"

if not exist "%ROOT%\editor\ShuiHuEdit.sln" (
  echo [FAIL] editor\ShuiHuEdit.sln not found: %ROOT%\editor\ShuiHuEdit.sln
  exit /b 2
)

if not defined REA_TOOLS (
  echo [WARN] REA_TOOLS not resolved; falling back to dotnet on PATH.
  dotnet build "%ROOT%\editor\ShuiHuEdit.sln" -c Release -m:1 %*
  if errorlevel 1 exit /b 1
  powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\tools\check-privacy.ps1" -BuildOutputs
  if errorlevel 1 exit /b 1
  exit /b 0
)

set "TEMP=%REA_TOOLS%\tmp"
set "TMP=%TEMP%"
set "APPDATA=%REA_TOOLS%\appdata"
set "LOCALAPPDATA=%REA_TOOLS%\localappdata"
set "DOTNET_CLI_HOME=%REA_TOOLS%\dotnet-home"
set "NUGET_PACKAGES=%REA_TOOLS%\nuget-packages"
set "PATH=%REA_TOOLS%\dotnet;%PATH%"

if not exist "%TEMP%" mkdir "%TEMP%"

echo [build-editor] solution = %ROOT%\editor\ShuiHuEdit.sln
dotnet build "%ROOT%\editor\ShuiHuEdit.sln" -c Release -m:1 %*
if errorlevel 1 exit /b 1
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\tools\check-privacy.ps1" -BuildOutputs
if errorlevel 1 exit /b 1
exit /b 0
