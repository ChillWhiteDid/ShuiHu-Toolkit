@echo off
rem ============================================================
rem  build-probe.bat - build shim\probe\probe.exe with MinGW i686
rem  Keep this file PURE ASCII (cmd parses GBK trail bytes).
rem  TMP/TEMP are redirected into out\tmp because the default
rem  %TEMP% is not writable for gcc in this environment.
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

echo [1/2] compiling probe.c ...
"%GCC%" -O2 -Wall -o "%ROOT%\shim\probe\probe.exe" "%ROOT%\shim\probe\probe.c" -lole32 -luser32 -lgdi32
if errorlevel 1 (
  echo [FAIL] compile error
  exit /b 1
)

echo [2/2] done: %ROOT%\shim\probe\probe.exe
exit /b 0