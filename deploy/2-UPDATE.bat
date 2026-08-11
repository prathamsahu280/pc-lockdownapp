@echo off
title DesignerLockdown - UPDATE
cd /d "%~dp0"

:: Re-launch as administrator if we aren't already.
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Asking for administrator permission...
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

echo ==========================================================
echo   DesignerLockdown - UPDATE TO THIS VERSION
echo ==========================================================
echo.
echo This swaps in the new app files and KEEPS all your settings
echo (logins, master password, websites, toggles).
echo.
echo TIP: if the designer is signed in, sign them out first so the
echo      login screen file is not in use.
echo.
pause

echo.
echo Unblocking downloaded files...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-ChildItem -Path '%~dp0' -Recurse | Unblock-File"

echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0update.ps1"
if %errorlevel% neq 0 (
    echo.
    echo UPDATE FAILED - read the error above.
    echo.
    pause
    exit /b
)

echo.
echo ==========================================================
echo   DONE. Look at the two VERIFY lines above.
echo   They must say REPLACED if you expected a fix.
echo ==========================================================
echo.
echo NEXT: have the designer SIGN OUT and back in (or reboot)
echo       so the new login screen actually loads.
echo.
pause
