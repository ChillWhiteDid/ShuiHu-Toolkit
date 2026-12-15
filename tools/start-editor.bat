@echo off
rem ---------- ShuiHu Win11 Layer (dev repo) : start save editor ----------
rem Double-click entry in tools\ : runs start-editor.ps1 in this same folder.
rem Portable package has a same-named .bat at the package root.
setlocal
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-editor.ps1" %*
if not "%ERRORLEVEL%"=="0" (
  echo.
  echo [FAIL] exit code %ERRORLEVEL%  -- see messages above
  echo.
  pause
)
exit /b %ERRORLEVEL%
