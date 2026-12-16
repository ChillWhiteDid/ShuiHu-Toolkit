@echo off
rem ============================================================
rem  build-hook.bat - build bin\shuihu-hook.dll (ShuiHu logic layer)
rem  Keep this file PURE ASCII (cmd parses GBK trail bytes).
rem  gcc lookup: SHU_GCC -> PATH -> legacy dev-box path
rem ============================================================
setlocal
set "ROOT=%~dp0.."
set "GCC="
if defined SHU_GCC set "GCC=%SHU_GCC%"
if not defined GCC (
  for %%I in (gcc.exe) do if not "%%~$PATH:I"=="" set "GCC=%%~$PATH:I"
)
if not defined GCC if exist "%ROOT%\..\..\..\tools\mingw\mingw32\bin\gcc.exe" set "GCC=%ROOT%\..\..\..\tools\mingw\mingw32\bin\gcc.exe"
set "TMP=%ROOT%\out\tmp"
set "TEMP=%TMP%"

if not exist "%TMP%" mkdir "%TMP%"

if not defined GCC (
  echo [FAIL] MinGW-w64 i686 gcc not found.
  echo        Put gcc.exe on PATH or set SHU_GCC to its full path.
  exit /b 2
)

echo [1/2] compiling shim\hook\shuihu-hook.c + shim\hook\hp_hook.S ...
"%GCC%" -O2 -Wall -shared -static-libgcc -o "%ROOT%\bin\shuihu-hook.dll" "%ROOT%\shim\hook\shuihu-hook.c" "%ROOT%\shim\hook\hp_hook.S" -Wl,--kill-at -Wl,--no-insert-timestamp
if errorlevel 1 (
  echo [FAIL] compile error
  exit /b 1
)

echo [2/2] done: %ROOT%\bin\shuihu-hook.dll
exit /b 0
