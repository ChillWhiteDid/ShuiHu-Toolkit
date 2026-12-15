@echo off
rem ============================================================
rem  build-shim.bat - build bin\ShuiHuDDraw.dll (the layer)
rem  Keep this file PURE ASCII (cmd parses GBK trail bytes).
rem ============================================================
setlocal
set "ROOT=%~dp0.."
rem ---- locate gcc ----
rem 1) environment variable SHU_GCC = full path to gcc.exe
rem 2) gcc.exe on PATH
rem 3) legacy sibling path (optional, kept for existing dev box)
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
  echo        Put gcc.exe on PATH or set SHU_GCC to its full path, e.g.:
  echo        set SHU_GCC=C:\mingw32\bin\gcc.exe
  exit /b 2
)

echo [1/2] compiling shim\shim.c ...
"%GCC%" -O2 -Wall -shared -static-libgcc -o "%ROOT%\bin\ShuiHuDDraw.dll" "%ROOT%\shim\shim.c" -Wl,--kill-at -luser32 -lgdi32 -lwinmm -lm
if errorlevel 1 (
  echo [FAIL] compile error
  exit /b 1
)

echo [2/2] done: %ROOT%\bin\ShuiHuDDraw.dll
exit /b 0