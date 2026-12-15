@echo off
rem ---------- ShuiHu Win11 Layer : uninstall ----------
setlocal
cd /d "%~dp0"
echo.
echo ============================================
echo  ShuiHu Win11 Layer - uninstall
echo ============================================
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
set RC=%ERRORLEVEL%
echo.
if not "%RC%"=="0" echo [FAIL] exit code %RC%
echo.
pause
exit /b %RC%