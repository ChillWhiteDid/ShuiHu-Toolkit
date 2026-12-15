@echo off
rem ---------- ShuiHu Win11 Layer : install (HKCU only, no admin) ----------
setlocal
cd /d "%~dp0"
echo.
echo ============================================
echo  ShuiHu Win11 Layer - install
echo ============================================
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
set RC=%ERRORLEVEL%
echo.
if not "%RC%"=="0" echo [FAIL] exit code %RC%
if "%RC%"=="0" echo [OK] installed.
echo.
pause
exit /b %RC%