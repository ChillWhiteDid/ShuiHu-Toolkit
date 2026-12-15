@echo off
rem ---------- ShuiHu Win11 Layer : start game ----------
setlocal
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-game.ps1" %*
if not "%ERRORLEVEL%"=="0" (
  echo.
  echo [FAIL] exit code %ERRORLEVEL%  -- see messages above
  echo.
  pause
)
exit /b %ERRORLEVEL%