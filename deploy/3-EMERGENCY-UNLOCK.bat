@echo off
title DesignerLockdown - EMERGENCY UNLOCK
cd /d "%~dp0"

:: Re-launch as administrator if we aren't already.
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Asking for administrator permission...
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

echo ==========================================================
echo   EMERGENCY UNLOCK - make this PC normal again
echo ==========================================================
echo.
echo Use this if something goes wrong and you need the PC back.
echo.
echo It will:
echo   * stop the protection service and stop it auto-starting
echo   * stop the watchdog and the login screen
echo   * give the PC its internet back
echo.
echo Your settings and logs are NOT deleted. You can turn
echo protection back on later from the Owner Console, or by
echo running 2-UPDATE.bat again.
echo.
set /p SURE="Type YES and press Enter to unlock this PC: "
if /i not "%SURE%"=="YES" (
    echo Cancelled.
    pause
    exit /b
)

echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0emergency-unlock.ps1"

echo.
echo ==========================================================
echo   UNLOCKED. Please RESTART the PC now.
echo ==========================================================
echo.
pause
